using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using Google.Apis.Calendar.v3.Data;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class SyncOperationDiagnosticsTests
{
    [Fact]
    public async Task LoadDiagnosticsAsync_ListsOrphanMultipleAndDuplicateMappingsWithoutGoogleOrWrites()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"sync-operation-diagnostics-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var databasePath = Path.Combine(directory, "calendar.db");
        var repository = new CalendarRepository(databasePath);
        try
        {
            await repository.InitializeAsync();
            var multiple = CreateEvent("multiple", "work", "Multiple intents");
            await repository.SaveNewEventWithCreateOperationAsync(multiple, SyncCreateOperation.CreatePending(multiple, "{\"summary\":\"synthetic\"}"));
            await InsertOperationAsync(databasePath, "multiple", "second-multiple-operation", "second-multiple-marker", "Held", "synthetic multiple reason");

            var clean = CreateEvent("clean", "work", "Clean intent");
            await repository.SaveNewEventWithCreateOperationAsync(clean, SyncCreateOperation.CreatePending(clean, "{\"summary\":\"synthetic\"}"));
            await ExecuteSqlAsync(databasePath, "UPDATE events SET is_dirty=0, dirty_fields=NULL WHERE id='clean'");

            var orphan = CreateEvent("orphan", "work", "Orphaned intent");
            await repository.SaveNewEventWithCreateOperationAsync(orphan, SyncCreateOperation.CreatePending(orphan, "{\"summary\":\"synthetic\"}"));
            await ExecuteSqlAsync(databasePath, "DELETE FROM events WHERE id='orphan'");

            var firstDuplicate = CreateEvent("duplicate-a", "work", "A", googleEventId: "same-google-id");
            var secondDuplicate = CreateEvent("duplicate-b", "work", "B", googleEventId: "same-google-id");
            await repository.SaveEventAsync(firstDuplicate);
            await repository.SaveEventAsync(secondDuplicate);
            var before = await ReadDatabaseSnapshotAsync(databasePath);

            var api = new UnexpectedGoogleCalendarApi();
            var diagnostics = await new GoogleCalendarSyncEngine(repository, api).LoadDiagnosticsAsync(new AppSettings
            {
                ActiveCalendarId = "work",
                VisibleCalendarIds = ["work"]
            });

            Assert.Equal(0, api.Calls);
            var orphanDiagnostic = Assert.Single(diagnostics.CreateOperations, item => item.LocalEventId == "orphan");
            Assert.False(orphanDiagnostic.LocalEventExists);
            Assert.Contains("ローカル予定が見つかりません", orphanDiagnostic.ResolutionBlockReason);

            var multipleDiagnostics = diagnostics.CreateOperations.Where(item => item.LocalEventId == "multiple").ToArray();
            Assert.Equal(2, multipleDiagnostics.Length);
            Assert.All(multipleDiagnostics, item => Assert.Equal(2, item.OperationCountForLocal));
            Assert.All(multipleDiagnostics, item => Assert.False(item.CanPreviewReconciliation));

            var cleanDiagnostic = Assert.Single(diagnostics.CreateOperations, item => item.LocalEventId == "clean");
            Assert.True(cleanDiagnostic.LocalEventExists);
            Assert.False(cleanDiagnostic.LocalIsDirty);

            var duplicate = Assert.Single(diagnostics.DuplicateMappings);
            Assert.Equal("same-google-id", duplicate.RemoteEventId);
            Assert.Equal(new[] { "duplicate-a", "duplicate-b" }, duplicate.LocalEventIds.OrderBy(id => id, StringComparer.Ordinal));
            Assert.True(duplicate.IsEventMappingDuplicate);
            Assert.Equal(before, await ReadDatabaseSnapshotAsync(databasePath));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    private static CalendarEvent CreateEvent(string id, string calendarId, string title, string? googleEventId = null)
    {
        var now = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
        return new CalendarEvent
        {
            Id = id, CalendarId = calendarId, GoogleEventId = googleEventId, Title = title,
            Start = now, End = now.AddHours(1), UpdatedAt = now, IsDirty = googleEventId is null,
            DirtyFields = googleEventId is null ? "Title" : null
        };
    }

    private static async Task InsertOperationAsync(string path, string localId, string operationId, string marker, string state, string diagnostic)
    {
        await using var connection = new SqliteConnection($"Data Source={path}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO sync_create_operations(
                operation_id, marker, account_binding_id, calendar_id, local_calendar_id, local_event_id,
                local_revision_utc_ticks, remote_event_id, operation_type, state, reason_code, payload_json,
                diagnostic, created_at_utc_ticks, updated_at_utc_ticks)
            VALUES($operation_id, $marker, NULL, NULL, 'work', $local_id, 0, NULL, 'Create', $state,
                'SyntheticMultiple', '{}', $diagnostic, 1, 2)
            """;
        command.Parameters.AddWithValue("$operation_id", operationId);
        command.Parameters.AddWithValue("$marker", marker);
        command.Parameters.AddWithValue("$local_id", localId);
        command.Parameters.AddWithValue("$state", state);
        command.Parameters.AddWithValue("$diagnostic", diagnostic);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task ExecuteSqlAsync(string path, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={path}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> ReadDatabaseSnapshotAsync(string path)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly");
        await connection.OpenAsync();
        var tables = new List<string>();
        var rows = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT type, name, sql FROM sqlite_master WHERE name NOT LIKE 'sqlite_%' ORDER BY type, name";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var type = reader.GetString(0);
                var name = reader.GetString(1);
                var definition = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
                rows.Add($"SCHEMA|{type}|{name}|{definition}");
                if (type == "table")
                    tables.Add(name);
            }
        }

        foreach (var table in tables)
        {
            var quotedTable = $"\"{table.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
            var columns = new List<string>();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = $"PRAGMA table_info({quotedTable})";
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    columns.Add(reader.GetString(1));
            }

            if (columns.Count == 0)
                continue;

            rows.Add($"TABLE|{table}|{string.Join("|", columns)}");
            var quotedColumns = columns.Select(column => $"\"{column.Replace("\"", "\"\"", StringComparison.Ordinal)}\"");
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = $"SELECT {string.Join(", ", quotedColumns.Select(column => $"quote({column})"))} FROM {quotedTable}";
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var values = Enumerable.Range(0, reader.FieldCount).Select(reader.GetString);
                    rows.Add($"{table}|{string.Join("|", values)}");
                }
            }
        }

        rows.Sort(StringComparer.Ordinal);
        return string.Join("\n", rows);
    }

    private sealed class UnexpectedGoogleCalendarApi : IGoogleCalendarApi
    {
        public int Calls { get; private set; }
        public Task<IGoogleCalendarClient> CreateClientAsync(string clientJsonPath, CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new InvalidOperationException("Local diagnostics must not contact Google.");
        }
        public Task<IReadOnlyDictionary<string, EventDisplayColors>> LoadEventColorPaletteAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new InvalidOperationException("Local diagnostics must not contact Google.");
        }
        public Task ClearTokensAsync()
        {
            Calls++;
            throw new InvalidOperationException("Local diagnostics must not contact Google.");
        }
    }
}
