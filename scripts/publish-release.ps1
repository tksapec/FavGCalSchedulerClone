param(
    [switch]$SelfContained
)

$ErrorActionPreference = 'Stop'

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repositoryRoot 'FavGCalSchedulerClone.App\FavGCalSchedulerClone.App.csproj'
$publishDirectory = Join-Path $repositoryRoot 'publish'
$intermediateDirectory = Join-Path $env:TEMP ("FavGCalSchedulerClone-publish-artifacts." + [Guid]::NewGuid().ToString('N'))
# Keep staged release output on the same volume as the final publish directory so
# Directory.Move remains a same-volume rename even when the repository is not on C:.
$stagingPublishDirectory = Join-Path $repositoryRoot ("publish.staging." + [Guid]::NewGuid().ToString('N'))
$previousPublishDirectory = Join-Path $repositoryRoot ("publish.previous." + [Guid]::NewGuid().ToString('N'))
$selfContainedValue = $SelfContained.ToString().ToLowerInvariant()
$publishMutex = [System.Threading.Mutex]::new($false, 'Local\FavGCalSchedulerClone.Publish')
$publishLockAcquired = $false
$repositoryLocationPushed = $false

try
{
    $publishLockAcquired = $publishMutex.WaitOne(0)
    if (-not $publishLockAcquired)
    {
        throw 'Another release publish is already running.'
    }
    Push-Location $repositoryRoot
    $repositoryLocationPushed = $true

    dotnet restore $projectPath -r win-x64 --artifacts-path $intermediateDirectory
    if ($LASTEXITCODE -ne 0)
    {
        throw "Restore failed with exit code $LASTEXITCODE."
    }

    dotnet publish $projectPath `
        -c Release `
        -r win-x64 `
        --self-contained:$selfContainedValue `
        --no-restore `
        -o $stagingPublishDirectory `
        --artifacts-path $intermediateDirectory

    if ($LASTEXITCODE -ne 0)
    {
        throw "Publish failed with exit code $LASTEXITCODE."
    }

    $expectedExecutable = Join-Path $stagingPublishDirectory 'FavGCalSchedulerClone.App.exe'
    if (-not (Test-Path -LiteralPath $expectedExecutable -PathType Leaf))
    {
        throw "Published executable was not found: $expectedExecutable"
    }

    if (Test-Path -LiteralPath $publishDirectory)
    {
        [System.IO.Directory]::Move($publishDirectory, $previousPublishDirectory)
    }

    try
    {
        [System.IO.Directory]::Move($stagingPublishDirectory, $publishDirectory)
    }
    catch
    {
        if ((Test-Path -LiteralPath $previousPublishDirectory) -and -not (Test-Path -LiteralPath $publishDirectory))
        {
            [System.IO.Directory]::Move($previousPublishDirectory, $publishDirectory)
        }
        throw
    }

    if (Test-Path -LiteralPath $previousPublishDirectory)
    {
        try
        {
            [System.IO.Directory]::Delete($previousPublishDirectory, $true)
        }
        catch
        {
            Write-Warning "New publish succeeded, but previous output cleanup failed: $previousPublishDirectory"
        }
    }
}
finally
{
    if (Test-Path -LiteralPath $stagingPublishDirectory)
    {
        try { [System.IO.Directory]::Delete($stagingPublishDirectory, $true) }
        catch { Write-Warning "Could not remove staging output: $stagingPublishDirectory" }
    }
    if (Test-Path -LiteralPath $intermediateDirectory)
    {
        try { [System.IO.Directory]::Delete($intermediateDirectory, $true) }
        catch { Write-Warning "Could not remove temporary build artifacts: $intermediateDirectory" }
    }
    if ($repositoryLocationPushed)
    {
        Pop-Location
    }
    if ($publishLockAcquired)
    {
        $publishMutex.ReleaseMutex()
    }
    $publishMutex.Dispose()
}

Write-Host "Release artifact: $publishDirectory\FavGCalSchedulerClone.App.exe"
