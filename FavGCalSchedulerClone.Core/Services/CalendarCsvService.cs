using System.Text;
using FavGCalSchedulerClone.App.Models;

namespace FavGCalSchedulerClone.App.Services;

public sealed class CalendarCsvService
{
    public const int MaximumImportBytes = 10 * 1024 * 1024;
    public const int MaximumImportRecords = 25_001;
    public const int MaximumFieldCharacters = 64 * 1024;
    public const int MaximumColumns = 32;

    public static readonly string[] Headers =
    [
        "Title",
        "Description",
        "Location",
        "Start",
        "End",
        "IsAllDay",
        "CalendarId",
        "ColorId",
        "Tags",
        "TodoPriority",
        "TodoProgress"
    ];

    public async Task<CalendarCsvExportResult> ExportAsync(IEnumerable<CalendarEvent> events, string csvPath, CancellationToken cancellationToken = default, Action<string>? validateDestination = null)
    {
        validateDestination?.Invoke(csvPath);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(csvPath))!);

        var rows = new List<string[]>
        {
            Headers
        };

        foreach (var calendarEvent in events.Where(e => !e.IsDeleted).OrderBy(e => e.Start).ThenBy(e => e.Title))
        {
            rows.Add(ToRow(calendarEvent));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = Path.GetFullPath(csvPath);
        var temporaryPath = Path.Combine(Path.GetDirectoryName(fullPath)!, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            validateDestination?.Invoke(fullPath);
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                foreach (var row in rows)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await writer.WriteLineAsync(string.Join(",", row.Select(value => Escape(CsvCellSanitizer.NeutralizeForSpreadsheet(value)))));
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            validateDestination?.Invoke(fullPath);
            File.Move(temporaryPath, fullPath, overwrite: true);
            created = false;
        }
        finally
        {
            if (created && File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }

        return new CalendarCsvExportResult(csvPath, rows.Count - 1);
    }

    public async Task<CalendarCsvImportResult> ImportAsync(string csvPath, CancellationToken cancellationToken = default)
    {
        var preview = await PreviewImportAsync(csvPath, cancellationToken);
        return new CalendarCsvImportResult(preview.CopyEvents(), preview.Errors);
    }

    public async Task<CalendarCsvImportPreview> PreviewImportAsync(string csvPath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(csvPath))
        {
            throw new FileNotFoundException("CSV file was not found.", csvPath);
        }

        var content = await ReadBoundedUtf8Async(csvPath, cancellationToken);
        var records = ParseCsv(content);
        if (records.Count == 0)
        {
            return new CalendarCsvImportPreview([], [new CalendarCsvImportError(1, "CSV is empty.")]);
        }

        var headerMap = BuildHeaderMap(records[0]);
        var events = new List<CalendarEvent>();
        var errors = new List<CalendarCsvImportError>();

        for (var i = 1; i < records.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rowNumber = i + 1;
            var row = records[i];
            if (row.Count == 1 && string.IsNullOrWhiteSpace(row[0]))
            {
                continue;
            }

            try
            {
                events.Add(ParseEvent(row, headerMap, rowNumber));
            }
            catch (Exception ex) when (ex is FormatException or InvalidDataException)
            {
                errors.Add(new CalendarCsvImportError(rowNumber, ex.Message));
            }
        }

        return new CalendarCsvImportPreview(events, errors);
    }

    private static async Task<string> ReadBoundedUtf8Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
        if (stream.Length > MaximumImportBytes)
            throw new InvalidDataException($"CSV file exceeds the {MaximumImportBytes:N0}-byte import limit.");

        using var content = new MemoryStream((int)Math.Min(stream.Length, MaximumImportBytes));
        var buffer = new byte[64 * 1024];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (read == 0) break;
            if (content.Length + read > MaximumImportBytes)
                throw new InvalidDataException($"CSV file exceeds the {MaximumImportBytes:N0}-byte import limit.");
            await content.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        var bytes = content.GetBuffer();
        var length = checked((int)content.Length);
        var (encoding, offset) = DetectImportEncoding(bytes, length);
        try
        {
            return encoding.GetString(bytes, offset, length - offset);
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException("CSV contains invalid text encoding bytes.", exception);
        }
    }

    // Match StreamReader's legacy BOM detection while rejecting malformed byte sequences.
    private static (Encoding Encoding, int PreambleLength) DetectImportEncoding(byte[] bytes, int length)
    {
        if (length >= 4 && bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF)
            return (new UTF32Encoding(bigEndian: true, byteOrderMark: false, throwOnInvalidCharacters: true), 4);
        if (length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00)
            return (new UTF32Encoding(bigEndian: false, byteOrderMark: false, throwOnInvalidCharacters: true), 4);
        if (length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return (new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true), 3);
        if (length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return (new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true), 2);
        if (length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return (new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true), 2);
        return (new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true), 0);
    }

    private static string[] ToRow(CalendarEvent calendarEvent)
    {
        var tags = ExtractSupportedTags(calendarEvent.Description);
        return
        [
            calendarEvent.Title,
            calendarEvent.Description ?? "",
            calendarEvent.Location ?? "",
            calendarEvent.Start.ToString("O"),
            calendarEvent.End.ToString("O"),
            calendarEvent.IsAllDay ? "true" : "false",
            calendarEvent.CalendarId,
            calendarEvent.ColorId ?? "",
            string.Join(" ", tags),
            calendarEvent.TodoPriority,
            calendarEvent.IsTodoLike ? calendarEvent.TodoProgress.ToString() : ""
        ];
    }

    private static CalendarEvent ParseEvent(IReadOnlyList<string> row, IReadOnlyDictionary<string, int> headerMap, int rowNumber)
    {
        var title = Get(row, headerMap, "Title").Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new InvalidDataException("Title is required.");
        }

        if (!DateTimeOffset.TryParse(Get(row, headerMap, "Start"), out var start))
        {
            throw new FormatException("Start must be an ISO 8601 date/time.");
        }

        if (!DateTimeOffset.TryParse(Get(row, headerMap, "End"), out var end))
        {
            throw new FormatException("End must be an ISO 8601 date/time.");
        }

        if (end <= start)
        {
            throw new InvalidDataException("End must be after Start.");
        }

        var description = EmptyToNull(Get(row, headerMap, "Description"));
        var todoPriority = Get(row, headerMap, "TodoPriority").Trim();
        var todoProgressText = Get(row, headerMap, "TodoProgress").Trim();
        if (!string.IsNullOrWhiteSpace(todoProgressText))
        {
            if (!int.TryParse(todoProgressText, out var todoProgress))
            {
                throw new FormatException("TodoProgress must be a number.");
            }

            if (todoProgress is < 0 or > 100)
            {
                throw new InvalidDataException("TodoProgress must be between 0 and 100.");
            }

            description = TodoMarkerService.UpdateTodoMarker(description, todoPriority, todoProgress);
        }

        var tags = ExtractSupportedTags(description);
        var importTags = Get(row, headerMap, "Tags")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(tag => tag.StartsWith('#') && !tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
            .ToArray();
        if (importTags.Length > 0)
        {
            description = string.IsNullOrWhiteSpace(description)
                ? string.Join(Environment.NewLine, importTags)
                : $"{string.Join(Environment.NewLine, importTags)}{Environment.NewLine}{description}";
        }

        var isAllDayText = Get(row, headerMap, "IsAllDay").Trim();
        var isAllDay = string.IsNullOrWhiteSpace(isAllDayText) || bool.Parse(isAllDayText);

        var calendarEvent = new CalendarEvent
        {
            Title = title,
            Description = description,
            Location = EmptyToNull(Get(row, headerMap, "Location")),
            Start = start,
            End = end,
            IsAllDay = isAllDay,
            CalendarId = string.IsNullOrWhiteSpace(Get(row, headerMap, "CalendarId")) ? GoogleCalendarDefaults.PrimaryCalendarId : Get(row, headerMap, "CalendarId").Trim(),
            ColorId = EmptyToNull(Get(row, headerMap, "ColorId")),
            IsDirty = true,
            IsDeleted = false,
            LastSyncedAt = null,
            GoogleEventId = null
        };
        calendarEvent.IsTodoLike = TodoMarkerService.IsTodoLike(calendarEvent);
        return calendarEvent;
    }

    private static IReadOnlyList<string> ExtractSupportedTags(string? description) => (description ?? "")
        .Replace("\r\n", "\n", StringComparison.Ordinal)
        .Replace('\r', '\n')
        .Split('\n')
        .Select(line => line.Trim())
        .Where(tag => tag.Equals("#holiday", StringComparison.OrdinalIgnoreCase)
            || tag.Equals("#workday", StringComparison.OrdinalIgnoreCase))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(tag => tag, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private static Dictionary<string, int> BuildHeaderMap(IReadOnlyList<string> header)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < header.Count; i++)
        {
            var name = header[i].Trim().TrimStart('\ufeff');
            if (string.IsNullOrWhiteSpace(name) || !map.TryAdd(name, i))
                throw new InvalidDataException("CSV header contains an empty or duplicate column name.");
        }

        foreach (var requiredHeader in Headers)
        {
            if (!map.ContainsKey(requiredHeader))
            {
                throw new InvalidDataException($"CSV header is missing '{requiredHeader}'.");
            }
        }

        return map;
    }

    private static string Get(IReadOnlyList<string> row, IReadOnlyDictionary<string, int> headerMap, string name)
    {
        var index = headerMap[name];
        var value = index < row.Count ? row[index] : "";
        return CsvCellSanitizer.RestoreNeutralizedValue(value);
    }

    private static string? EmptyToNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Escape(string value)
    {
        if (!value.Contains(',') && !value.Contains('"') && !value.Contains('\r') && !value.Contains('\n'))
        {
            return value;
        }

        return $"\"{value.Replace("\"", "\"\"")}\"";
    }

    private static List<List<string>> ParseCsv(string content)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var afterQuote = false;

        for (var i = 0; i < content.Length; i++)
        {
            var ch = content[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < content.Length && content[i + 1] == '"')
                    {
                        field.Append('"');
                        EnsureFieldLimit();
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                        afterQuote = true;
                    }
                }
                else
                {
                    field.Append(ch);
                    EnsureFieldLimit();
                }

                continue;
            }

            if (afterQuote && ch is not (',' or '\r' or '\n'))
                throw new InvalidDataException("CSV contains characters after a closing quote.");
            if (afterQuote) afterQuote = false;

            switch (ch)
            {
                case '"':
                    if (field.Length != 0)
                        throw new InvalidDataException("CSV contains a quote inside an unquoted field.");
                    inQuotes = true;
                    break;
                case ',':
                    AddField();
                    break;
                case '\r':
                    if (i + 1 < content.Length && content[i + 1] == '\n')
                    {
                        i++;
                    }

                    AddField();
                    AddRow();
                    break;
                case '\n':
                    AddField();
                    AddRow();
                    break;
                default:
                    field.Append(ch);
                    EnsureFieldLimit();
                    break;
            }
        }

        if (inQuotes)
        {
            throw new InvalidDataException("CSV contains an unterminated quoted field.");
        }

        if (field.Length > 0 || row.Count > 0 || afterQuote)
        {
            AddField();
            AddRow();
        }

        return rows;

        void AddField()
        {
            EnsureFieldLimit();
            if (row.Count >= MaximumColumns)
                throw new InvalidDataException($"CSV records cannot exceed {MaximumColumns} columns.");
            row.Add(field.ToString());
            field.Clear();
        }

        void AddRow()
        {
            if (rows.Count >= MaximumImportRecords)
                throw new InvalidDataException($"CSV cannot exceed {MaximumImportRecords - 1:N0} data records.");
            rows.Add(row);
            row = [];
        }

        void EnsureFieldLimit()
        {
            if (field.Length > MaximumFieldCharacters)
                throw new InvalidDataException($"CSV fields cannot exceed {MaximumFieldCharacters:N0} characters.");
        }
    }
}

