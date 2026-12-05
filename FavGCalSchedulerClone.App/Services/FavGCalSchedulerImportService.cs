using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.Application.Services;

namespace FavGCalSchedulerClone.App.Services;

public sealed class FavGCalSchedulerImportService
{
    private readonly CalendarRepository _repository;
    private readonly GoogleCalendarExportCompareService _compareService = new();
    private readonly FavScheduleParser _parser = new();

    public FavGCalSchedulerImportService(CalendarRepository repository)
    {
        _repository = repository;
    }

    public async Task<FavGCalImportAnalysis> AnalyzeAsync(string sourceFolder, CancellationToken cancellationToken = default)
    {
        var sourcePaths = DiscoverCalendarPaths(sourceFolder);
        var calendars = new List<FavGCalSourceCalendar>(sourcePaths.Count);
        var warnings = new List<string>();
        var totalEvents = 0;
        var parseErrors = 0;
        var unrestoredTodos = 0;

        foreach (var sourcePath in sourcePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var snapshot = await _parser.ReadSnapshotAsync(sourcePath, cancellationToken);
                var calendar = CreateSourceCalendar(sourcePath, snapshot.HeaderStrings);
                calendar.ContentSha256 = snapshot.ContentSha256;
                calendars.Add(calendar);
                var parsed = _parser.Parse(snapshot, calendar.CalendarKey, cancellationToken);
                calendar.ParseResult = parsed;
                calendar.EventCount = parsed.Events.Count(item => !item.MissingTodoMetadata);
                calendar.UnrestoredTodoCount = parsed.Events.Count(item => item.MissingTodoMetadata);
                totalEvents += calendar.EventCount;
                unrestoredTodos += calendar.UnrestoredTodoCount;
                if (parsed.RejectedRecordCount > 0)
                {
                    parseErrors += parsed.RejectedRecordCount;
                    warnings.Add($"{Path.GetFileName(calendar.SourcePath)}: {parsed.RejectedRecordCount} 件のレコードを形式不正として除外しました。内容はログへ出力していません。");
                }
                if (calendar.UnrestoredTodoCount > 0)
                {
                    warnings.Add($"{Path.GetFileName(calendar.SourcePath)}: ToDo {calendar.UnrestoredTodoCount} 件は末尾の優先度/進捗値が不足または範囲外のため取り込み対象外です。");
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
            {
                parseErrors++;
                warnings.Add("一部の予定ファイルを読み込めませんでした。該当件数と移行元ファイルを確認してください。詳細なファイルパスや例外情報は表示しません。");
            }
        }

        return new FavGCalImportAnalysis(sourceFolder, calendars, totalEvents, unrestoredTodos, parseErrors, LimitWarnings(warnings));
    }

    public async Task<FavGCalImportResult> ImportAsync(FavGCalImportOptions options, CancellationToken cancellationToken = default)
    {
        var analysis = options.ConfirmedAnalysis ?? await AnalyzeAsync(options.SourceFolder, cancellationToken);
        if (!options.AnalysisAlreadyClaimed && !analysis.TryClaimForImport())
        {
            throw new InvalidOperationException("This confirmed import analysis has already been used. Analyze and confirm the source again.");
        }

        var imported = 0;
        var linked = 0;
        var skipped = 0;
        var correctedColors = 0;
        var correctedTodoDescriptions = 0;
        var parseErrors = analysis.ParseErrorCount;
        var warnings = new List<string>(analysis.Warnings);
        var normalizedImportedEvents = new List<CalendarEvent>();
        var stagedWrites = new Dictionary<string, CalendarEvent>(StringComparer.Ordinal);
        var stagedNewEventIds = new HashSet<string>(StringComparer.Ordinal);
        var stagedByGoogle = new Dictionary<(string CalendarId, string GoogleEventId), CalendarEvent>();
        var stagedByDuplicate = new Dictionary<(string CalendarId, string Title, long StartUtcTicks, long EndUtcTicks, string Location), CalendarEvent>();

        static (string CalendarId, string Title, long StartUtcTicks, long EndUtcTicks, string Location) DuplicateKey(CalendarEvent calendarEvent) =>
            (calendarEvent.CalendarId, calendarEvent.Title, calendarEvent.Start.UtcTicks, calendarEvent.End.UtcTicks, calendarEvent.Location ?? "");

        void IndexStagedEvent(CalendarEvent calendarEvent)
        {
            if (!calendarEvent.IsDeleted)
            {
                stagedByDuplicate[DuplicateKey(calendarEvent)] = calendarEvent;
            }

            if (!string.IsNullOrWhiteSpace(calendarEvent.GoogleEventId))
            {
                stagedByGoogle[(calendarEvent.CalendarId, calendarEvent.GoogleEventId)] = calendarEvent;
            }
        }

        void StageWrite(CalendarEvent calendarEvent)
        {
            stagedWrites[calendarEvent.Id] = calendarEvent;
            IndexStagedEvent(calendarEvent);
        }

        foreach (var sourceCalendar in analysis.Calendars)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parsedEvents = sourceCalendar.ParseResult?.Events.Select(item => new FavGCalParsedEvent(
                sourceCalendar, item.Event, item.RawColorIndex, item.MissingTodoMetadata, item.IsNativeTodo)).ToArray() ?? [];

            var targetCalendarId = ResolveTargetCalendarId(sourceCalendar, options);
            foreach (var parsedEvent in parsedEvents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (parsedEvent.MissingTodoMetadata)
                {
                    continue;
                }

                var calendarEvent = CloneForComparison(parsedEvent.Event);
                calendarEvent.CalendarId = targetCalendarId;
                calendarEvent.IsDirty = options.MarkImportedEventsDirty;
                calendarEvent.LastSyncedAt = null;
                normalizedImportedEvents.Add(CloneForComparison(calendarEvent));

                if (!string.IsNullOrWhiteSpace(calendarEvent.GoogleEventId))
                {
                    var googleKey = (targetCalendarId, calendarEvent.GoogleEventId);
                    if (!stagedByGoogle.TryGetValue(googleKey, out var existingGoogleEvent))
                    {
                        existingGoogleEvent = await _repository.FindEventByGoogleEventIdAsync(targetCalendarId, calendarEvent.GoogleEventId);
                        if (existingGoogleEvent is not null)
                        {
                            IndexStagedEvent(existingGoogleEvent);
                        }
                    }

                    if (existingGoogleEvent is not null)
                    {
                        var colorChanged = ApplyImportedColor(
                            existingGoogleEvent,
                            calendarEvent,
                            options.RepairExistingColors,
                            options.MarkImportedEventsDirty);
                        var todoChanged = parsedEvent.IsNativeTodo
                            && PromoteExistingEventToTodo(existingGoogleEvent, calendarEvent, options.MarkImportedEventsDirty);
                        var descriptionChanged = parsedEvent.IsNativeTodo
                            && ApplyImportedTodoDescription(
                                existingGoogleEvent,
                                calendarEvent,
                                options.RepairExistingTodoDescriptions,
                                options.MarkImportedEventsDirty);
                        if (colorChanged || todoChanged || descriptionChanged)
                        {
                            StageWrite(existingGoogleEvent);
                        }

                        if (colorChanged)
                        {
                            correctedColors++;
                        }

                        if (descriptionChanged)
                        {
                            correctedTodoDescriptions++;
                        }

                        linked++;
                        continue;
                    }
                }

                if (options.SkipDuplicates)
                {
                    var duplicateKey = DuplicateKey(calendarEvent);
                    if (!stagedByDuplicate.TryGetValue(duplicateKey, out var existingDuplicate))
                    {
                        existingDuplicate = await _repository.FindDuplicateEventAsync(calendarEvent);
                        if (existingDuplicate is not null)
                        {
                            IndexStagedEvent(existingDuplicate);
                        }
                    }

                    if (existingDuplicate is not null)
                    {
                        var colorChanged = ApplyImportedColor(
                            existingDuplicate,
                            calendarEvent,
                            options.RepairExistingColors,
                            options.MarkImportedEventsDirty);
                        var todoChanged = parsedEvent.IsNativeTodo
                            && PromoteExistingEventToTodo(existingDuplicate, calendarEvent, options.MarkImportedEventsDirty);
                        var descriptionChanged = parsedEvent.IsNativeTodo
                            && ApplyImportedTodoDescription(
                                existingDuplicate,
                                calendarEvent,
                                options.RepairExistingTodoDescriptions,
                                options.MarkImportedEventsDirty);
                        if (colorChanged || todoChanged || descriptionChanged)
                        {
                            StageWrite(existingDuplicate);
                        }

                        if (colorChanged)
                        {
                            correctedColors++;
                        }

                        if (descriptionChanged)
                        {
                            correctedTodoDescriptions++;
                        }

                        skipped++;
                        continue;
                    }
                }

                StageWrite(calendarEvent);
                stagedNewEventIds.Add(calendarEvent.Id);
                imported++;
            }
        }

        GoogleCalendarComparisonSummary? comparisonSummary = null;
        if (!string.IsNullOrWhiteSpace(options.ComparisonZipPath))
        {
            var exportData = await _compareService.LoadFromZipAsync(options.ComparisonZipPath, cancellationToken);
            comparisonSummary = _compareService.Compare(normalizedImportedEvents, exportData.Events);
        }

        var createOperations = options.CreateUnmatchedEventsAsNew && options.MarkImportedEventsDirty
            ? stagedWrites.Values
                .Where(item => stagedNewEventIds.Contains(item.Id) && string.IsNullOrWhiteSpace(item.GoogleEventId) && !item.IsRecurrenceException)
                .Select(item => SyncCreateOperation.CreatePending(item, JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(item))))
                .ToArray()
            : [];
        await ValidateConfirmedAnalysisAsync(options.SourceFolder, analysis, cancellationToken);
        await CalendarRepositoryAtomicWriter.SaveEventsAsync(
            _repository,
            stagedWrites.Values,
            cancellationToken: cancellationToken,
            createOperations: createOperations);

