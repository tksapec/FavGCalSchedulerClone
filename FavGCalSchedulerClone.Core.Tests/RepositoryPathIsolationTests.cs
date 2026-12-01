using FavGCalSchedulerClone.App.Services;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class RepositoryPathIsolationTests
{
    [Fact]
    public async Task ExplicitDatabasePath_DoesNotCreateDefaultApplicationDirectories()
    {
        var appDataExisted = Directory.Exists(AppPaths.AppDataDirectory);
        var tokenDirectoryExisted = Directory.Exists(AppPaths.TokenDirectory);
        var directory = Path.Combine(Path.GetTempPath(), $"repository-path-{Guid.NewGuid():N}");
        var databasePath = Path.Combine(directory, "calendar.db");

        try
        {
            await new CalendarRepository(databasePath).InitializeAsync();

            Assert.True(File.Exists(databasePath));
            Assert.True(Directory.Exists(directory));
            if (!appDataExisted)
            {
                Assert.False(Directory.Exists(AppPaths.AppDataDirectory));
            }

            if (!tokenDirectoryExisted)
            {
                Assert.False(Directory.Exists(AppPaths.TokenDirectory));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
