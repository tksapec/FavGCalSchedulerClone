using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;

namespace FavGCalSchedulerClone.Application.Services;

/// <summary>Parses the platform-independent records in a legacy FavSchedule file.</summary>
public sealed class FavScheduleParser
{
    private const byte NormalEventRecordKind = 0x01;
    private const byte TodoEventRecordKind = 0x06;

    public async Task<FavScheduleParseResult> ParseAsync(
        string path,
        string calendarKey,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await ReadSnapshotAsync(path, cancellationToken).ConfigureAwait(false);
        return Parse(snapshot, calendarKey, cancellationToken);
    }

    public async Task<FavScheduleFileSnapshot> ReadSnapshotAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return new FavScheduleFileSnapshot(bytes, ReadHeaderStrings(bytes),
            Convert.ToHexString(SHA256.HashData(bytes)));
    }

    public FavScheduleParseResult Parse(
        FavScheduleFileSnapshot snapshot,
        string calendarKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var bytes = snapshot.Content;
        if (bytes.Length < 64 || !Encoding.Unicode.GetString(bytes, 0, Math.Min(22, bytes.Length))
                .StartsWith("FavSchedule", StringComparison.Ordinal))
        {
            throw new InvalidDataException("The file is not a FavGCalScheduler FavSchedule file.");
        }

        var parsedEvents = new List<FavScheduleParsedRecord>();
        var rejectedRecords = 0;
        using var records = FindEventPositions(bytes).GetEnumerator();
        if (!records.MoveNext())
        {
            return new FavScheduleParseResult(parsedEvents, rejectedRecords, snapshot.ContentSha256);
        }

        var current = records.Current;
        while (records.MoveNext())
        {
            cancellationToken.ThrowIfCancellationRequested();
            AddRecord(current, records.Current.Position);
            current = records.Current;
        }
        cancellationToken.ThrowIfCancellationRequested();
        AddRecord(current, bytes.Length);

        return new FavScheduleParseResult(parsedEvents, rejectedRecords, snapshot.ContentSha256);

        void AddRecord(FavScheduleRecordPosition record, int recordEnd)
        {
            if (TryParseEvent(bytes, record, recordEnd, calendarKey, out var parsed))
            {
                parsedEvents.Add(parsed);
            }
            else
            {
                rejectedRecords++;
            }
        }
    }

    public static IReadOnlyList<string> ReadHeaderStrings(byte[] bytes)
    {
        var firstEvent = FindEventPositions(bytes).FirstOrDefault();
        var headerLength = firstEvent.Position > 0 ? firstEvent.Position : Math.Min(bytes.Length, 2048);
        var text = Encoding.Unicode.GetString(bytes, 0, headerLength);
        return Regex.Matches(text, @"[\p{L}\p{N}\p{P}\p{S} @:/%._\-]{3,}")
            .Select(match => match.Value.Trim('\0', ' ', '\r', '\n', '\t'))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToArray();
    }

    private static IEnumerable<FavScheduleRecordPosition> FindEventPositions(byte[] bytes)
    {
        for (var index = 0; index <= bytes.Length - 46; index += 2)
        {
            if (bytes[index] != 0x08 || bytes[index + 1] != 0x00 || bytes[index + 3] != 0x00
                || bytes[index + 2] is not (NormalEventRecordKind or TodoEventRecordKind))
            {
                continue;
            }

            var startSeconds = BitConverter.ToInt64(bytes, index + 12);
            var endSeconds = BitConverter.ToInt64(bytes, index + 20);
            if (!IsPlausibleUnixSeconds(startSeconds) || !IsPlausibleUnixSeconds(endSeconds) || endSeconds <= startSeconds)
            {
                continue;
            }

            var titleLength = BitConverter.ToInt32(bytes, index + 34);
            if (titleLength is <= 0 or > 4096 || (long)index + 38 + (long)titleLength * 2 > bytes.Length)
            {
                continue;
            }

            yield return new FavScheduleRecordPosition(index, bytes[index + 2]);
        }
    }

    private static bool TryParseEvent(
        byte[] bytes,
        FavScheduleRecordPosition record,
        int recordEnd,
        string calendarKey,
        out FavScheduleParsedRecord parsed)
    {
        parsed = default!;
        try
        {
            var position = record.Position;
            var rawColorIndex = BitConverter.ToUInt16(bytes, position + 32) >> 8;
            var start = DateTimeOffset.FromUnixTimeSeconds(BitConverter.ToInt64(bytes, position + 12)).ToLocalTime();
            var end = DateTimeOffset.FromUnixTimeSeconds(BitConverter.ToInt64(bytes, position + 20)).ToLocalTime();
            var offset = position + 34;
            var title = ReadFavString(bytes, ref offset, recordEnd);
            var location = ReadFavString(bytes, ref offset, recordEnd);
            var description = ReadFavString(bytes, ref offset, recordEnd);
            var googleEventId = ReadGoogleEventId(bytes, ref offset, recordEnd, record.Kind);
            if (string.IsNullOrWhiteSpace(title)) return false;

            var calendarEvent = new CalendarEvent
            {
                Id = Guid.NewGuid().ToString("N"),
                GoogleEventId = googleEventId,
                CalendarId = calendarKey,
                Title = title.Trim(),
                Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
                Location = string.IsNullOrWhiteSpace(location) ? null : location.Trim(),
                Start = start,
                End = end,
                IsAllDay = start.TimeOfDay == TimeSpan.Zero && end.TimeOfDay == TimeSpan.Zero && end > start,
                ColorId = MapLegacyColorToGoogleColorId(rawColorIndex),
                IsDeleted = false,
                IsDirty = true
            };

            var priority = "";
            var progress = 0;
            if (record.Kind == TodoEventRecordKind
                && !TodoMarkerService.IsTodoLike(calendarEvent)
                && TryReadLegacyTodoMetadata(bytes, offset, recordEnd, out priority, out progress))
            {
                calendarEvent.Description = TodoMarkerService.UpdateTodoMarker(calendarEvent.Description, priority, progress);
            }

            calendarEvent.IsTodoLike = TodoMarkerService.IsTodoLike(calendarEvent);
            parsed = new FavScheduleParsedRecord(calendarEvent, rawColorIndex,
                MissingTodoMetadata: record.Kind == TodoEventRecordKind && !calendarEvent.IsTodoLike,
                IsNativeTodo: record.Kind == TodoEventRecordKind);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or ArgumentException or InvalidDataException)
        {
            return false;
        }
    }

    private static bool TryReadLegacyTodoMetadata(
        byte[] bytes,
        int parsedPayloadEnd,
        int recordEnd,
        out string priority,
        out int progress)
    {
        priority = "";
        progress = 0;
        const int metadataLength = sizeof(int) + sizeof(short);
        var metadataOffset = recordEnd - metadataLength;
        if (metadataOffset < parsedPayloadEnd || metadataOffset < 0 || recordEnd > bytes.Length) return false;
        progress = BitConverter.ToInt32(bytes, metadataOffset);
        var priorityOrdinal = BitConverter.ToInt16(bytes, metadataOffset + sizeof(int));
        if (progress is < 0 or > 100 || priorityOrdinal is < 0 or > 5) return false;
        priority = ((char)('A' + priorityOrdinal)).ToString();
        return true;
    }

    private static string ReadFavString(byte[] bytes, ref int offset, int recordEnd)
    {
        if (offset == recordEnd) return "";
        if (offset < 0 || offset + sizeof(int) > recordEnd)
            throw new InvalidDataException("Truncated string length in favcal record.");
        var length = BitConverter.ToInt32(bytes, offset);
        offset += sizeof(int);
        if (length is < 0 or > 32768 || (long)offset + length * 2 > recordEnd)
            throw new InvalidDataException("Invalid string length in favcal record.");
        var value = Encoding.Unicode.GetString(bytes, offset, length * 2);
        offset += length * 2;
        if (offset + 1 < recordEnd && bytes[offset] == 0 && bytes[offset + 1] == 0) offset += 2;
        return value.TrimEnd('\0');
    }

    private static string? ReadGoogleEventId(byte[] bytes, ref int offset, int recordEnd, byte recordKind)
    {
        if (offset == recordEnd) return null;
        // Native ToDo records may end with only the six-byte priority/progress trailer.
        if (recordKind == TodoEventRecordKind && recordEnd - offset == sizeof(int) + sizeof(short)) return null;
        if (offset < 0 || offset + 8 > recordEnd)
            throw new InvalidDataException("Truncated Google event ID in favcal record.");
        offset += 4;
        var length = BitConverter.ToInt32(bytes, offset);
        offset += sizeof(int);
        if (length == 0) return null;
        if (length is < 0 or > 512 || (long)offset + length * 2 > recordEnd)
            throw new InvalidDataException("Invalid Google event ID length in favcal record.");
        var value = Encoding.Unicode.GetString(bytes, offset, length * 2).TrimEnd('\0').Trim();
        if (!Regex.IsMatch(value, "^[A-Za-z0-9_-]{8,}$"))
            throw new InvalidDataException("Invalid Google event ID in favcal record.");
        return value;
    }

    public static string? MapLegacyColorToGoogleColorId(int rawColorIndex) => rawColorIndex is >= 1 and <= 11
        ? rawColorIndex.ToString(CultureInfo.InvariantCulture)
        : null;

    private static bool IsPlausibleUnixSeconds(long seconds) => seconds is >= 631152000 and <= 4102444800;
}

/// <summary>One file read shared by header discovery, parsing, and its content identity.</summary>
public sealed class FavScheduleFileSnapshot
{
    internal byte[] Content { get; }
    public IReadOnlyList<string> HeaderStrings { get; }
    public string ContentSha256 { get; }

    internal FavScheduleFileSnapshot(byte[] content, IReadOnlyList<string> headerStrings, string contentSha256)
    {
        Content = content;
        HeaderStrings = Array.AsReadOnly(headerStrings.ToArray());
        ContentSha256 = contentSha256;
    }
}

public sealed record FavScheduleParsedRecord(
    CalendarEvent Event,
    int RawColorIndex = 0,
    bool MissingTodoMetadata = false,
    bool IsNativeTodo = false);

public sealed record FavScheduleParseResult(
    IReadOnlyList<FavScheduleParsedRecord> Events,
    int RejectedRecordCount,
    string ContentSha256);

internal readonly record struct FavScheduleRecordPosition(int Position, byte Kind);
