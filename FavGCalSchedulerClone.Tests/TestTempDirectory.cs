using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Tests;

internal sealed class TestTempDirectory : IDisposable
{
    public TestTempDirectory(string prefix)
    {
        RootPath = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(RootPath);
    }

    public string RootPath { get; }

    public void Dispose()
    {
        if (!Directory.Exists(RootPath)) return;
        foreach (var databasePath in Directory.EnumerateFiles(RootPath, "*.db", SearchOption.AllDirectories))
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString());
            SqliteConnection.ClearPool(connection);
        }
        Directory.Delete(RootPath, recursive: true);
    }
}
