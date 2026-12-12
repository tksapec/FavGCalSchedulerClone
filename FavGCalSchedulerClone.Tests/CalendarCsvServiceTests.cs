using System.Text;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.App.ViewModels;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Tests;

public sealed class CalendarCsvServiceTests
{
    [Fact]
    public async Task ExportAsync_ReplacingHardLink_DoesNotModifyOriginal()
    {
        using var directory = new TempDirectory();
        var original = Path.Combine(directory.Path, "original.txt");
        var link = Path.Combine(directory.Path, "export.csv");
        await File.WriteAllTextAsync(original, "original");
        var start = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("/c");
        start.ArgumentList.Add("mklink");
        start.ArgumentList.Add("/H");
        start.ArgumentList.Add(link);
        start.ArgumentList.Add(original);
        using var process = System.Diagnostics.Process.Start(start)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        await new CalendarCsvService().ExportAsync([], link);
        Assert.Equal("original", await File.ReadAllTextAsync(original));
        Assert.Contains("Title", await File.ReadAllTextAsync(link));
    }
    [Fact]
    public async Task ExportAsync_WhenDestinationValidationFailsBeforeReplace_PreservesOriginal()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.Path, "events.csv");
        await File.WriteAllTextAsync(path, "existing");
        var calls = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => new CalendarCsvService().ExportAsync([], path,
            validateDestination: _ => { if (++calls == 3) throw new InvalidOperationException("changed"); }));
        Assert.Equal("existing", await File.ReadAllTextAsync(path));
        Assert.Single(Directory.GetFiles(directory.Path));
    }
    [Fact]
    public async Task ExportAsync_WhenCancelled_PreservesExistingFile()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.Path, "events.csv");
        await File.WriteAllTextAsync(path, "existing");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new CalendarCsvService().ExportAsync([], path, cancellation.Token));
        Assert.Equal("existing", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task ExportAsync_WritesBomAndEscapesFields()
    {
        using var directory = new TempDirectory();
        var csvPath = Path.Combine(directory.Path, "events.csv");
        var service = new CalendarCsvService();
        var events = new[]
        {
            new CalendarEvent
            {
                Title = "会議, \"重要\"",
                Description = "1行目\n2行目 #work",
                Location = "東京",
                CalendarId = "primary",
                Start = new DateTimeOffset(2026, 5, 16, 9, 0, 0, TimeSpan.Zero),
                End = new DateTimeOffset(2026, 5, 16, 10, 0, 0, TimeSpan.Zero),
                IsAllDay = false
            }
        };

        var result = await service.ExportAsync(events, csvPath);
        var bytes = await File.ReadAllBytesAsync(csvPath);
        var text = await File.ReadAllTextAsync(csvPath, Encoding.UTF8);

        Assert.Equal(1, result.ExportedCount);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes.Take(3).ToArray());
        Assert.Contains("\"会議, \"\"重要\"\"\"", text);
        Assert.Contains("\"1行目\n2行目 #work\"", text);
    }

    [Fact]
    public async Task ImportAsync_ReadsNormalAndTodoEvents()
    {
        using var directory = new TempDirectory();
        var csvPath = Path.Combine(directory.Path, "events.csv");
        await File.WriteAllTextAsync(csvPath, string.Join(Environment.NewLine,
        [
            string.Join(",", CalendarCsvService.Headers),
            "通常,本文,場所,2026-05-16T09:00:00+09:00,2026-05-16T10:00:00+09:00,false,primary,,#work,,",
            "ToDo,詳細,,2026-05-17T00:00:00+09:00,2026-05-18T00:00:00+09:00,true,primary,,#private,A,56"
        ]), Encoding.UTF8);

        var result = await new CalendarCsvService().ImportAsync(csvPath);

        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Events.Count);
        Assert.Equal("通常", result.Events[0].Title);
        Assert.Contains("#work", result.Events[0].Description);
        Assert.True(result.Events[1].IsTodoLike);
        Assert.Contains("#todoA56%", result.Events[1].Description);
        Assert.Contains("#private", result.Events[1].Description);
    }

    [Fact]
    public async Task ImportAsync_ReturnsRowErrorsForInvalidRows()
    {
        using var directory = new TempDirectory();
        var csvPath = Path.Combine(directory.Path, "invalid.csv");
        await File.WriteAllTextAsync(csvPath, string.Join(Environment.NewLine,
        [
            string.Join(",", CalendarCsvService.Headers),
            ",本文,場所,2026-05-16T09:00:00+09:00,2026-05-16T10:00:00+09:00,false,primary,,,,",
            "日時エラー,本文,場所,invalid,2026-05-16T10:00:00+09:00,false,primary,,,,"
        ]), Encoding.UTF8);

        var result = await new CalendarCsvService().ImportAsync(csvPath);

        Assert.Empty(result.Events);
        Assert.Equal(2, result.Errors.Count);
        Assert.Equal(2, result.Errors[0].RowNumber);
        Assert.Equal(3, result.Errors[1].RowNumber);
    }

    [Fact]
    public async Task ImportAsync_ReturnsRowErrorForTodoProgressOutsideRange()
    {
        using var directory = new TempDirectory();
        var csvPath = Path.Combine(directory.Path, "invalid-progress.csv");
        await File.WriteAllTextAsync(csvPath, string.Join(Environment.NewLine,
        [
            string.Join(",", CalendarCsvService.Headers),
            "ToDo,隧ｳ邏ｰ,,2026-05-17T00:00:00+09:00,2026-05-18T00:00:00+09:00,true,primary,,#private,A,101"
        ]), Encoding.UTF8);

        var result = await new CalendarCsvService().ImportAsync(csvPath);

        Assert.Empty(result.Events);
        var error = Assert.Single(result.Errors);
        Assert.Equal(2, error.RowNumber);
        Assert.Contains("TodoProgress", error.Message);
    }

    [Fact]
    public async Task ImportCsvAsync_SavesImportedEventsAsDirty()
    {
        using var directory = new TempDirectory();
        var dbPath = Path.Combine(directory.Path, "calendar.db");
        var csvPath = Path.Combine(directory.Path, "events.csv");
        await File.WriteAllTextAsync(csvPath, string.Join(Environment.NewLine,
        [
            string.Join(",", CalendarCsvService.Headers),
            "取り込み,本文,,2026-05-16T09:00:00+09:00,2026-05-16T10:00:00+09:00,false,primary,,,,"
        ]), Encoding.UTF8);

        var repository = new CalendarRepository(dbPath);
        var viewModel = new MainViewModel(repository, new GoogleCalendarSyncService(repository));
        try
        {
            await viewModel.InitializeAsync();

            var result = await viewModel.ImportCsvAsync(csvPath);
            var events = await repository.LoadDirtyEventsAsync();

            Assert.Single(result.Events);
            Assert.Single(events);
            Assert.Equal("取り込み", events[0].Title);
            Assert.True(events[0].IsDirty);
            Assert.Null(events[0].GoogleEventId);
        }
        finally
        {
            await viewModel.StopAndDrainForShutdownAsync();
        }
    }

    [Fact]
    public async Task ImportCsvAsync_ExplicitNewGoogleChoiceSavesEventAndIntentAtomically()
    {
        using var directory = new TempDirectory();
        var dbPath = Path.Combine(directory.Path, "calendar.db");
        var csvPath = Path.Combine(directory.Path, "events.csv");
        await File.WriteAllTextAsync(csvPath, string.Join(Environment.NewLine,
        [
            string.Join(",", CalendarCsvService.Headers),
            "新規登録,本文,場所,2026-05-16T09:00:00+09:00,2026-05-16T10:00:00+09:00,false,primary,,#work,,"
        ]), Encoding.UTF8);

        var repository = new CalendarRepository(dbPath);
        var viewModel = new MainViewModel(repository, new GoogleCalendarSyncService(repository));
        await viewModel.InitializeAsync();
        var result = await viewModel.ImportCsvAsync(csvPath, markImportedDirty: true, createNewGoogleEvents: true);
        var imported = Assert.Single(result.Events);
        var operation = Assert.Single(await repository.LoadSyncCreateOperationsAsync(imported.Id));

        Assert.Equal(SyncCreateOperationState.PendingBinding, operation.State);
        Assert.Equal(imported.UpdatedAt.UtcTicks, operation.LocalRevisionUtcTicks);
        Assert.Equal(imported.CalendarId, operation.LocalCalendarId);
        Assert.True((await repository.FindEventByIdAsync(imported.Id))!.IsDirty);
        await viewModel.StopAndDrainForShutdownAsync();
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task ConfirmCsvImportAsync_ReportsRefreshFailureAfterCommitWithoutRetryingSave(
        bool createNewGoogleEvents,
        int expectedIntentCount)
    {
        using var directory = new TempDirectory();
        var dbPath = Path.Combine(directory.Path, "calendar.db");
        var csvPath = Path.Combine(directory.Path, "events.csv");
        await File.WriteAllTextAsync(csvPath, string.Join(Environment.NewLine,
        [
            string.Join(",", CalendarCsvService.Headers),
            "post-commit import,synthetic,,2026-05-16T09:00:00+09:00,2026-05-16T10:00:00+09:00,false,primary,,,,"
        ]), Encoding.UTF8);
        var repository = new CalendarRepository(dbPath);
        var viewModel = new MainViewModel(repository, new GoogleCalendarSyncService(repository));
        await viewModel.InitializeAsync();
        var preview = await viewModel.PreviewCsvImportAsync(csvPath);
        var refreshCalls = 0;
        viewModel.ImportRefreshActionForTest = () =>
        {
            refreshCalls++;
            return Task.FromException(new IOException("refresh failure sentinel"));
        };

        var result = await viewModel.ConfirmCsvImportAsync(
            preview, importValidRows: false, markImportedDirty: createNewGoogleEvents,
            createNewGoogleEvents: createNewGoogleEvents);

        Assert.Single(result.Events);
        Assert.Contains("保存済み", result.PostCommitWarning, StringComparison.Ordinal);
        Assert.DoesNotContain("refresh failure sentinel", result.PostCommitWarning, StringComparison.Ordinal);
        Assert.Contains("保存済み", viewModel.Status, StringComparison.Ordinal);
        Assert.Equal(1, refreshCalls);
        Assert.Single(await repository.LoadEventsAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue));
        Assert.Equal(expectedIntentCount,
            (await repository.LoadSyncCreateOperationsAsync()).Count);
        await viewModel.StopAndDrainForShutdownAsync();
    }

    [Fact]
    public async Task ExportCurrentYearCsvAsync_ExportsOnlyVisibleYear()
    {
        using var directory = new TempDirectory();
        var dbPath = Path.Combine(directory.Path, "calendar.db");
        var csvPath = Path.Combine(directory.Path, "events.csv");
        var repository = new CalendarRepository(dbPath);
        var viewModel = new MainViewModel(repository, new GoogleCalendarSyncService(repository));
        await viewModel.InitializeAsync();
        viewModel.CurrentMonth = new DateTime(2026, 5, 1);
        await repository.SaveEventAsync(EventOn(new DateTime(2026, 5, 16), "in-year"));
        await repository.SaveEventAsync(EventOn(new DateTime(2027, 1, 1), "out-year"));

        var result = await viewModel.ExportCurrentYearCsvAsync(csvPath);
        var text = await File.ReadAllTextAsync(csvPath, Encoding.UTF8);

        Assert.Equal(1, result.ExportedCount);
        Assert.Contains("in-year", text);
        Assert.DoesNotContain("out-year", text);
    }

    private static CalendarEvent EventOn(DateTime date, string title)
    {
        return new CalendarEvent
        {
            Title = title,
            CalendarId = "primary",
            Start = new DateTimeOffset(date),
            End = new DateTimeOffset(date.AddDays(1)),
            IsAllDay = true
        };
    }

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        public TempDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }
}
