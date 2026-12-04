namespace FavGCalSchedulerClone.Tests;

public sealed class PublishReleaseScriptTests
{
    private static readonly string ScriptPath = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory,
        "..", "..", "..", "..",
        "scripts", "publish-release.ps1"));

    [Fact]
    public async Task PublishScript_StagesOutputAndRollsBackFailedDirectorySwap()
    {
        var script = await File.ReadAllTextAsync(ScriptPath);

        Assert.Contains("$stagingPublishDirectory", script);
        Assert.Contains("$stagingPublishDirectory = Join-Path $repositoryRoot", script);
        Assert.Contains("-o $stagingPublishDirectory", script);
        Assert.DoesNotContain("-o $publishDirectory", script);
        Assert.Contains("[System.IO.Directory]::Move($stagingPublishDirectory, $publishDirectory)", script);
        Assert.Contains("[System.IO.Directory]::Move($publishDirectory, $previousPublishDirectory)", script);
        Assert.Contains("[System.IO.Directory]::Move($previousPublishDirectory, $publishDirectory)", script);
        Assert.Contains("--artifacts-path $intermediateDirectory", script);
        Assert.Contains("[System.Threading.Mutex]::new", script);

        var publishExitCheck = script.IndexOf("Publish failed with exit code", StringComparison.Ordinal);
        var movePrevious = script.IndexOf("[System.IO.Directory]::Move($publishDirectory, $previousPublishDirectory)", StringComparison.Ordinal);
        var moveStaged = script.IndexOf("[System.IO.Directory]::Move($stagingPublishDirectory, $publishDirectory)", StringComparison.Ordinal);
        var deletePrevious = script.IndexOf("[System.IO.Directory]::Delete($previousPublishDirectory, $true)", StringComparison.Ordinal);
        Assert.True(publishExitCheck >= 0);
        Assert.True(movePrevious > publishExitCheck);
        Assert.True(moveStaged > movePrevious);
        Assert.True(deletePrevious > moveStaged);
    }

    [Fact]
    public async Task PublishScript_DeclaresPowerShell7BeforeChangingOutput()
    {
        var script = await File.ReadAllTextAsync(ScriptPath);

        Assert.StartsWith("#requires -Version 7.0", script.TrimStart('\uFEFF'));
        var readme = await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(ScriptPath))!, "README.md"));
        Assert.Contains("PowerShell 7", readme);
    }

    [Fact]
    public async Task PublishScript_UsesUniqueProjectSeparatedArtifactsDirectory()
    {
        var script = await File.ReadAllTextAsync(ScriptPath);

        Assert.Contains("[Guid]::NewGuid().ToString('N')", script);
        Assert.DoesNotContain("BaseIntermediateOutputPath", script);
        Assert.DoesNotContain("BaseOutputPath", script);
    }
}
