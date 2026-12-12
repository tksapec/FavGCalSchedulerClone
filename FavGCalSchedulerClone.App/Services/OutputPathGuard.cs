namespace FavGCalSchedulerClone.App.Services;

internal static class OutputPathGuard
{
    public static void EnsureSafe(string outputPath, string databasePath, string? oauthClientPath = null)
    {
        var destination = Canonicalize(outputPath);
        var protectedPaths = new[]
        {
            databasePath, databasePath + "-wal", databasePath + "-shm", databasePath + "-journal",
            AppPaths.WindowPlacementPath, AppPaths.JapaneseHolidayDataPath
        };
        var tokens = Canonicalize(AppPaths.TokenDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if ((!string.IsNullOrWhiteSpace(oauthClientPath) && string.Equals(destination, Canonicalize(oauthClientPath), StringComparison.OrdinalIgnoreCase))
            || destination.StartsWith(tokens, StringComparison.OrdinalIgnoreCase)
            || protectedPaths.Any(path => string.Equals(destination, Canonicalize(path), StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("アプリのデータファイルには出力できません。別の保存先を選択してください。");
        }
        RejectReparsePoints(destination);
        foreach (var protectedPath in protectedPaths.Append(AppPaths.TokenDirectory))
            RejectReparsePoints(Canonicalize(protectedPath));
        if (!string.IsNullOrWhiteSpace(oauthClientPath))
            RejectReparsePoints(Canonicalize(oauthClientPath));
    }

    private static void RejectReparsePoints(string fullPath)
    {
        for (var path = fullPath; path is not null; path = Path.GetDirectoryName(path))
        {
            if ((File.Exists(path) || Directory.Exists(path))
                && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("リンクを含む保存先には出力できません。別の保存先を選択してください。");
        }
    }

    private static string Canonicalize(string path)
    {
        if (OperatingSystem.IsWindows() && path.StartsWith(@"\??\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("この形式の保存先は使用できません。別の保存先を選択してください。");
        var fullPath = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows())
        {
            if (fullPath.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                fullPath = @"\\" + fullPath[8..];
            else if (fullPath.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase))
            {
                if (fullPath.Length < 7 || !char.IsAsciiLetter(fullPath[4]) || fullPath[5] != ':' || fullPath[6] != '\\')
                    throw new InvalidOperationException("この形式の保存先は使用できません。別の保存先を選択してください。");
                fullPath = fullPath[4..];
            }
            else if (fullPath.StartsWith(@"\\.\", StringComparison.OrdinalIgnoreCase)
                || fullPath.StartsWith(@"\??\", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("この形式の保存先は使用できません。別の保存先を選択してください。");
        }
        return Path.GetFullPath(fullPath);
    }
}
