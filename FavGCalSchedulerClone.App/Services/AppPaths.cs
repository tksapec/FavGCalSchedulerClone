namespace FavGCalSchedulerClone.App.Services;

public static class AppPaths
{
    private static string? _acceptanceRoot;
    private static Guid? _acceptanceInstanceId;

    public static bool IsAcceptanceMode => _acceptanceRoot is not null;
    public static Guid? AcceptanceInstanceId => _acceptanceInstanceId;

    public static string AppDataDirectory => _acceptanceRoot is { } root
        ? Path.Combine(root, "appdata")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FavGCalSchedulerClone");

    public static string LocalAppDataDirectory => _acceptanceRoot is { } root
        ? Path.Combine(root, "localappdata")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FavGCalSchedulerClone");

    public static string DatabasePath => Path.Combine(AppDataDirectory, "calendar.db");
    public static string TokenDirectory => Path.Combine(AppDataDirectory, "tokens");
    public static string JapaneseHolidayDataPath => Path.Combine(LocalAppDataDirectory, "JapaneseHolidays.csv");
    public static string WindowPlacementPath => Path.Combine(LocalAppDataDirectory, "window-placement.json");
    public static string TemporaryDirectory => _acceptanceRoot is { } root
        ? Path.Combine(root, "temp")
        : Path.GetTempPath();

    public static string GetTemporaryFilePath(string fileName) => Path.Combine(TemporaryDirectory, fileName);

    public static void Ensure()
    {
        Directory.CreateDirectory(AppDataDirectory);
        Directory.CreateDirectory(TokenDirectory);
    }

    internal static void ConfigureAcceptanceMode(AcceptanceTestLaunchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (_acceptanceRoot is not null)
        {
            throw new InvalidOperationException("Acceptance mode has already been configured for this process.");
        }

        if (Directory.Exists(options.RootPath) || File.Exists(options.RootPath))
        {
            throw new IOException("The acceptance data root must not already exist.");
        }

        Directory.CreateDirectory(options.RootPath);
        EnsureNotReparsePoint(options.RootPath);
        foreach (var child in new[] { "appdata", "localappdata", "temp" })
        {
            EnsureNotReparsePoint(options.RootPath);
            var childPath = Path.Combine(options.RootPath, child);
            Directory.CreateDirectory(childPath);
            EnsureNotReparsePoint(options.RootPath);
            EnsureNotReparsePoint(childPath);
        }
        EnsureNotReparsePoint(options.RootPath);
        _acceptanceInstanceId = options.InstanceId;
        _acceptanceRoot = options.RootPath;
    }

    private static void EnsureNotReparsePoint(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("Acceptance data directories cannot be reparse points.");
        }
    }


    internal static void ResetAcceptanceModeForTests()
    {
        _acceptanceRoot = null;
        _acceptanceInstanceId = null;
    }
}

internal sealed record AcceptanceTestLaunchOptions(string RootPath, Guid InstanceId)
{
    public static bool TryParse(
        IReadOnlyList<string> arguments,
        out AcceptanceTestLaunchOptions? options,
        out string error)
    {
        options = null;
        error = string.Empty;
        string? rootArgument = null;
        string? idArgument = null;
        var hasAcceptanceArgument = false;

        foreach (var argument in arguments)
        {
            if (argument.StartsWith("--acceptance-", StringComparison.OrdinalIgnoreCase))
            {
                hasAcceptanceArgument = true;
            }

            if (argument.StartsWith("--acceptance-root=", StringComparison.OrdinalIgnoreCase))
            {
                if (rootArgument is not null)
                {
                    error = "Acceptance root was specified more than once.";
                    return false;
                }
                rootArgument = argument["--acceptance-root=".Length..];
                continue;
            }

            if (argument.StartsWith("--acceptance-id=", StringComparison.OrdinalIgnoreCase))
            {
                if (idArgument is not null)
                {
                    error = "Acceptance instance ID was specified more than once.";
                    return false;
                }
                idArgument = argument["--acceptance-id=".Length..];
                continue;
            }

            if (argument.StartsWith("--acceptance-", StringComparison.OrdinalIgnoreCase))
            {
                error = "Unknown acceptance option.";
                return false;
            }
        }

        if (!hasAcceptanceArgument)
        {
            return true;
        }

        if (arguments.Count != 2)
        {
            error = "Acceptance mode accepts only its root and instance ID options.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(rootArgument)
            || !Guid.TryParse(idArgument, out var instanceId)
            || instanceId == Guid.Empty)
        {
            error = "Acceptance mode requires a non-empty root and a valid instance ID.";
            return false;
        }

        string rootPath;
        string tempPath;
        try
        {
            rootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootArgument));
            tempPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException or PathTooLongException)
        {
            error = "Acceptance root is not a valid path.";
            return false;
        }

        var parentPath = Path.GetDirectoryName(rootPath);
        if (parentPath is null || !string.Equals(parentPath, tempPath, StringComparison.OrdinalIgnoreCase))
        {
            error = "Acceptance root must be a direct child of the current user's temporary directory.";
            return false;
        }

        var expectedLeaf = $"FavGCalSchedulerClone-acceptance-{instanceId:N}";
        if (!string.Equals(Path.GetFileName(rootPath), expectedLeaf, StringComparison.OrdinalIgnoreCase))
        {
            error = "Acceptance root name must be bound to its instance ID.";
            return false;
        }

        try
        {
            if ((File.GetAttributes(tempPath) & FileAttributes.ReparsePoint) != 0)
            {
                error = "Acceptance mode is not allowed when the temporary directory is a reparse point.";
                return false;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            error = "Acceptance temporary directory could not be verified.";
            return false;
        }

        var applicationDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FavGCalSchedulerClone");
        var localApplicationDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FavGCalSchedulerClone");
        if (IsSameOrNested(rootPath, applicationDataRoot) || IsSameOrNested(rootPath, localApplicationDataRoot))
        {
            error = "Acceptance root must be separate from the application's normal data directories.";
            return false;
        }

        if (Directory.Exists(rootPath) || File.Exists(rootPath))
        {
            error = "Acceptance root already exists.";
            return false;
        }

        options = new AcceptanceTestLaunchOptions(rootPath, instanceId);
        return true;
    }

    private static bool IsSameOrNested(string candidate, string dataRoot)
    {
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot));
        return string.Equals(candidate, normalizedRoot, StringComparison.OrdinalIgnoreCase)
            || candidate.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