public sealed record CalendarCsvExportResult(string CsvPath, int ExportedCount);
public sealed record CalendarCsvImportResult(IReadOnlyList<CalendarEvent> Events, IReadOnlyList<CalendarCsvImportError> Errors)
{
    public string? PostCommitWarning { get; init; }
}
public sealed record CalendarCsvImportError(int RowNumber, string Message);

public sealed class CalendarCsvImportPreview
{
    private CalendarEvent[]? _events;

    internal CalendarCsvImportPreview(IReadOnlyList<CalendarEvent> events, IReadOnlyList<CalendarCsvImportError> errors)
    {
        _events = events.Select(CloneEvent).ToArray();
        ValidEventCount = events.Count;
        TargetCalendarIds = Array.AsReadOnly(events.Select(item => item.CalendarId).Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToArray());
        TargetCalendarCount = TargetCalendarIds.Count;
        Errors = Array.AsReadOnly(errors.ToArray());
    }

    public int ValidEventCount { get; }
    public int TargetCalendarCount { get; }
    public IReadOnlyList<string> TargetCalendarIds { get; }
    public IReadOnlyList<CalendarCsvImportError> Errors { get; }

    internal CalendarEvent[] ConsumeEvents() => Interlocked.Exchange(ref _events, null)
        ?? throw new InvalidOperationException("This CSV import preview has already been committed or discarded.");

    internal IReadOnlyList<CalendarEvent> CopyEvents() => (_events ?? []).Select(CloneEvent).ToArray();

    private static CalendarEvent CloneEvent(CalendarEvent source) => new()
    {
        Id = source.Id,
        CalendarId = source.CalendarId,
        Title = source.Title,
        Description = source.Description,
        Location = source.Location,
        Start = source.Start,
        End = source.End,
        IsAllDay = source.IsAllDay,
        ColorId = source.ColorId,
        IsDirty = source.IsDirty,
        IsDeleted = source.IsDeleted,
        IsTodoLike = source.IsTodoLike,
        UpdatedAt = source.UpdatedAt,
        AppReminderMinutesBeforeStart = [.. source.AppReminderMinutesBeforeStart],
        GoogleEmailReminderMinutesBeforeStart = [.. source.GoogleEmailReminderMinutesBeforeStart]
    };
}
