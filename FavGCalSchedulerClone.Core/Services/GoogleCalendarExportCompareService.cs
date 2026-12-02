using System.IO.Compression;
using System.Text;
using FavGCalSchedulerClone.App.Models;

namespace FavGCalSchedulerClone.App.Services;

public sealed class GoogleCalendarExportCompareService
{
    private readonly GoogleCalendarExportLimits _limits;

    public GoogleCalendarExportCompareService(GoogleCalendarExportLimits? limits = null)
    {
        _limits = limits ?? GoogleCalendarExportLimits.Default;
        _limits.Validate();
    }

    public async Task<GoogleCalendarExportData> LoadFromZipAsync(string zipPath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(zipPath))
        {
            throw new FileNotFoundException("Google calendar export zip was not found.", zipPath);
        }

        var archiveFile = new FileInfo(zipPath);
        if (archiveFile.Length > _limits.MaximumArchiveBytes)
            throw new InvalidDataException("The export archive exceeds the configured compressed size limit.");

        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > _limits.MaximumArchiveEntryCount)
            throw new InvalidDataException("The export archive contains too many entries.");
        var entries = archive.Entries
            .Where(item => item.FullName.EndsWith(".ics", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (entries.Length == 0)
        {
            throw new InvalidDataException("The zip does not contain any .ics files.");
        }
        if (entries.Length > _limits.MaximumIcsEntryCount)
            throw new InvalidDataException("The export archive contains too many .ics files.");

        var calendars = new List<GoogleCalendarExportData>(entries.Length);
        long expandedTotal = 0;
        var eventTotal = 0;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Length > _limits.MaximumEntryExpandedBytes)
                throw new InvalidDataException("An ICS file exceeds the configured expanded size limit.");

            await using var bounded = new BoundedReadStream(entry.Open(), _limits.MaximumEntryExpandedBytes,
                _limits.MaximumTotalExpandedBytes - expandedTotal);
            using var reader = new StreamReader(bounded, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
            var content = await reader.ReadToEndAsync(cancellationToken);
            expandedTotal = checked(expandedTotal + bounded.BytesRead);
            if (expandedTotal > _limits.MaximumTotalExpandedBytes)
                throw new InvalidDataException("The export archive exceeds the configured total expanded size limit.");
            var remainingEvents = _limits.MaximumEventCount - eventTotal;
            var parsed = ParseIcs(entry.FullName, content, _limits.MaximumLineCharacters,
                _limits.MaximumPropertyCountPerEvent, Math.Max(0, remainingEvents));
            eventTotal = checked(eventTotal + parsed.Events.Count);
            if (eventTotal > _limits.MaximumEventCount)
                throw new InvalidDataException("The export archive contains too many events.");
            calendars.Add(parsed);
        }

        var calendarName = string.Join(", ", calendars
            .Select(item => item.CalendarName)
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Distinct(StringComparer.Ordinal));
        return new GoogleCalendarExportData(
            calendarName,
            calendars.SelectMany(item => item.Events).ToArray());
    }

    public GoogleCalendarComparisonSummary Compare(IEnumerable<CalendarEvent> localEvents, IEnumerable<GoogleExportEvent> exportedEvents)
    {
        var locals = localEvents.Where(item => !item.IsDeleted).ToArray();
        var exports = exportedEvents.ToArray();

        var matchedLocalIds = new HashSet<string>(StringComparer.Ordinal);
        var matchedExportIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var localEvent in locals)
        {
            var export = FindMatchingExport(localEvent, exports, matchedExportIds);
            if (export is null)
            {
                continue;
            }

            matchedLocalIds.Add(localEvent.Id);
            matchedExportIds.Add(export.Uid ?? export.CompositeKey);
        }

        return new GoogleCalendarComparisonSummary(
            LocalCount: locals.Length,
            ExportCount: exports.Length,
            MatchedCount: matchedLocalIds.Count,
            LocalOnlyCount: locals.Length - matchedLocalIds.Count,
            ExportOnlyCount: exports.Length - matchedExportIds.Count);
    }

    private static GoogleCalendarExportData ParseIcs(
        string fileName,
        string content,
        int maximumLineCharacters,
        int maximumPropertyCountPerEvent,
        int maximumEventCount)
    {
        var unfolded = UnfoldLines(content, maximumLineCharacters);
        var calendarName = unfolded
            .FirstOrDefault(line => line.StartsWith("X-WR-CALNAME:", StringComparison.OrdinalIgnoreCase))
            ?.Split(':', 2)[1]
            ?.Trim() ?? Path.GetFileNameWithoutExtension(fileName);

        var events = new List<GoogleExportEvent>();
        Dictionary<string, string>? current = null;
        foreach (var line in unfolded)
        {
            if (line.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                if (events.Count >= maximumEventCount)
                    throw new InvalidDataException("An ICS file contains too many events.");
                current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                continue;
            }

            if (line.Equals("END:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                if (current is not null)
                {
                    events.Add(ToExportEvent(current));
                }

                current = null;
                continue;
            }

            if (current is null)
            {
                continue;
            }

            var separator = line.IndexOf(':');
            if (separator <= 0)
            {
                continue;
            }

            var key = line[..separator];
            var value = line[(separator + 1)..];
            if (!current.ContainsKey(key) && current.Count >= maximumPropertyCountPerEvent)
                throw new InvalidDataException("An ICS event contains too many properties.");
            current[key] = value;
        }

        return new GoogleCalendarExportData(calendarName, events);
    }

    private static GoogleExportEvent ToExportEvent(IReadOnlyDictionary<string, string> values)
    {
        var start = ParseIcsDate(values, "DTSTART");
        var end = ParseIcsDate(values, "DTEND");
        var location = values.FirstOrDefault(item => item.Key.StartsWith("LOCATION", StringComparison.OrdinalIgnoreCase)).Value;
        var description = values.FirstOrDefault(item => item.Key.StartsWith("DESCRIPTION", StringComparison.OrdinalIgnoreCase)).Value;
        var summary = values.FirstOrDefault(item => item.Key.StartsWith("SUMMARY", StringComparison.OrdinalIgnoreCase)).Value ?? "";
        var uid = values.FirstOrDefault(item => item.Key.StartsWith("UID", StringComparison.OrdinalIgnoreCase)).Value;
        var isAllDay = values.Keys.Any(key => key.StartsWith("DTSTART;VALUE=DATE", StringComparison.OrdinalIgnoreCase));

        return new GoogleExportEvent(uid, summary, description, location, start, end, isAllDay);
    }

    private static DateTimeOffset ParseIcsDate(IReadOnlyDictionary<string, string> values, string prefix)
    {
        var item = values.FirstOrDefault(entry => entry.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        var value = item.Value ?? "";
        if (item.Key.Contains("VALUE=DATE", StringComparison.OrdinalIgnoreCase))
        {
            return DateTimeOffset.ParseExact(value, "yyyyMMdd", null).Date;
        }

        if (value.EndsWith("Z", StringComparison.OrdinalIgnoreCase))
        {
            return DateTimeOffset.ParseExact(
                value,
                "yyyyMMdd'T'HHmmss'Z'",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal);
        }

        var wallClock = DateTime.ParseExact(
            value,
            "yyyyMMdd'T'HHmmss",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None);
        var timeZoneId = TryGetIcsParameter(item.Key, "TZID");
        if (!string.IsNullOrWhiteSpace(timeZoneId)
            && GoogleCalendarTimeZone.TryCreateDateTimeOffset(wallClock, timeZoneId, preferredOffset: null, out var zonedValue))
        {
            return zonedValue;
        }

        return DateTimeOffset.ParseExact(
            value,
            "yyyyMMdd'T'HHmmss",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeLocal);
    }

    private static string? TryGetIcsParameter(string key, string parameterName)
    {
        foreach (var part in key.Split(';').Skip(1))
        {
            var separator = part.IndexOf('=');
            if (separator <= 0
                || !string.Equals(part[..separator], parameterName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = part[(separator + 1)..].Trim();
            return value.Length >= 2 && value[0] == '"' && value[^1] == '"'
                ? value[1..^1]
                : value;
        }

        return null;
    }

    private static string[] UnfoldLines(string content, int maximumLineCharacters)
    {
        var rawLines = content.Replace("\r\n", "\n").Split('\n');
        var lines = new List<string>();
        foreach (var rawLine in rawLines)
        {
            if (rawLine.Length > maximumLineCharacters)
                throw new InvalidDataException("An ICS content line exceeds the configured length limit.");
            if ((rawLine.StartsWith(' ') || rawLine.StartsWith('\t')) && lines.Count > 0)
            {
                if ((long)lines[^1].Length + rawLine.Length > maximumLineCharacters)
                    throw new InvalidDataException("An unfolded ICS content line exceeds the hard safety limit.");
                lines[^1] += rawLine.TrimStart();
            }
            else
            {
                lines.Add(rawLine.TrimEnd('\r'));
            }
        }

        return lines.ToArray();
    }

    private static GoogleExportEvent? FindMatchingExport(
        CalendarEvent localEvent,
        IEnumerable<GoogleExportEvent> exports,
        IReadOnlySet<string> matchedExportIds)
    {
        if (!string.IsNullOrWhiteSpace(localEvent.GoogleEventId))
        {
            var byUid = exports.FirstOrDefault(item =>
                !matchedExportIds.Contains(item.Uid ?? item.CompositeKey) &&
                string.Equals(item.Uid, localEvent.GoogleEventId, StringComparison.OrdinalIgnoreCase));
            if (byUid is not null)
            {
                return byUid;
            }
        }

        return exports.FirstOrDefault(item =>
            !matchedExportIds.Contains(item.Uid ?? item.CompositeKey) &&
            string.Equals(item.Summary, localEvent.Title, StringComparison.Ordinal) &&
            item.Start == localEvent.Start &&
            item.End == localEvent.End &&
            string.Equals(item.Location ?? "", localEvent.Location ?? "", StringComparison.Ordinal));
    }
}

public sealed record GoogleCalendarExportLimits(
    long MaximumArchiveBytes = 128L * 1024 * 1024,
    int MaximumArchiveEntryCount = 512,
    int MaximumIcsEntryCount = 128,
    long MaximumEntryExpandedBytes = 32L * 1024 * 1024,
    long MaximumTotalExpandedBytes = 128L * 1024 * 1024,
    int MaximumLineCharacters = 1_000_000,
    int MaximumEventCount = 250_000,
    int MaximumPropertyCountPerEvent = 512)
{
    public static GoogleCalendarExportLimits Default { get; } = new();

    internal void Validate()
    {
        if (MaximumArchiveBytes <= 0 || MaximumArchiveEntryCount <= 0 || MaximumIcsEntryCount <= 0
            || MaximumEntryExpandedBytes <= 0 || MaximumTotalExpandedBytes <= 0
            || MaximumLineCharacters <= 0 || MaximumEventCount <= 0 || MaximumPropertyCountPerEvent <= 0
            || MaximumEntryExpandedBytes > MaximumTotalExpandedBytes)
            throw new ArgumentOutOfRangeException(nameof(GoogleCalendarExportLimits), "All export limits must be positive and the per-entry limit cannot exceed the total expanded limit.");
    }
}

internal sealed class BoundedReadStream(Stream inner, long entryLimit, long totalRemaining) : Stream
{
    private long _bytesRead;
    public long BytesRead => _bytesRead;
    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => _bytesRead; set => throw new NotSupportedException(); }
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count)
    {
        var read = inner.Read(buffer, offset, AllowedCount(count));
        Count(read);
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await inner.ReadAsync(buffer[..AllowedCount(buffer.Length)], cancellationToken);
        Count(read);
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadArrayAsync(buffer, offset, count, cancellationToken);

    private async Task<int> ReadArrayAsync(byte[] buffer, int offset, int count, CancellationToken token)
    {
        var read = await inner.ReadAsync(buffer, offset, AllowedCount(count), token);
        Count(read);
        return read;
    }

    private int AllowedCount(int requested)
    {
        if (requested == 0) return 0;
        var remaining = Math.Min(entryLimit - _bytesRead, totalRemaining - _bytesRead);
        if (remaining < 0)
            throw new InvalidDataException("The export archive exceeds an expanded size limit.");
        return (int)Math.Min(requested, Math.Min(remaining + 1, int.MaxValue));
    }

    private void Count(int read)
    {
        _bytesRead += read;
        if (read == 0) return;
        if (_bytesRead > entryLimit || _bytesRead > totalRemaining)
        {
            throw new InvalidDataException("The export archive exceeds an expanded size limit.");
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await inner.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}

public sealed record GoogleCalendarExportData(string CalendarName, IReadOnlyList<GoogleExportEvent> Events);

public sealed record GoogleExportEvent(
    string? Uid,
    string Summary,
    string? Description,
    string? Location,
    DateTimeOffset Start,
    DateTimeOffset End,
    bool IsAllDay)
{
    public string CompositeKey => $"{Summary}|{Start:O}|{End:O}|{Location}";
}

public sealed record GoogleCalendarComparisonSummary(
    int LocalCount,
    int ExportCount,
    int MatchedCount,
    int LocalOnlyCount,
    int ExportOnlyCount);
