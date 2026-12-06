using FavGCalSchedulerClone.App.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class AcceptanceTestLaunchOptionsTests
{
    [Fact]
    public void TryParse_AcceptsOnlyNewGuidRootDirectlyUnderTemp()
    {
        var id = Guid.NewGuid();
        var root = Path.Combine(Path.GetTempPath(), $"FavGCalSchedulerClone-acceptance-{id:N}");

        var accepted = AcceptanceTestLaunchOptions.TryParse(
            [$"--acceptance-root={root}", $"--acceptance-id={id:D}"], out var options, out var error);

        Assert.True(accepted, error);
        Assert.NotNull(options);
        Assert.Equal(id, options.InstanceId);
        Assert.Equal(Path.GetFullPath(root), options.RootPath);
    }

    [Fact]
    public void TryParse_LeavesOrdinaryLaunchArgumentsInNormalMode()
    {
        var accepted = AcceptanceTestLaunchOptions.TryParse([], out var options, out var error);

        Assert.True(accepted, error);
        Assert.Null(options);
    }

    [Fact]
    public void TryParse_RecognizesAcceptanceOptionsWithoutCaseSensitivity()
    {
        var id = Guid.NewGuid();
        var root = Path.Combine(Path.GetTempPath(), $"FavGCalSchedulerClone-acceptance-{id:N}");

        var accepted = AcceptanceTestLaunchOptions.TryParse(
            [$"--Acceptance-Root={root}", $"--ACCEPTANCE-ID={id:D}"], out var options, out var error);

        Assert.True(accepted, error);
        Assert.Equal(id, options?.InstanceId);
    }

    [Fact]
    public void ConfigureAcceptanceMode_UsesOnlyTheNewSyntheticDirectoriesAndInstanceIdentity()
    {
        var id = Guid.NewGuid();
        var root = Path.Combine(Path.GetTempPath(), $"FavGCalSchedulerClone-acceptance-{id:N}");
        var accepted = AcceptanceTestLaunchOptions.TryParse(
            [$"--acceptance-root={root}", $"--acceptance-id={id:D}"], out var options, out var error);
        Assert.True(accepted, error);
        Assert.NotNull(options);

        try
        {
            AppPaths.ConfigureAcceptanceMode(options);

            Assert.True(AppPaths.IsAcceptanceMode);
            Assert.Equal(id, AppPaths.AcceptanceInstanceId);
            Assert.Equal(Path.Combine(root, "appdata"), AppPaths.AppDataDirectory);
            Assert.Equal(Path.Combine(root, "localappdata"), AppPaths.LocalAppDataDirectory);
            Assert.Equal(Path.Combine(root, "temp"), AppPaths.TemporaryDirectory);
            Assert.Equal(Path.Combine(root, "temp", "probe.tmp"), AppPaths.GetTemporaryFilePath("probe.tmp"));
            Assert.StartsWith(root + Path.DirectorySeparatorChar, AppPaths.DatabasePath, StringComparison.OrdinalIgnoreCase);
            Assert.True(Directory.Exists(AppPaths.AppDataDirectory));
            Assert.True(Directory.Exists(AppPaths.LocalAppDataDirectory));
        }
        finally
        {
            AppPaths.ResetAcceptanceModeForTests();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("missing-id")]
    [InlineData("invalid-id")]
    [InlineData("outside-temp")]
    [InlineData("nested-root")]
    [InlineData("existing-root")]
    [InlineData("duplicate-option")]
    [InlineData("unknown-option")]
    public void TryParse_RejectsUnsafeOrIncompleteAcceptanceArguments(string scenario)
    {
        var id = Guid.NewGuid();
        var root = Path.Combine(Path.GetTempPath(), $"FavGCalSchedulerClone-acceptance-{id:N}");
        string[] arguments = scenario switch
        {
            "missing-id" => [$"--acceptance-root={root}"],
            "invalid-id" => [$"--acceptance-root={root}", "--acceptance-id=not-a-guid"],
            "outside-temp" => [$"--acceptance-root={Path.GetFullPath(Path.Combine(Path.GetTempPath(), "..", "outside"))}", $"--acceptance-id={id:D}"],
            "nested-root" => [$"--acceptance-root={Path.Combine(Path.GetTempPath(), "nested", $"FavGCalSchedulerClone-acceptance-{id:N}")}", $"--acceptance-id={id:D}"],
            "existing-root" => ExistingRootArguments(root, id),
            "duplicate-option" => [$"--acceptance-root={root}", $"--acceptance-id={id:D}", $"--acceptance-id={Guid.NewGuid():D}"],
            "unknown-option" => [$"--acceptance-root={root}", $"--acceptance-id={id:D}", "--unexpected=value"],
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };

        try
        {
            var accepted = AcceptanceTestLaunchOptions.TryParse(arguments, out var options, out var error);

            Assert.False(accepted, scenario + ": " + error);
            Assert.Null(options);
        }
        finally
        {
            if (scenario == "existing-root" && Directory.Exists(root)) Directory.Delete(root);
        }
    }

    private static string[] ExistingRootArguments(string root, Guid id)
    {
        Directory.CreateDirectory(root);
        return [$"--acceptance-root={root}", $"--acceptance-id={id:D}"];
    }
}