        return new FavGCalImportResult(imported, linked, skipped, correctedColors, correctedTodoDescriptions, analysis.UnrestoredTodoCount, parseErrors, warnings, comparisonSummary);
    }

    public Task ValidateConfirmedAnalysisAsync(
        string sourceFolder,
        FavGCalImportAnalysis analysis,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        return EnsureConfirmedInputsUnchangedAsync(sourceFolder, analysis, cancellationToken);
    }

    public static string? ExtractCalendarIdFromFeedUrl(string? feedUrl)
    {
        if (string.IsNullOrWhiteSpace(feedUrl))
        {
            return null;
        }

        var match = Regex.Match(feedUrl, @"/feeds/(?<id>[^/]+)/", RegexOptions.IgnoreCase);
        return match.Success ? WebUtility.UrlDecode(match.Groups["id"].Value) : null;
    }

    private static IReadOnlyList<string> ReadCalendarPathsFromScheduleIni(string scheduleIni, string sourceFolder)
    {
        var values = new List<string>();
        foreach (var line in File.ReadLines(scheduleIni, Encoding.Default))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("item", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var separator = trimmed.IndexOf('=');
            if (separator < 0)
            {
                continue;
            }

            var value = trimmed[(separator + 1)..].Trim();
            var fullPath = Path.IsPathRooted(value) ? value : Path.GetFullPath(Path.Combine(sourceFolder, value));
            values.Add(fullPath);
        }

        return values;
    }

    private static async Task EnsureConfirmedInputsUnchangedAsync(
        string sourceFolder,
        FavGCalImportAnalysis analysis,
        CancellationToken cancellationToken)
    {
        string normalizedSource;
        string normalizedAnalysisFolder;
        try
        {
            normalizedSource = Path.GetFullPath(sourceFolder);
            normalizedAnalysisFolder = Path.GetFullPath(analysis.SourceFolder);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            throw new FavGCalImportSourceChangedException("解析確認後に取込元フォルダを確認できません。再解析してください。", ex);
        }

        if (!string.Equals(normalizedSource, normalizedAnalysisFolder,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new FavGCalImportSourceChangedException("解析確認後に取込元フォルダが変更されています。再解析してください。");
        }

        HashSet<string> currentPaths;
        HashSet<string> confirmedPaths;
        try
        {
            currentPaths = DiscoverCalendarPaths(sourceFolder)
                .Select(Path.GetFullPath)
                .ToHashSet(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            confirmedPaths = analysis.Calendars.Select(item => Path.GetFullPath(item.SourcePath))
                .ToHashSet(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new FavGCalImportSourceChangedException("解析確認後に取込元フォルダまたはファイルを確認できません。再解析してください。", ex);
        }
        if (!currentPaths.SetEquals(confirmedPaths))
        {
            throw new FavGCalImportSourceChangedException("解析確認後に取込対象ファイルが変更されています。再解析してください。");
        }

        foreach (var calendar in analysis.Calendars)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(calendar.ContentSha256) || !File.Exists(calendar.SourcePath))
            {
                throw new FavGCalImportSourceChangedException("解析内容を確認できない取込元ファイルがあります。再解析してください。");
            }

            string actualHash;
            try
            {
                actualHash = await CalculateContentSha256Async(calendar.SourcePath, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new FavGCalImportSourceChangedException("解析確認後に取込元ファイルを読み取れません。再解析してください。", ex);
            }
            if (!string.Equals(actualHash, calendar.ContentSha256, StringComparison.Ordinal))
            {
                throw new FavGCalImportSourceChangedException("解析確認後に取込元ファイルの内容が変更されています。再解析してください。");
            }
        }
    }

    private static async Task<string> CalculateContentSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream, cancellationToken));
    }

    private static IReadOnlyList<string> LimitWarnings(IReadOnlyList<string> warnings)
    {
        const int maxVisibleWarnings = 20;
        if (warnings.Count <= maxVisibleWarnings) return warnings;
        return warnings.Take(maxVisibleWarnings)
            .Append($"ほか {warnings.Count - maxVisibleWarnings} 件の確認事項があります。詳細は対象ファイルごとに再解析してください。")
            .ToArray();
    }

    private static FavGCalSourceCalendar CreateSourceCalendar(string sourcePath, IReadOnlyList<string> header)
    {
        var feedUrl = header.FirstOrDefault(value => value.Contains("google.com/calendar/feeds/", StringComparison.OrdinalIgnoreCase));
        var calendarId = ExtractCalendarIdFromFeedUrl(feedUrl);
        var name = header.FirstOrDefault(value => !value.Contains("google.com/", StringComparison.OrdinalIgnoreCase)
                                                 && !value.Contains('@')
                                                 && !value.StartsWith("FavSchedule", StringComparison.OrdinalIgnoreCase)
                                                 && value.Length is > 0 and <= 80)
                   ?? Path.GetFileNameWithoutExtension(sourcePath);
        return new FavGCalSourceCalendar(sourcePath, calendarId ?? Path.GetFileNameWithoutExtension(sourcePath), name, feedUrl);
    }

    private static IReadOnlyList<string> DiscoverCalendarPaths(string sourceFolder)
    {
        if (string.IsNullOrWhiteSpace(sourceFolder) || !Directory.Exists(sourceFolder))
        {
            throw new DirectoryNotFoundException($"FavGCalScheduler folder was not found: {sourceFolder}");
        }

        var scheduleIni = Path.Combine(sourceFolder, "schedule.ini");
        var paths = File.Exists(scheduleIni)
            ? ReadCalendarPathsFromScheduleIni(scheduleIni, sourceFolder)
            : Directory.EnumerateFiles(sourceFolder, "*.favcal").ToArray();

        return paths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static string? MapLegacyColorToGoogleColorId(int rawColorIndex)
    {
        return FavScheduleParser.MapLegacyColorToGoogleColorId(rawColorIndex);
    }

    private static string ResolveTargetCalendarId(FavGCalSourceCalendar sourceCalendar, FavGCalImportOptions options)
    {
        if (options.CalendarMappings.TryGetValue(sourceCalendar.CalendarKey, out var mapped) && !string.IsNullOrWhiteSpace(mapped))
        {
            return mapped;
        }

        return string.IsNullOrWhiteSpace(options.DefaultTargetCalendarId)
            ? sourceCalendar.CalendarKey
            : options.DefaultTargetCalendarId;
    }

    private static CalendarEvent CloneForComparison(CalendarEvent calendarEvent)
    {
        return new CalendarEvent
        {
            Id = calendarEvent.Id,
            GoogleEventId = calendarEvent.GoogleEventId,
            LastSyncedGoogleEtag = calendarEvent.LastSyncedGoogleEtag,
            CalendarId = calendarEvent.CalendarId,
            Title = calendarEvent.Title,
            Description = calendarEvent.Description,
            Location = calendarEvent.Location,
            Start = calendarEvent.Start,
            End = calendarEvent.End,
            IsAllDay = calendarEvent.IsAllDay,
            ColorId = calendarEvent.ColorId,
            RecurrenceJson = calendarEvent.RecurrenceJson,
            IsDeleted = calendarEvent.IsDeleted,
            UpdatedAt = calendarEvent.UpdatedAt,
            LastSyncedAt = calendarEvent.LastSyncedAt,
            IsDirty = calendarEvent.IsDirty,
            IsTodoLike = calendarEvent.IsTodoLike
        };
    }

    private static bool PromoteExistingEventToTodo(CalendarEvent existingEvent, CalendarEvent importedTodo, bool markDirty)
    {
        if (!importedTodo.IsTodoLike || existingEvent.IsTodoLike)
        {
            return false;
        }

        existingEvent.Description = TagService.UpdateTodoMarker(
            existingEvent.Description ?? importedTodo.Description,
            importedTodo.TodoPriority,
            importedTodo.TodoProgress);
        existingEvent.IsTodoLike = true;
        existingEvent.IsDirty |= markDirty;
        return true;
    }

    private static bool ApplyImportedColor(
        CalendarEvent existingEvent,
        CalendarEvent importedEvent,
        bool repairExistingColors,
        bool markDirty)
    {
        if (!repairExistingColors && (existingEvent.ColorId is not null || importedEvent.ColorId is null))
        {
            return false;
        }

        if (string.Equals(existingEvent.ColorId, importedEvent.ColorId, StringComparison.Ordinal))
        {
            return false;
        }

        existingEvent.ColorId = importedEvent.ColorId;
        existingEvent.IsDirty |= markDirty;
        return true;
    }

    private static bool ApplyImportedTodoDescription(
        CalendarEvent existingEvent,
        CalendarEvent importedEvent,
        bool repairExistingTodoDescriptions,
        bool markDirty)
    {
        if (!repairExistingTodoDescriptions || !existingEvent.IsTodoLike || !importedEvent.IsTodoLike)
        {
            return false;
        }

        var metadata = TagService.GetTodoMetadata(existingEvent) ?? TagService.GetTodoMetadata(importedEvent);
        var description = TagService.UpdateTodoMarker(
            TagService.GetTodoBodyForEditing(importedEvent.Description),
            metadata?.Priority,
            metadata?.Progress ?? 0);
        if (string.Equals(existingEvent.Description, description, StringComparison.Ordinal))
        {
            return false;
        }

        existingEvent.Description = description;
        existingEvent.IsDirty |= markDirty;
        return true;
    }
}

