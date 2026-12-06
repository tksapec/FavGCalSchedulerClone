using System.IO.Compression;
using System.Text;
using Google.Apis.Calendar.v3.Data;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.Application.Services;
using FavGCalSchedulerClone.App.ViewModels;

namespace FavGCalSchedulerClone.Tests;

public sealed class FavGCalSchedulerImportServiceTests : IAsyncLifetime
{
    private readonly TestTempDirectory _temporaryFiles = new("renewal-fav-import-service");
    private readonly List<MainViewModel> _viewModels = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var viewModel in _viewModels)
        {
            await viewModel.StopAndDrainForShutdownAsync();
        }
        _temporaryFiles.Dispose();
    }

    private MainViewModel Track(MainViewModel viewModel)
    {
        _viewModels.Add(viewModel);
        return viewModel;
    }

    [Fact]
    public void ExtractCalendarIdFromFeedUrl_DecodesLegacyGoogleFeedUrl()
    {
        var id = FavGCalSchedulerImportService.ExtractCalendarIdFromFeedUrl(
            "https://www.google.com/calendar/feeds/user%40example.com/private/full");

        Assert.Equal("user@example.com", id);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(1, "1")]
    [InlineData(2, "2")]
    [InlineData(11, "11")]
    [InlineData(12, null)]
    [InlineData(-1, null)]
    public void MapLegacyColorToGoogleColorId_UsesLegacyLabelPalette(int rawColorIndex, string? expected)
    {
        Assert.Equal(expected, FavGCalSchedulerImportService.MapLegacyColorToGoogleColorId(rawColorIndex));
    }

    [Fact]
    public async Task AnalyzeAsync_ReadsScheduleIniAndFavCalEvents()
    {
        var sourceFolder = CreateLegacyFolder();
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var service = new FavGCalSchedulerImportService(repository);

        var analysis = await service.AnalyzeAsync(sourceFolder);

        Assert.Single(analysis.Calendars);
        Assert.Equal(1, analysis.TotalEventCount);
        Assert.Equal("user@example.com", analysis.Calendars[0].CalendarKey);
        Assert.Equal("Private", analysis.Calendars[0].DisplayName);
    }

    [Fact]
    public async Task AnalyzeAsync_CountsCorruptCandidateRecordAndImportKeepsValidNeighbor()
    {
        var sourceFolder = CreateLegacyFolder();
        var secondPath = Path.Combine(sourceFolder, "FavSchedule2.favcal");
        var broken = CreateFavCalBytes(0x01, "corrupt candidate");
        var recordStart = FindRecordStart(broken);
        var titleLength = BitConverter.ToInt32(broken, recordStart + 34);
        BitConverter.GetBytes(32769).CopyTo(broken, recordStart + 38 + titleLength * 2 + 2);
        Assert.Equal(0x01, broken[recordStart + 2]);
        await File.WriteAllBytesAsync(secondPath, broken);
        var parser = new FavScheduleParser();
        var brokenParse = parser.Parse(await parser.ReadSnapshotAsync(secondPath), "user@example.com");
        Assert.Equal(1, brokenParse.RejectedRecordCount);
        await File.AppendAllTextAsync(Path.Combine(sourceFolder, "schedule.ini"), Environment.NewLine + "item1=.\\FavSchedule2.favcal" + Environment.NewLine);
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var service = new FavGCalSchedulerImportService(repository);

        var analysis = await service.AnalyzeAsync(sourceFolder);
        var result = await service.ImportAsync(new FavGCalImportOptions(sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" }));

        Assert.Equal(1, analysis.TotalEventCount);
        Assert.True(analysis.ParseErrorCount == 1,
            $"parseErrors={analysis.ParseErrorCount}; calendars={string.Join(" | ", analysis.Calendars.Select(item => $"{Path.GetFileName(item.SourcePath)}:{item.EventCount}"))}; warnings={string.Join(" | ", analysis.Warnings)}");
        Assert.Contains(analysis.Warnings, warning => warning.Contains("1 件のレコードを形式不正として除外", StringComparison.Ordinal));
        Assert.Equal(1, result.ImportedCount);
        Assert.Equal(1, result.ParseErrorCount);
        Assert.DoesNotContain(result.Warnings, warning => warning.Contains("Legacy todo", StringComparison.Ordinal));
        var imported = await repository.LoadEventsAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue);
        Assert.Equal("Legacy todo #todoA56%", Assert.Single(imported).Title);
    }

    [Fact]
    public async Task ImportAsync_RejectsFilesChangedAfterConfirmedAnalysisBeforeSaving()
    {
        var sourceFolder = CreateLegacyFolder();
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var service = new FavGCalSchedulerImportService(repository);
        var analysis = await service.AnalyzeAsync(sourceFolder);
        await File.AppendAllTextAsync(Path.Combine(sourceFolder, "FavSchedule1.favcal"), "changed");

        var exception = await Assert.ThrowsAsync<FavGCalImportSourceChangedException>(() => service.ImportAsync(new FavGCalImportOptions(
            sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" })
        {
            ConfirmedAnalysis = analysis
        }));

        Assert.Contains("解析確認後", exception.Message, StringComparison.Ordinal);
        Assert.Empty(await repository.LoadEventsAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue));
    }

    [Fact]
    public async Task ImportAsync_ConsumesConfirmedAnalysisOnceWithoutMutatingParsedRecords()
    {
        var sourceFolder = CreateLegacyFolder();
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var service = new FavGCalSchedulerImportService(repository);
        var analysis = await service.AnalyzeAsync(sourceFolder);
        var options = new FavGCalImportOptions(sourceFolder,
            new Dictionary<string, string> { [analysis.Calendars[0].CalendarKey] = "primary" })
        {
            ConfirmedAnalysis = analysis
        };

        var first = await service.ImportAsync(options);
        var storedBeforeReuse = await repository.LoadEventsAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ImportAsync(options));

        Assert.Equal(1, first.ImportedCount);
        Assert.Equal("user@example.com", analysis.Calendars[0].ParseResult!.Events[0].Event.CalendarId);
        var storedAfterReuse = await repository.LoadEventsAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue);
        Assert.Single(storedBeforeReuse);
        Assert.Equal(storedBeforeReuse.Select(item => item.Id), storedAfterReuse.Select(item => item.Id));
        Assert.Equal("primary", Assert.Single(storedAfterReuse).CalendarId);
    }

    [Fact]
    public async Task ImportFavGCalSchedulerAsync_StaleConfirmedAnalysisStopsBeforeSettingsCalendarStateAndPull()
    {
        var sourceFolder = CreateLegacyFolder();
        await File.AppendAllTextAsync(Path.Combine(sourceFolder, "schedule.ini"), "\n[DISP_INFO]\nDeletePopup=0\n");
        var oauthPath = Path.Combine(sourceFolder, "synthetic-client.json");
        await File.WriteAllTextAsync(oauthPath, "{\"installed\":{\"client_id\":\"synthetic\"}}");
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        var api = new SyntheticImportGoogleCalendarApi();
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository, api)));
        await viewModel.InitializeAsync();
        await viewModel.SetOAuthClientJsonPathAsync(oauthPath);
        var beforeSettings = await repository.LoadSettingsAsync();
        var beforeCalendars = viewModel.AvailableCalendars.Select(item => (item.Id, item.IsSelected)).ToArray();
        var wasConfirmBeforeDelete = viewModel.ConfirmBeforeDelete;
        var pullCalls = 0;
        var settingsSaveCalls = 0;
        var reloadCalls = 0;
        var refreshCalls = 0;
        viewModel.ImportPullActionForTest = (_, _, _) => { pullCalls++; return Task.FromResult(0); };
        viewModel.ImportSettingsActionForTest = () => { settingsSaveCalls++; return Task.CompletedTask; };
        viewModel.ImportCalendarReloadActionForTest = () => { reloadCalls++; return Task.CompletedTask; };
        viewModel.ImportRefreshActionForTest = () => { refreshCalls++; return Task.CompletedTask; };

        await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.ImportFavGCalSchedulerAsync(
            new FavGCalImportOptions(sourceFolder,
                new Dictionary<string, string> { ["user@example.com"] = "unlisted-target" },
                ImportSettings: true,
                VerifyGoogleEventsBeforeImport: true)));

        Assert.Equal(0, pullCalls);
        Assert.Equal(0, settingsSaveCalls);
        Assert.Equal(beforeCalendars, viewModel.AvailableCalendars.Select(item => (item.Id, item.IsSelected)).ToArray());
        Assert.Equal(wasConfirmBeforeDelete, viewModel.ConfirmBeforeDelete);
        Assert.Equal(beforeSettings.ActiveCalendarId, (await repository.LoadSettingsAsync()).ActiveCalendarId);
        Assert.Empty(await repository.LoadEventsAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue));

        var analysis = await viewModel.AnalyzeFavGCalSchedulerImportAsync(sourceFolder);
        await File.AppendAllTextAsync(Path.Combine(sourceFolder, "FavSchedule1.favcal"), "source changed after confirmation");
        await Assert.ThrowsAsync<FavGCalImportSourceChangedException>(() => viewModel.ImportFavGCalSchedulerAsync(
            new FavGCalImportOptions(sourceFolder,
                new Dictionary<string, string> { ["user@example.com"] = "unlisted-target" },
                ImportSettings: true,
                VerifyGoogleEventsBeforeImport: true)
            {
                ConfirmedAnalysis = analysis
            }));

        Assert.Equal(0, pullCalls);
        Assert.Equal(0, settingsSaveCalls);
        Assert.Equal(0, reloadCalls);
        Assert.Equal(0, refreshCalls);
        Assert.Equal(1, api.ClientCreationCount);
        Assert.Equal(wasConfirmBeforeDelete, viewModel.ConfirmBeforeDelete);
        Assert.Equal(beforeCalendars, viewModel.AvailableCalendars.Select(item => (item.Id, item.IsSelected)).ToArray());
        var afterSettings = await repository.LoadSettingsAsync();
        Assert.Equal(beforeSettings.OAuthClientJsonPath, afterSettings.OAuthClientJsonPath);
        Assert.Equal(beforeSettings.ActiveCalendarId, afterSettings.ActiveCalendarId);
        Assert.Equal(beforeSettings.VisibleCalendarIds, afterSettings.VisibleCalendarIds);
        Assert.Empty(await repository.LoadEventsAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue));
        await viewModel.StopAndDrainForShutdownAsync();
    }

    [Theory]
    [InlineData("folder")]
    [InlineData("added-calendar")]
    [InlineData("removed-calendar")]
    public async Task ImportFavGCalSchedulerAsync_ChangedFolderOrFileSetStopsBeforePull(string mutation)
    {
        var sourceFolder = CreateLegacyFolder();
        var otherFolder = CreateLegacyFolder();
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        var api = new SyntheticImportGoogleCalendarApi();
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository, api)));
        await viewModel.InitializeAsync();
        var oauthPath = Path.Combine(sourceFolder, "synthetic-client.json");
        await File.WriteAllTextAsync(oauthPath, "{\"installed\":{\"client_id\":\"synthetic\"}}");
        await viewModel.SetOAuthClientJsonPathAsync(oauthPath);
        var analysis = await viewModel.AnalyzeFavGCalSchedulerImportAsync(sourceFolder);
        var requestedFolder = sourceFolder;

        switch (mutation)
        {
            case "folder":
                requestedFolder = otherFolder;
                break;
            case "added-calendar":
                var addedPath = Path.Combine(sourceFolder, "FavSchedule2.favcal");
                await File.WriteAllBytesAsync(addedPath, CreateFavCalBytes(0x01, "Added calendar"));
                await File.AppendAllTextAsync(Path.Combine(sourceFolder, "schedule.ini"), $"{Environment.NewLine}item1=.\\FavSchedule2.favcal{Environment.NewLine}");
                break;
            case "removed-calendar":
                await File.WriteAllTextAsync(Path.Combine(sourceFolder, "schedule.ini"), "[CALENDAR_ITEM]\ncount=0\n");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mutation));
        }

        var pullCalls = 0;
        var settingsSaveCalls = 0;
        viewModel.ImportPullActionForTest = (_, _, _) => { pullCalls++; return Task.FromResult(0); };
        viewModel.ImportSettingsActionForTest = () => { settingsSaveCalls++; return Task.CompletedTask; };

        await Assert.ThrowsAsync<FavGCalImportSourceChangedException>(() => viewModel.ImportFavGCalSchedulerAsync(
            new FavGCalImportOptions(requestedFolder,
                new Dictionary<string, string> { [analysis.Calendars[0].CalendarKey] = "primary" },
                ImportSettings: true,
                VerifyGoogleEventsBeforeImport: true)
            {
                ConfirmedAnalysis = analysis
            }));

        Assert.Equal(0, pullCalls);
        Assert.Equal(0, settingsSaveCalls);
        Assert.Equal(1, api.ClientCreationCount);
        Assert.Empty(await repository.LoadEventsAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue));
        await viewModel.StopAndDrainForShutdownAsync();
    }

    [Fact]
    public async Task ImportAsync_PreservesLegacyFieldsAndGoogleEventId()
    {
        var sourceFolder = CreateLegacyFolder();
        var dbPath = Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        var service = new FavGCalSchedulerImportService(repository);

        var result = await service.ImportAsync(new FavGCalImportOptions(
            sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" }));

        var events = await repository.LoadEventsAsync(
            new DateTimeOffset(2026, 5, 16, 0, 0, 0, TimeZoneInfo.Local.BaseUtcOffset),
            new DateTimeOffset(2026, 5, 17, 0, 0, 0, TimeZoneInfo.Local.BaseUtcOffset));

        Assert.Equal(1, result.ImportedCount);
        var item = Assert.Single(events);
        Assert.Equal("Legacy todo #todoA56%", item.Title);
        Assert.Equal("Meeting room", item.Location);
        Assert.Equal("Body #Holiday", item.Description);
        Assert.Equal("legacyevent123", item.GoogleEventId);
        Assert.Equal("primary", item.CalendarId);
        Assert.True(item.IsDirty);
        Assert.True(item.IsTodoLike);
        Assert.False(TagService.IsHoliday(item));
        Assert.Equal("5", item.ColorId);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(1, "1")]
    [InlineData(2, "2")]
    public async Task ImportAsync_ReadsLegacyLabelColorFromPackedField(int legacyColorIndex, string? expectedColorId)
    {
        var sourceFolder = CreateLegacyFolder(legacyColorIndex: legacyColorIndex, unrelatedValueAt8: 11);
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var service = new FavGCalSchedulerImportService(repository);

        await service.ImportAsync(new FavGCalImportOptions(
            sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" }));

        var events = await repository.LoadEventsAsync(
            new DateTimeOffset(2026, 5, 16, 0, 0, 0, TimeZoneInfo.Local.BaseUtcOffset),
            new DateTimeOffset(2026, 5, 17, 0, 0, 0, TimeZoneInfo.Local.BaseUtcOffset));

        Assert.Equal(expectedColorId, Assert.Single(events).ColorId);
    }

    [Fact]
    public async Task ImportAsync_ReadsLegacyTodoRecordWhenMetadataIsPresent()
    {
        var sourceFolder = CreateLegacyFolder(recordKind: 0x06);
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var service = new FavGCalSchedulerImportService(repository);

        var result = await service.ImportAsync(new FavGCalImportOptions(
            sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" }));

        var events = await repository.LoadEventsAsync(
            new DateTimeOffset(2026, 5, 16, 0, 0, 0, TimeZoneInfo.Local.BaseUtcOffset),
            new DateTimeOffset(2026, 5, 17, 0, 0, 0, TimeZoneInfo.Local.BaseUtcOffset));

        var item = Assert.Single(events);
        Assert.Equal(1, result.ImportedCount);
        Assert.Equal(0, result.UnrestoredTodoCount);
        Assert.True(item.IsTodoLike);
        Assert.Equal("A", item.TodoPriority);
        Assert.Equal(56, item.TodoProgress);
        Assert.Equal("5", item.ColorId);
    }

    [Theory]
    [InlineData(0, 0, "A", false)]
    [InlineData(90, 5, "F", false)]
    [InlineData(100, 2, "C", true)]
    public async Task ImportAsync_RestoresNativeTodoMetadataFromRecordTail(
        int progress,
        short priorityOrdinal,
        string expectedPriority,
        bool expectedDone)
    {
        var sourceFolder = CreateLegacyFolder(
            recordKind: 0x06,
            title: "Legacy native todo",
            todoProgress: progress,
            todoPriorityOrdinal: priorityOrdinal);
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var service = new FavGCalSchedulerImportService(repository);

        var result = await service.ImportAsync(new FavGCalImportOptions(
            sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" }));

        var events = await repository.LoadEventsAsync(
            new DateTimeOffset(2026, 5, 16, 0, 0, 0, TimeZoneInfo.Local.BaseUtcOffset),
            new DateTimeOffset(2026, 5, 17, 0, 0, 0, TimeZoneInfo.Local.BaseUtcOffset));

        var item = Assert.Single(events);
        Assert.Equal(1, result.ImportedCount);
        Assert.Equal(0, result.UnrestoredTodoCount);
        Assert.True(item.IsTodoLike);
        Assert.Equal(expectedPriority, item.TodoPriority);
        Assert.Equal(progress, item.TodoProgress);
        Assert.Equal(expectedDone, item.IsTodoDone);
        Assert.Contains($"#todo{expectedPriority}{progress}%", item.Description);
        Assert.Equal("legacyevent123", item.GoogleEventId);
        Assert.Equal("5", item.ColorId);
    }

    [Fact]
    public async Task ImportAsync_ReportsLegacyTodoWithoutRecoverableMetadataInsteadOfGuessing()
    {
        var sourceFolder = CreateLegacyFolder(recordKind: 0x06, title: "Legacy local todo");
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var service = new FavGCalSchedulerImportService(repository);

        var analysis = await service.AnalyzeAsync(sourceFolder);
        var result = await service.ImportAsync(new FavGCalImportOptions(
            sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" }));

        Assert.Equal(0, analysis.TotalEventCount);
        Assert.Equal(1, analysis.UnrestoredTodoCount);
        Assert.Equal(0, result.ImportedCount);
        Assert.Equal(1, result.UnrestoredTodoCount);
        Assert.Contains(result.Warnings, warning => warning.Contains("末尾の優先度/進捗値", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(101, 0)]
    [InlineData(50, -1)]
    [InlineData(50, 6)]
    public async Task ImportAsync_RejectsNativeTodoMetadataOutsideLegacyRange(int progress, short priorityOrdinal)
    {
        var sourceFolder = CreateLegacyFolder(
            recordKind: 0x06,
            title: "Invalid native todo",
            todoProgress: progress,
            todoPriorityOrdinal: priorityOrdinal);
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var service = new FavGCalSchedulerImportService(repository);

        var result = await service.ImportAsync(new FavGCalImportOptions(
            sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" }));

        Assert.Equal(0, result.ImportedCount);
        Assert.Equal(1, result.UnrestoredTodoCount);
    }

    [Fact]
    public async Task ImportAsync_LinksExistingGoogleEventWithoutDuplicating()
    {
        var sourceFolder = CreateLegacyFolder();
        var dbPath = Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "existing",
            CalendarId = "primary",
            GoogleEventId = "legacyevent123",
            Start = new DateTimeOffset(2026, 5, 16, 9, 0, 0, TimeZoneInfo.Local.BaseUtcOffset),
            End = new DateTimeOffset(2026, 5, 16, 10, 0, 0, TimeZoneInfo.Local.BaseUtcOffset)
        });
        var service = new FavGCalSchedulerImportService(repository);

        var result = await service.ImportAsync(new FavGCalImportOptions(
            sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" }));

        var events = await repository.LoadEventsAsync(
            new DateTimeOffset(2026, 5, 16, 0, 0, 0, TimeZoneInfo.Local.BaseUtcOffset),
            new DateTimeOffset(2026, 5, 17, 0, 0, 0, TimeZoneInfo.Local.BaseUtcOffset));

        Assert.Equal(0, result.ImportedCount);
        Assert.Equal(1, result.LinkedExistingGoogleCount);
        Assert.Equal(1, result.CorrectedColorCount);
        Assert.Equal("5", Assert.Single(events).ColorId);
    }

    [Fact]
    public async Task ImportAsync_FillsMissingColorWhenDuplicateIsSkipped()
    {
        var sourceFolder = CreateLegacyFolder(legacyColorIndex: 2);
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Legacy todo #todoA56%",
            Location = "Meeting room",
            CalendarId = "primary",
            Start = new DateTimeOffset(2026, 5, 16, 9, 0, 0, TimeZoneInfo.Local.BaseUtcOffset),
            End = new DateTimeOffset(2026, 5, 16, 10, 0, 0, TimeZoneInfo.Local.BaseUtcOffset)
        });
        var service = new FavGCalSchedulerImportService(repository);

        var result = await service.ImportAsync(new FavGCalImportOptions(
            sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" }));

        var events = await repository.LoadEventsAsync(
            new DateTimeOffset(2026, 5, 16, 0, 0, 0, TimeZoneInfo.Local.BaseUtcOffset),
            new DateTimeOffset(2026, 5, 17, 0, 0, 0, TimeZoneInfo.Local.BaseUtcOffset));

        Assert.Equal(1, result.SkippedDuplicateCount);
        Assert.Equal(1, result.CorrectedColorCount);
        Assert.Equal("2", Assert.Single(events).ColorId);
    }

    [Fact]
    public async Task ImportAsync_DoesNotReplaceExistingColorWithoutRepairOption()
    {
        var sourceFolder = CreateLegacyFolder(legacyColorIndex: 2);
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "existing",
            CalendarId = "primary",
            GoogleEventId = "legacyevent123",
            ColorId = "9",
            Start = new DateTimeOffset(2026, 5, 16, 9, 0, 0, TimeZoneInfo.Local.BaseUtcOffset),
            End = new DateTimeOffset(2026, 5, 16, 10, 0, 0, TimeZoneInfo.Local.BaseUtcOffset)
        });
        var service = new FavGCalSchedulerImportService(repository);

        var result = await service.ImportAsync(new FavGCalImportOptions(
            sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" }));

        var item = await repository.FindEventByGoogleEventIdAsync("primary", "legacyevent123");
        Assert.Equal(0, result.CorrectedColorCount);
        Assert.Equal("9", item!.ColorId);
    }

    [Fact]
    public async Task ImportAsync_RepairOptionClearsIncorrectColorForWhiteLegacyLabel()
    {
        var sourceFolder = CreateLegacyFolder(legacyColorIndex: 0);
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "existing",
            CalendarId = "primary",
            GoogleEventId = "legacyevent123",
            ColorId = "9",
            Start = new DateTimeOffset(2026, 5, 16, 9, 0, 0, TimeZoneInfo.Local.BaseUtcOffset),
            End = new DateTimeOffset(2026, 5, 16, 10, 0, 0, TimeZoneInfo.Local.BaseUtcOffset)
        });
        var service = new FavGCalSchedulerImportService(repository);

        var result = await service.ImportAsync(new FavGCalImportOptions(
            sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" },
            RepairExistingColors: true));

        var item = await repository.FindEventByGoogleEventIdAsync("primary", "legacyevent123");
        Assert.Equal(1, result.CorrectedColorCount);
        Assert.Null(item!.ColorId);
    }

    [Fact]
    public async Task ImportAsync_PromotesPreviouslyImportedGoogleEventWhenNativeTodoIsReimported()
    {
        var sourceFolder = CreateLegacyFolder(
            recordKind: 0x06,
            title: "Legacy native todo",
            todoProgress: 90,
            todoPriorityOrdinal: 5,
            legacyColorIndex: 2);
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Legacy native todo",
            Description = "Body #Holiday",
            CalendarId = "primary",
            GoogleEventId = "legacyevent123",
            ColorId = "9",
            Start = new DateTimeOffset(2026, 5, 16, 9, 0, 0, TimeZoneInfo.Local.BaseUtcOffset),
            End = new DateTimeOffset(2026, 5, 16, 10, 0, 0, TimeZoneInfo.Local.BaseUtcOffset)
        });
        var service = new FavGCalSchedulerImportService(repository);

        var result = await service.ImportAsync(new FavGCalImportOptions(
            sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" },
            RepairExistingColors: true));

        var events = await repository.LoadEventsAsync(
            new DateTimeOffset(2026, 5, 16, 0, 0, 0, TimeZoneInfo.Local.BaseUtcOffset),
            new DateTimeOffset(2026, 5, 17, 0, 0, 0, TimeZoneInfo.Local.BaseUtcOffset));

        var item = Assert.Single(events);
        Assert.Equal(0, result.ImportedCount);
        Assert.Equal(1, result.LinkedExistingGoogleCount);
        Assert.Equal(1, result.CorrectedColorCount);
        Assert.Equal("2", item.ColorId);
        Assert.True(item.IsTodoLike);
        Assert.Equal("F", item.TodoPriority);
        Assert.Equal(90, item.TodoProgress);
        Assert.Contains("#todoF90%", item.Description);
    }

    [Fact]
    public async Task ImportAsync_PreservesMultilineBodyForNewNativeTodo()
    {
        var body = $"first line{Environment.NewLine}{Environment.NewLine}second line";
        var sourceFolder = CreateLegacyFolder(
            recordKind: 0x06,
            title: "Multiline todo",
            description: body,
            todoProgress: 20,
            todoPriorityOrdinal: 0);
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var service = new FavGCalSchedulerImportService(repository);

        await service.ImportAsync(new FavGCalImportOptions(
            sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" }));

        var item = await repository.FindEventByGoogleEventIdAsync("primary", "legacyevent123");
        Assert.Equal(body, TagService.GetTodoBodyForEditing(item!.Description));
    }

    [Fact]
    public async Task ImportAsync_DoesNotReplaceExistingTodoBodyWithoutRepairOption()
    {
        var sourceFolder = CreateLegacyFolder(
            recordKind: 0x06,
            title: "Existing native todo",
            description: $"source line 1{Environment.NewLine}source line 2",
            todoProgress: 20,
            todoPriorityOrdinal: 0);
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Existing native todo",
            Description = "#todoF90%\nlocal text",
            CalendarId = "primary",
            GoogleEventId = "legacyevent123",
            IsTodoLike = true,
            Start = new DateTimeOffset(2026, 5, 16, 9, 0, 0, TimeZoneInfo.Local.BaseUtcOffset),
            End = new DateTimeOffset(2026, 5, 16, 10, 0, 0, TimeZoneInfo.Local.BaseUtcOffset)
        });
        var service = new FavGCalSchedulerImportService(repository);

        var result = await service.ImportAsync(new FavGCalImportOptions(
            sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" }));

        var item = await repository.FindEventByGoogleEventIdAsync("primary", "legacyevent123");
        Assert.Equal(0, result.CorrectedTodoDescriptionCount);
        Assert.Equal("local text", TagService.GetTodoBodyForEditing(item!.Description));
        Assert.Equal("F", item.TodoPriority);
        Assert.Equal(90, item.TodoProgress);
    }

    [Fact]
    public async Task ImportAsync_RepairOptionRestoresExistingTodoBodyAndKeepsMetadata()
    {
        var sourceBody = $"source line 1{Environment.NewLine}{Environment.NewLine}source line 2";
        var sourceFolder = CreateLegacyFolder(
            recordKind: 0x06,
            title: "Existing native todo",
            description: sourceBody,
            todoProgress: 20,
            todoPriorityOrdinal: 0);
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Existing native todo",
            Description = "#todoF90% flattened source text",
            CalendarId = "primary",
            GoogleEventId = "legacyevent123",
            IsTodoLike = true,
            Start = new DateTimeOffset(2026, 5, 16, 9, 0, 0, TimeZoneInfo.Local.BaseUtcOffset),
            End = new DateTimeOffset(2026, 5, 16, 10, 0, 0, TimeZoneInfo.Local.BaseUtcOffset)
        });
        var service = new FavGCalSchedulerImportService(repository);

        var result = await service.ImportAsync(new FavGCalImportOptions(
            sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" },
            RepairExistingTodoDescriptions: true));

        var item = await repository.FindEventByGoogleEventIdAsync("primary", "legacyevent123");
        Assert.Equal(1, result.CorrectedTodoDescriptionCount);
        Assert.Equal(sourceBody, TagService.GetTodoBodyForEditing(item!.Description));
        Assert.Equal("F", item.TodoPriority);
        Assert.Equal(90, item.TodoProgress);
    }

    [Fact]
    public async Task ImportFavGCalSchedulerAsync_CanApplyLegacySettings()
    {
        var sourceFolder = CreateLegacyFolder();
        await File.AppendAllTextAsync(Path.Combine(sourceFolder, "FavGCalScheduler.ini"), """
            [DISP_INFO]
            count=2
            item0=disp-value
            DeletePopup=1
            AppClose=0
            EditScheduleWindowHide=1
            StartWeekdayIndex=1
            WeekdayType=2
            FontSize=2
            BottomInfoFontSize=0
            ToDoRunLimitMonthCount=3
            ToDoCompLimitMonthCount=12
            [APP_INFO]
            count=30
            item0=app-value
            CreateScheduleNoHistory=0
            ScheduleDeaultAllDay=0
            ScheduleDeaultAlarmIndex=3
            [SYNC_INFO]
            AddEditDelSync=1
            SyncIntervalMin=120
            """);
        var dbPath = Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();

        var analysis = await viewModel.AnalyzeFavGCalSchedulerImportAsync(sourceFolder);
        await viewModel.ImportFavGCalSchedulerAsync(new FavGCalImportOptions(
            sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" },
            VerifyGoogleEventsBeforeImport: false) { ConfirmedAnalysis = analysis });

        Assert.True(viewModel.ConfirmBeforeDelete);
        Assert.False(viewModel.CloseButtonExitsApplication);
        Assert.False(viewModel.DefaultNewEventIsAllDay);
        var settings = viewModel.CreateSettingsSnapshot();
        Assert.True(settings.HideMainWindowWhileEditingSchedule);
        Assert.True(settings.WeekStartsOnMonday);
        Assert.Equal(WeekdayDisplayType.JapaneseShort, settings.WeekdayDisplayType);
        Assert.Equal(3, settings.CalendarLabelFontSizeIndex);
        Assert.Equal(1, settings.SideListFontSizeIndex);
        Assert.Equal(3, settings.IncompleteTodoDisplayPeriodMonths);
        Assert.Equal(12, settings.CompletedTodoDisplayPeriodMonths);
        Assert.True(settings.ReuseLastScheduleInput);
        Assert.Equal(10, settings.DefaultScheduleReminderMinutes);
        Assert.True(settings.SyncAfterLocalChange);
        Assert.Equal(120, settings.AutomaticSyncIntervalMinutes);
    }

    [Fact]
    public async Task ImportFavGCalSchedulerAsync_PreservesSettingsNotPresentInLegacyIni()
    {
        var sourceFolder = CreateLegacyFolder();
        await File.AppendAllTextAsync(Path.Combine(sourceFolder, "FavGCalScheduler.ini"), """
            [DISP_INFO]
            AppClose=1
            [OTHER]
            DeletePopup=1
            ScheduleDeaultAllDay=1
            """);
        var dbPath = Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();
        await viewModel.SaveApplicationSettingsAsync(0, false, false, false);

        var analysis = await viewModel.AnalyzeFavGCalSchedulerImportAsync(sourceFolder);
        await viewModel.ImportFavGCalSchedulerAsync(new FavGCalImportOptions(
            sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" },
            VerifyGoogleEventsBeforeImport: false) { ConfirmedAnalysis = analysis });

        Assert.False(viewModel.ConfirmBeforeDelete);
        Assert.False(viewModel.CloseButtonExitsApplication);
        Assert.False(viewModel.DefaultNewEventIsAllDay);
    }

    [Fact]
    public async Task ImportFavGCalSchedulerAsync_ReportsPostCommitSettingsAndRefreshFailuresAsSaved()
    {
        var sourceFolder = CreateLegacyFolder();
        var dbPath = Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();
        var settingsCalls = 0;
        var applySettingsCalls = 0;
        var calendarSelectionCalls = 0;
        var reloadCalls = 0;
        var refreshCalls = 0;
        viewModel.ImportApplySettingsActionForTest = () =>
        {
            applySettingsCalls++;
            return Task.FromException(new IOException("sidecar read failure sentinel"));
        };
        viewModel.ImportCalendarSelectionActionForTest = () =>
        {
            calendarSelectionCalls++;
            return Task.FromException(new InvalidOperationException("collection update failure sentinel"));
        };
        viewModel.ImportSettingsActionForTest = () =>
        {
            settingsCalls++;
            return Task.FromException(new IOException("settings failure sentinel"));
        };
        viewModel.ImportCalendarReloadActionForTest = () =>
        {
            reloadCalls++;
            return Task.FromException(new IOException("reload failure sentinel"));
        };
        viewModel.ImportRefreshActionForTest = () =>
        {
            refreshCalls++;
            return Task.FromException(new IOException("refresh failure sentinel"));
        };

        var analysis = await viewModel.AnalyzeFavGCalSchedulerImportAsync(sourceFolder);
        var result = await viewModel.ImportFavGCalSchedulerAsync(new FavGCalImportOptions(
            sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" },
            ImportSettings: true,
            VerifyGoogleEventsBeforeImport: false) { ConfirmedAnalysis = analysis });

        Assert.Equal(1, result.ImportedCount);
        Assert.Contains("保存済み", result.PostCommitWarning, StringComparison.Ordinal);
        Assert.Contains("旧設定を反映できませんでした", result.PostCommitWarning, StringComparison.Ordinal);
        Assert.Contains("カレンダー選択を反映できませんでした", result.PostCommitWarning, StringComparison.Ordinal);
        Assert.DoesNotContain("failure sentinel", result.PostCommitWarning, StringComparison.Ordinal);
        Assert.Contains("保存済み", viewModel.Status, StringComparison.Ordinal);
        Assert.Equal(1, settingsCalls);
        Assert.Equal(1, applySettingsCalls);
        Assert.Equal(1, calendarSelectionCalls);
        Assert.Equal(1, reloadCalls);
        Assert.Equal(1, refreshCalls);
        var stored = Assert.Single(await repository.LoadEventsAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue));
        Assert.Equal("Legacy todo #todoA56%", stored.Title);
        await viewModel.StopAndDrainForShutdownAsync();
    }

    [Fact]
    public async Task CompareService_LoadsZipAndMatchesImportedEvent()
    {
        var zipPath = CreateIcalZip();
        var sourceFolder = CreateLegacyFolder();
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var importService = new FavGCalSchedulerImportService(repository);
        var compareService = new GoogleCalendarExportCompareService();

        await importService.ImportAsync(new FavGCalImportOptions(
            sourceFolder,
            new Dictionary<string, string> { ["user@example.com"] = "primary" }));
        var imported = await repository.LoadEventsAsync(
            new DateTimeOffset(2026, 5, 16, 0, 0, 0, TimeZoneInfo.Local.BaseUtcOffset),
            new DateTimeOffset(2026, 5, 17, 0, 0, 0, TimeZoneInfo.Local.BaseUtcOffset));
        var exported = await compareService.LoadFromZipAsync(zipPath);

        var summary = compareService.Compare(imported, exported.Events);

        Assert.Equal("Private", exported.CalendarName);
        Assert.Single(exported.Events);
        Assert.Equal(1, summary.MatchedCount);
        Assert.Equal(0, summary.LocalOnlyCount);
        Assert.Equal(0, summary.ExportOnlyCount);
    }

    private string CreateLegacyFolder(
        byte recordKind = 0x01,
        string title = "Legacy todo #todoA56%",
        string description = "Body #Holiday",
        int? todoProgress = null,
        short? todoPriorityOrdinal = null,
        int legacyColorIndex = 5,
        int unrelatedValueAt8 = 0)
    {
        var folder = Path.Combine(_temporaryFiles.RootPath, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "schedule.ini"), """
            [VERSION]
            version=2.0.1
            [CALENDAR_ITEM]
            count=1
            item0=.\FavSchedule1.favcal
            disp0=1
            """);
        File.WriteAllBytes(
            Path.Combine(folder, "FavSchedule1.favcal"),
            CreateFavCalBytes(recordKind, title, description, todoProgress, todoPriorityOrdinal, legacyColorIndex, unrelatedValueAt8));
        return folder;
    }

    private string CreateIcalZip()
    {
        var zipPath = Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.zip");
        var ics = """
            BEGIN:VCALENDAR
            PRODID:-//Google Inc//Google Calendar 70.9054//EN
            VERSION:2.0
            CALSCALE:GREGORIAN
            METHOD:PUBLISH
            X-WR-CALNAME:Private
            X-WR-TIMEZONE:Asia/Tokyo
            BEGIN:VEVENT
            DTSTART:20260516T000000Z
            DTEND:20260516T010000Z
            UID:legacyevent123
            SUMMARY:Legacy todo #todoA56%
            LOCATION:Meeting room
            DESCRIPTION:Body #Holiday
            END:VEVENT
            END:VCALENDAR
            """.Replace("\r\n", "\n").Replace("\n", "\r\n");
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        var entry = archive.CreateEntry("user@example.com.ics");
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(ics);
        return zipPath;
    }

    private static byte[] CreateFavCalBytes(
        byte recordKind,
        string title,
        string description = "Body #Holiday",
        int? todoProgress = null,
        short? todoPriorityOrdinal = null,
        int legacyColorIndex = 5,
        int unrelatedValueAt8 = 0)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode);
        writer.Write(Encoding.Unicode.GetBytes("FavSchedule"));
        writer.Write(new byte[32]);
        WriteHeaderString(writer, "Private");
        WriteHeaderString(writer, "https://www.google.com/calendar/feeds/user%40example.com/private/full");
        writer.Write(new byte[32]);

        writer.Write(new byte[] { 0x08, 0x00, recordKind, 0x00 });
        writer.Write((ushort)1);
        writer.Write((ushort)0);
        writer.Write(unrelatedValueAt8);
        writer.Write(new DateTimeOffset(2026, 5, 16, 9, 0, 0, TimeZoneInfo.Local.BaseUtcOffset).ToUnixTimeSeconds());
        writer.Write(new DateTimeOffset(2026, 5, 16, 10, 0, 0, TimeZoneInfo.Local.BaseUtcOffset).ToUnixTimeSeconds());
        writer.Write(60);
        writer.Write((ushort)(legacyColorIndex << 8));
        WriteFavString(writer, title);
        WriteFavString(writer, "Meeting room");
        WriteFavString(writer, description);
        writer.Write(0);
        WriteGoogleId(writer, "legacyevent123");
        if (todoProgress.HasValue && todoPriorityOrdinal.HasValue)
        {
            writer.Write(todoProgress.Value);
            writer.Write(todoPriorityOrdinal.Value);
        }

        return stream.ToArray();
    }

    private static int FindRecordStart(byte[] bytes)
    {
        for (var index = 0; index <= bytes.Length - 4; index++)
        {
            if (bytes[index] == 0x08 && bytes[index + 1] == 0x00 && bytes[index + 3] == 0x00)
                return index;
        }
        throw new InvalidDataException("FavSchedule fixture record marker was not found.");
    }

    private static void WriteHeaderString(BinaryWriter writer, string value)
    {
        writer.Write(Encoding.Unicode.GetBytes(value));
        writer.Write((ushort)0);
    }

    private static void WriteFavString(BinaryWriter writer, string value)
    {
        writer.Write(value.Length);
        writer.Write(Encoding.Unicode.GetBytes(value));
        writer.Write((ushort)0);
    }

    private static void WriteGoogleId(BinaryWriter writer, string value)
    {
        writer.Write(value.Length);
        writer.Write(Encoding.Unicode.GetBytes(value));
    }

    private sealed class SyntheticImportGoogleCalendarApi : IGoogleCalendarApi, IGoogleCalendarClient
    {
        public int ClientCreationCount { get; private set; }

        public Task<IGoogleCalendarClient> CreateClientAsync(string clientJsonPath, CancellationToken cancellationToken = default)
        {
            ClientCreationCount++;
            return Task.FromResult<IGoogleCalendarClient>(this);
        }

        public Task<IReadOnlyDictionary<string, EventDisplayColors>> LoadEventColorPaletteAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, EventDisplayColors>>(new Dictionary<string, EventDisplayColors>());

        public Task ClearTokensAsync() => Task.CompletedTask;

        public Task<IReadOnlyList<GoogleCalendarInfo>> ListCalendarsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<GoogleCalendarInfo>>([new GoogleCalendarInfo("work", "Synthetic work calendar")]);

        public Task<Event> InsertEventAsync(string calendarId, Event googleEvent, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Import validation must not insert Google events.");

        public Task<Event> UpdateEventAsync(string calendarId, string eventId, Event googleEvent, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Import validation must not update Google events.");

        public Task DeleteEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Import validation must not delete Google events.");

        public Task<Event> GetEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Import validation must not read Google events.");

        public Task<GoogleEventPage> ListEventsAsync(GoogleEventListRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Import validation must not list Google events.");

        public Task<IReadOnlyList<Event>> ListInstancesAsync(
            string calendarId,
            string recurringEventId,
            DateTimeOffset timeMin,
            DateTimeOffset timeMax,
            bool showDeleted,
            int maxResults,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Import validation must not list Google event instances.");
    }
}
