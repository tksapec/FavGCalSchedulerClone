param(
    [switch]$SelfContained
)

$ErrorActionPreference = 'Stop'

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repositoryRoot 'FavGCalSchedulerClone.App\FavGCalSchedulerClone.App.csproj'
$publishDirectory = Join-Path $repositoryRoot 'publish'
$temporaryRoot = if ($env:TEMP) { $env:TEMP } else { [System.IO.Path]::GetTempPath() }
$intermediateDirectory = Join-Path $temporaryRoot ("FavGCalSchedulerClone-publish-artifacts." + [Guid]::NewGuid().ToString('N'))
# Keep staged release output on the same volume as the final publish directory so
# Directory.Move remains a same-volume rename even when the repository is not on C:.
$stagingPublishDirectory = Join-Path $repositoryRoot ("publish.staging." + [Guid]::NewGuid().ToString('N'))
$previousPublishDirectory = Join-Path $repositoryRoot ("publish.previous." + [Guid]::NewGuid().ToString('N'))
$selfContainedValue = $SelfContained.ToString().ToLowerInvariant()
$windowsTargetingArgument = @()
if ($PSVersionTable.PSEdition -eq 'Core' -and ($IsLinux -or $IsMacOS))
{
    $windowsTargetingArgument = @('-p:EnableWindowsTargeting=true')
}
$publishMutex = [System.Threading.Mutex]::new($false, 'Local\FavGCalSchedulerClone.Publish')
$publishLockAcquired = $false
$repositoryLocationPushed = $false

try
{
    try
    {
        $publishLockAcquired = $publishMutex.WaitOne(0)
    }
    catch [System.Threading.AbandonedMutexException]
    {
        # WaitOne acquires an abandoned mutex; continue under the acquired lock.
        $publishLockAcquired = $true
        Write-Warning 'Recovered an abandoned publish lock; checking preserved output directories.'
    }
    if (-not $publishLockAcquired)
    {
        throw 'Another release publish is already running.'
    }
    Push-Location $repositoryRoot
    $repositoryLocationPushed = $true

    if (-not (Test-Path -LiteralPath $publishDirectory))
    {
        $recoverablePrevious = @(Get-ChildItem -LiteralPath $repositoryRoot -Directory -Filter 'publish.previous.*' | Sort-Object LastWriteTime -Descending)
        if ($recoverablePrevious.Count -gt 0)
        {
            [System.IO.Directory]::Move($recoverablePrevious[0].FullName, $publishDirectory)
            Write-Warning "Restored the most recent preserved publish output: $publishDirectory"
        }
    }

    dotnet restore $projectPath -r win-x64 --artifacts-path $intermediateDirectory @windowsTargetingArgument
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
        --artifacts-path $intermediateDirectory `
        @windowsTargetingArgument

    if ($LASTEXITCODE -ne 0)
    {
        throw "Publish failed with exit code $LASTEXITCODE."
    }

    $expectedExecutable = Join-Path $stagingPublishDirectory 'FavGCalSchedulerClone.App.exe'
    if (-not (Test-Path -LiteralPath $expectedExecutable -PathType Leaf))
    {
        throw "Published executable was not found: $expectedExecutable"
    }
    $managedAssembly = Join-Path $stagingPublishDirectory 'FavGCalSchedulerClone.App.dll'
    if (-not (Test-Path -LiteralPath $managedAssembly -PathType Leaf))
    {
        throw "Published managed assembly was not found: $managedAssembly"
    }

    $assetsPath = $null
    foreach ($candidate in Get-ChildItem -LiteralPath $intermediateDirectory -Filter 'project.assets.json' -File -Recurse)
    {
        try
        {
            $candidateAssets = Get-Content -LiteralPath $candidate.FullName -Raw | ConvertFrom-Json
            if ([System.IO.Path]::GetFullPath($candidateAssets.project.restore.projectPath) -eq [System.IO.Path]::GetFullPath($projectPath))
            {
                $assetsPath = $candidate.FullName
                $assets = $candidateAssets
                break
            }
        }
        catch { }
    }
    if (-not $assetsPath) { throw 'Restored dependency inventory for the App project is missing.' }
    $globalPackages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else {
        Join-Path (Join-Path ([System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::UserProfile)) '.nuget') 'packages'
    }
    $dependencyLicenses = @(
        foreach ($library in $assets.libraries.PSObject.Properties)
        {
            if ($library.Value.type -ne 'package') { continue }
            $parts = $library.Name.Split('/', 2)
            if ($parts.Count -ne 2) { continue }
            # NuGet normalizes both the cache directory and .nuspec filename to lowercase.
            # Use the normalized ID here so license metadata is found on case-sensitive filesystems.
            $nuspecPath = Join-Path (Join-Path (Join-Path $globalPackages $parts[0].ToLowerInvariant()) $parts[1].ToLowerInvariant()) "$($parts[0].ToLowerInvariant()).nuspec"
            $license = 'UNKNOWN - review package license before redistribution'
            if (Test-Path -LiteralPath $nuspecPath -PathType Leaf)
            {
                [xml]$nuspec = Get-Content -LiteralPath $nuspecPath -Raw
                $licenseNode = $nuspec.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='license']")
                $licenseUrlNode = $nuspec.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='licenseUrl']")
                if ($licenseNode) { $license = $licenseNode.InnerText }
                elseif ($licenseUrlNode) { $license = $licenseUrlNode.InnerText }
            }
            [pscustomobject]@{ id = $parts[0]; version = $parts[1]; license = $license }
        }
    )
    $payloadFiles = @(Get-ChildItem -LiteralPath $stagingPublishDirectory -File -Recurse | Sort-Object FullName | ForEach-Object {
        [pscustomobject]@{
            path = [System.IO.Path]::GetRelativePath($stagingPublishDirectory, $_.FullName).Replace('\', '/')
            sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    })
    $sdkVersion = (& dotnet --version).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Could not read the .NET SDK version for the release manifest.' }
    $releaseManifest = [pscustomobject]@{
        formatVersion = 1
        application = 'FavGCalSchedulerClone'
        applicationVersion = [System.Reflection.AssemblyName]::GetAssemblyName($managedAssembly).Version.ToString()
        runtimeIdentifier = 'win-x64'
        deployment = if ($SelfContained) { 'self-contained' } else { 'framework-dependent; requires .NET 10 Windows Desktop Runtime x64' }
        sdkVersion = $sdkVersion
        createdUtc = [DateTime]::UtcNow.ToString('O')
        packageLicenses = $dependencyLicenses
        files = $payloadFiles
    }
    $manifestPath = Join-Path $stagingPublishDirectory 'release-manifest.json'
    $releaseManifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath -Encoding utf8
    $checksumLines = @(Get-ChildItem -LiteralPath $stagingPublishDirectory -File -Recurse |
        Where-Object { $_.Name -ne 'SHA256SUMS.txt' } | Sort-Object FullName | ForEach-Object {
            $relativePath = [System.IO.Path]::GetRelativePath($stagingPublishDirectory, $_.FullName).Replace('\', '/')
            "$(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256 | Select-Object -ExpandProperty Hash)  $relativePath"
        })
    $checksumLines | Set-Content -LiteralPath (Join-Path $stagingPublishDirectory 'SHA256SUMS.txt') -Encoding utf8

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