public sealed record FavGCalImportAnalysis(
    string SourceFolder,
    IReadOnlyList<FavGCalSourceCalendar> Calendars,
    int TotalEventCount,
    int UnrestoredTodoCount,
    int ParseErrorCount,
    IReadOnlyList<string> Warnings)
{
    private int _importClaimed;

    internal bool TryClaimForImport() =>
        Interlocked.CompareExchange(ref _importClaimed, 1, 0) == 0;
}

public sealed class FavGCalImportSourceChangedException : IOException
{
    public FavGCalImportSourceChangedException(string message) : base(message) { }
    public FavGCalImportSourceChangedException(string message, Exception innerException) : base(message, innerException) { }

    public bool GoogleCalendarVerificationCompleted { get; init; }
}

public sealed record FavGCalSourceCalendar(string SourcePath, string CalendarKey, string DisplayName, string? FeedUrl)
{
    public int EventCount { get; set; }
    public int UnrestoredTodoCount { get; set; }
    internal FavScheduleParseResult? ParseResult { get; set; }
    internal string? ContentSha256 { get; set; }
}

public sealed record FavGCalParsedEvent(
    FavGCalSourceCalendar SourceCalendar,
    CalendarEvent Event,
    int RawColorIndex = 0,
    bool MissingTodoMetadata = false,
    bool IsNativeTodo = false);
public sealed record FavGCalImportOptions(
    string SourceFolder,
    IReadOnlyDictionary<string, string> CalendarMappings,
    bool ImportSettings = true,
    bool SkipDuplicates = true,
    bool VerifyGoogleEventsBeforeImport = true,
    bool MarkImportedEventsDirty = true,
    string? DefaultTargetCalendarId = null,
    string? ComparisonZipPath = null,
    bool RepairExistingColors = false,
    bool RepairExistingTodoDescriptions = false,
    bool CreateUnmatchedEventsAsNew = false)
{
    public FavGCalImportAnalysis? ConfirmedAnalysis { get; init; }
    internal bool AnalysisAlreadyClaimed { get; init; }
}

public sealed record FavGCalImportResult(
    int ImportedCount,
    int LinkedExistingGoogleCount,
    int SkippedDuplicateCount,
    int CorrectedColorCount,
    int CorrectedTodoDescriptionCount,
    int UnrestoredTodoCount,
    int ParseErrorCount,
    IReadOnlyList<string> Warnings,
    GoogleCalendarComparisonSummary? ComparisonSummary)
{
    public string? PostCommitWarning { get; init; }
}
