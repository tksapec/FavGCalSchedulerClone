using System.Text;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.Core.Services;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class CalendarCsvImportSafetyTests
{
    [Fact]
    public async Task PreviewImportAsync_ParsesQuotedNewlinesAndReturnsSafeRowErrors()
    {
        await using var fixture = new CsvFixture();
        await File.WriteAllTextAsync(fixture.CsvPath, string.Join("\r\n",
        [
            string.Join(",", CalendarCsvService.Headers),
            "\"normal, title\",\"line one\r\nline two\",Tokyo,2026-05-16T09:00:00+09:00,2026-05-16T10:00:00+09:00,false,primary,,#work,,",
            "bad title,description,,not-a-date,2026-05-16T10:00:00+09:00,false,primary,,,,"
        ]), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var preview = await new CalendarCsvService().PreviewImportAsync(fixture.CsvPath);

        Assert.Equal(1, preview.ValidEventCount);
        Assert.Equal("normal, title", Assert.Single(preview.CopyEvents()).Title);
        Assert.Equal("#work" + Environment.NewLine + "line one\r\nline two", preview.CopyEvents()[0].Description);
        var error = Assert.Single(preview.Errors);
        Assert.Equal(3, error.RowNumber);
        Assert.Contains("ISO 8601", error.Message);
        Assert.DoesNotContain("not-a-date", error.Message);
    }

    [Fact]
    public async Task PreviewImportAsync_UsesExactBoundedReadSnapshotAndCanOnlyBeConsumedOnce()
    {
        await using var fixture = new CsvFixture();
        await fixture.WriteRowsAsync("first snapshot");
        var preview = await new CalendarCsvService().PreviewImportAsync(fixture.CsvPath);
        await fixture.WriteRowsAsync("changed after preview");

        var eventSnapshot = Assert.Single(preview.ConsumeEvents());

        Assert.Equal("first snapshot", eventSnapshot.Title);
        Assert.Equal(1, preview.ValidEventCount);
        Assert.Equal(1, preview.TargetCalendarCount);
        Assert.Equal("primary", Assert.Single(preview.TargetCalendarIds));
        Assert.Throws<NotSupportedException>(() => ((IList<string>)preview.TargetCalendarIds).Add("spoofed"));
        Assert.Throws<InvalidOperationException>(() => preview.ConsumeEvents());
    }

    [Theory]
    [InlineData("utf8-bom")]
    [InlineData("utf8")]
    [InlineData("utf16-le")]
    [InlineData("utf16-be")]
    [InlineData("utf32-le")]
    [InlineData("utf32-be")]
    public async Task PreviewImportAsync_PreservesLegacyBomEncodingCompatibility(string encodingName)
    {
        await using var fixture = new CsvFixture();
        var csv = string.Join("\r\n", string.Join(",", CalendarCsvService.Headers),
            "日本語,説明,,2026-05-16T09:00:00+00:00,2026-05-16T10:00:00+00:00,false,primary,,,,");
        Encoding encoding = encodingName switch
        {
            "utf8-bom" => new UTF8Encoding(true),
            "utf8" => new UTF8Encoding(false),
            "utf16-le" => new UnicodeEncoding(false, true),
            "utf16-be" => new UnicodeEncoding(true, true),
            "utf32-le" => new UTF32Encoding(false, true),
            "utf32-be" => new UTF32Encoding(true, true),
            _ => throw new ArgumentOutOfRangeException(nameof(encodingName))
        };
        await File.WriteAllBytesAsync(fixture.CsvPath, encoding.GetPreamble().Concat(encoding.GetBytes(csv)).ToArray());

        var preview = await new CalendarCsvService().PreviewImportAsync(fixture.CsvPath);

        Assert.Empty(preview.Errors);
        var imported = Assert.Single(preview.CopyEvents());
        Assert.Equal("日本語", imported.Title);
        Assert.Equal("説明", imported.Description);
    }

    [Fact]
    public async Task PreviewImportAsync_RejectsInvalidEncodingAndEscapedQuoteFieldOverflow()
    {
        await using var fixture = new CsvFixture();
        await File.WriteAllBytesAsync(fixture.CsvPath, [0xEF, 0xBB, 0xBF, 0xFF]);
        await Assert.ThrowsAsync<InvalidDataException>(() => new CalendarCsvService().PreviewImportAsync(fixture.CsvPath));

        var overlongQuotedField = "\"" + new string('x', CalendarCsvService.MaximumFieldCharacters) + "\"\"\"";
        await File.WriteAllTextAsync(fixture.CsvPath,
            string.Join(",", CalendarCsvService.Headers) + Environment.NewLine
            + overlongQuotedField + "," + new string(',', CalendarCsvService.Headers.Length - 1));
        await Assert.ThrowsAsync<InvalidDataException>(() => new CalendarCsvService().PreviewImportAsync(fixture.CsvPath));
    }

    [Fact]
    public async Task PreviewImportAsync_HonorsCancellationBeforeReading()
    {
        await using var fixture = new CsvFixture();
        await fixture.WriteRowsAsync("cancelled");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new CalendarCsvService().PreviewImportAsync(fixture.CsvPath, cancellation.Token));
    }

    [Fact]
    public async Task ExportThenImport_PreservesSpreadsheetFormulaPrefixedTextAndQuotedFields()
    {
        await using var fixture = new CsvFixture();
        var source = new CalendarEvent
        {
            Title = "=HYPERLINK(\"https://example.invalid\")",
            Description = "+1\n@work",
            Location = "東京, 会議室",
            CalendarId = "primary",
            Start = new DateTimeOffset(2026, 5, 16, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 5, 16, 10, 0, 0, TimeSpan.Zero)
        };

        await new CalendarCsvService().ExportAsync([source], fixture.CsvPath);
        var exported = await File.ReadAllTextAsync(fixture.CsvPath);
        var preview = await new CalendarCsvService().PreviewImportAsync(fixture.CsvPath);
        var imported = Assert.Single(preview.ConsumeEvents());

        Assert.Contains("'=HYPERLINK", exported);
        Assert.Equal(source.Title, imported.Title);
        Assert.Equal(source.Description, imported.Description);
        Assert.Equal(source.Location, imported.Location);
    }

    [Fact]
    public async Task PreviewImportAsync_RejectsByteFieldAndRecordLimitsBeforeReturningCandidates()
    {
        await using var fixture = new CsvFixture();
        await File.WriteAllBytesAsync(fixture.CsvPath, new byte[CalendarCsvService.MaximumImportBytes + 1]);
        await Assert.ThrowsAsync<InvalidDataException>(() => new CalendarCsvService().PreviewImportAsync(fixture.CsvPath));

        await File.WriteAllTextAsync(fixture.CsvPath,
            string.Join(",", CalendarCsvService.Headers) + Environment.NewLine
            + new string('x', CalendarCsvService.MaximumFieldCharacters + 1) + "," + new string(',', CalendarCsvService.Headers.Length - 1));
        await Assert.ThrowsAsync<InvalidDataException>(() => new CalendarCsvService().PreviewImportAsync(fixture.CsvPath));

        await File.WriteAllTextAsync(fixture.CsvPath,
            string.Join(",", CalendarCsvService.Headers) + Environment.NewLine
            + string.Join(Environment.NewLine, Enumerable.Repeat(",,,,,,,,,,,", CalendarCsvService.MaximumImportRecords)));
        await Assert.ThrowsAsync<InvalidDataException>(() => new CalendarCsvService().PreviewImportAsync(fixture.CsvPath));
    }

    [Fact]
    public async Task AtomicCsvImport_WhenPlannedIdAlreadyExistsDoesNotOverwriteEventOrIntent()
    {
        await using var fixture = await RepositoryFixture.CreateAsync();
        const string eventId = "csv-planned-id";
        await fixture.Repository.SaveEventAsync(Event(eventId, "existing"));
        var imported = Event(eventId, "replacement");
        var intent = SyncCreateOperation.CreatePending(imported, "{}");

        await Assert.ThrowsAsync<InvalidOperationException>(() => CalendarRepositoryAtomicWriter.SaveEventsAsync(
            fixture.Repository,
            [imported],
            createOperations: [intent],
            expectedNewIds: [eventId]));

        Assert.Equal("existing", (await fixture.Repository.FindEventByIdAsync(eventId))!.Title);
        Assert.Empty(await fixture.Repository.LoadSyncCreateOperationsAsync(eventId));
    }

    [Fact]
    public async Task AtomicCsvImport_RejectsDuplicatePlannedIdsBeforeWritingRows()
    {
        await using var fixture = await RepositoryFixture.CreateAsync();
        const string eventId = "duplicate-csv-planned-id";
        var first = Event(eventId, "first");
        var second = Event(eventId, "second");

        await Assert.ThrowsAsync<ArgumentException>(() => CalendarRepositoryAtomicWriter.SaveEventsAsync(
            fixture.Repository,
            [first, second],
            expectedNewIds: [eventId, eventId]));

        Assert.Null(await fixture.Repository.FindEventByIdAsync(eventId));
    }

    [Fact]
    public async Task AtomicCsvImport_RejectsMissingExtraCaseMismatchedAndUnmatchedIntentIds()
    {
        await using var fixture = await RepositoryFixture.CreateAsync();
        var first = Event("planned-A", "first");
        var second = Event("planned-B", "second");
        await Assert.ThrowsAsync<ArgumentException>(() => CalendarRepositoryAtomicWriter.SaveEventsAsync(
            fixture.Repository, [first, second], expectedNewIds: [first.Id]));
        await Assert.ThrowsAsync<ArgumentException>(() => CalendarRepositoryAtomicWriter.SaveEventsAsync(
            fixture.Repository, [first], expectedNewIds: [first.Id, second.Id]));
        await Assert.ThrowsAsync<ArgumentException>(() => CalendarRepositoryAtomicWriter.SaveEventsAsync(
            fixture.Repository, [first], expectedNewIds: ["planned-a"]));
        await Assert.ThrowsAsync<ArgumentException>(() => CalendarRepositoryAtomicWriter.SaveEventsAsync(
            fixture.Repository, [first, first], expectedNewIds: [first.Id]));
        await Assert.ThrowsAsync<ArgumentException>(() => CalendarRepositoryAtomicWriter.SaveEventsAsync(
            fixture.Repository, [first], createOperations: [SyncCreateOperation.CreatePending(second, "{}")]));
        Assert.Null(await fixture.Repository.FindEventByIdAsync(first.Id));
        Assert.Null(await fixture.Repository.FindEventByIdAsync(second.Id));
        Assert.Empty(await fixture.Repository.LoadSyncCreateOperationsAsync(second.Id));
    }

    [Fact]
    public async Task AtomicCsvImport_WhenCreateIntentWriteFailsRollsBackImportedEvent()
    {
        await using var fixture = await RepositoryFixture.CreateAsync();
        await using (var connection = new SqliteConnection($"Data Source={fixture.DatabasePath}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "CREATE TRIGGER reject_csv_intent BEFORE INSERT ON sync_create_operations BEGIN SELECT RAISE(ABORT, 'synthetic intent write fault'); END;";
            await command.ExecuteNonQueryAsync();
        }
        var imported = Event("csv-intent-rollback", "rollback");

        await Assert.ThrowsAsync<SqliteException>(() => CalendarRepositoryAtomicWriter.SaveEventsAsync(
            fixture.Repository,
            [imported],
            createOperations: [SyncCreateOperation.CreatePending(imported, "{}")],
            expectedNewIds: [imported.Id]));

        Assert.Null(await fixture.Repository.FindEventByIdAsync(imported.Id));
        Assert.Empty(await fixture.Repository.LoadSyncCreateOperationsAsync(imported.Id));
    }

    private static CalendarEvent Event(string id, string title) => new()
    {
        Id = id,
        CalendarId = "primary",
        Title = title,
        Start = new DateTimeOffset(2026, 5, 16, 9, 0, 0, TimeSpan.Zero),
        End = new DateTimeOffset(2026, 5, 16, 10, 0, 0, TimeSpan.Zero),
        IsDirty = true
    };

    private sealed class CsvFixture : IAsyncDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), $"csv-import-{Guid.NewGuid():N}");
        public string CsvPath => Path.Combine(_directory, "events.csv");

        public CsvFixture() => Directory.CreateDirectory(_directory);

        public Task WriteRowsAsync(string title) => File.WriteAllTextAsync(CsvPath, string.Join(Environment.NewLine,
        [
            string.Join(",", CalendarCsvService.Headers),
            $"{title},description,,2026-05-16T09:00:00+00:00,2026-05-16T10:00:00+00:00,false,primary,,,,"
        ]));

        public ValueTask DisposeAsync()
        {
            if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RepositoryFixture : IAsyncDisposable
    {
        private RepositoryFixture(string databasePath, CalendarRepository repository)
        {
            DatabasePath = databasePath;
            Repository = repository;
        }

        public string DatabasePath { get; }
        public CalendarRepository Repository { get; }

        public static async Task<RepositoryFixture> CreateAsync()
        {
            var databasePath = Path.Combine(Path.GetTempPath(), $"csv-import-{Guid.NewGuid():N}.db");
            var repository = new CalendarRepository(databasePath);
            await repository.InitializeAsync();
            return new RepositoryFixture(databasePath, repository);
        }

        public ValueTask DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            foreach (var path in new[] { DatabasePath, $"{DatabasePath}-shm", $"{DatabasePath}-wal" })
                if (File.Exists(path)) File.Delete(path);
            return ValueTask.CompletedTask;
        }
    }
}
