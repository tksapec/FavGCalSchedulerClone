param(
    [switch]$SelfContained
)

$ErrorActionPreference = 'Stop'

$repositoryRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'ReleaseLicenseMetadata.ps1')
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

    dotnet restore $projectPath -r win-x64 --artifacts-path $intermediateDirectory -m:1 @windowsTargetingArgument
    if ($LASTEXITCODE -ne 0)
    {
        throw "Restore failed with exit code $LASTEXITCODE."
    }

    dotnet publish $projectPath `
        -c Release `
        -r win-x64 `
        --self-contained:$selfContainedValue `
        --no-restore `
        -m:1 `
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
    $dependencyLicenses = @(
        foreach ($library in $assets.libraries.PSObject.Properties)
        {
            if ($library.Value.type -ne 'package') { continue }
            $licenseMetadata = Resolve-NuGetLicenseMetadata -Assets $assets -LibraryName $library.Name -Library $library.Value
            if ($licenseMetadata.licenseType -eq 'unknown')
            {
                throw "Could not resolve NuGet license metadata for $($library.Name): $($licenseMetadata.resolutionReason). The previous publish output is preserved."
            }
            $documents = Copy-ReleasePackageLicenseDocuments -PackageId $licenseMetadata.id -Version $licenseMetadata.version -LicenseMetadata $licenseMetadata -DestinationRoot $stagingPublishDirectory -SpdxDirectory (Join-Path $repositoryRoot 'docs\third-party-licenses')
            [pscustomobject]@{
                id = $licenseMetadata.id
                version = $licenseMetadata.version
                license = $licenseMetadata.license
                licenseType = $licenseMetadata.licenseType
                licenseFileExists = $licenseMetadata.licenseFileExists
                resolutionReason = $licenseMetadata.resolutionReason
                documents = $documents
            }
        }
    )

    $runtimeConfigPath = Join-Path $stagingPublishDirectory 'FavGCalSchedulerClone.App.runtimeconfig.json'
    if (-not (Test-Path -LiteralPath $runtimeConfigPath -PathType Leaf)) { throw 'Published runtime configuration was not found.' }
    $runtimeConfig = Get-Content -LiteralPath $runtimeConfigPath -Raw | ConvertFrom-Json
    $runtimeFrameworkInfo = @($runtimeConfig.runtimeOptions.frameworks | Where-Object { $_ -and $_.name })
    if ($runtimeFrameworkInfo.Count -eq 0) { $runtimeFrameworkInfo = @($runtimeConfig.runtimeOptions.includedFrameworks | Where-Object { $_ -and $_.name }) }
    if ($runtimeFrameworkInfo.Count -eq 0 -and $runtimeConfig.runtimeOptions.framework -and $runtimeConfig.runtimeOptions.framework.name) { $runtimeFrameworkInfo = @($runtimeConfig.runtimeOptions.framework) }
    $runtimeFrameworks = @($runtimeFrameworkInfo | ForEach-Object { $_.name })
    $runtimeRequirements = @($runtimeFrameworkInfo | ForEach-Object {
        [pscustomobject]@{ framework = $_.name; deployment = if ($SelfContained) { 'bundled' } else { 'external' }; version = $_.version }
    })
    $runtimeLicenses = @()
    if ($SelfContained)
    {
        $runtimePackIds = @()
        if ($runtimeFrameworks -contains 'Microsoft.NETCore.App') { $runtimePackIds += 'Microsoft.NETCore.App.Runtime.win-x64' }
        if ($runtimeFrameworks -contains 'Microsoft.WindowsDesktop.App') { $runtimePackIds += 'Microsoft.WindowsDesktop.App.Runtime.win-x64' }
        # The generated win-x64 executable uses the official apphost pack as well as framework packs.
        $runtimePackIds += 'Microsoft.NETCore.App.Host.win-x64'
        $downloadDependencies = @($assets.project.frameworks.PSObject.Properties | ForEach-Object { $_.Value.downloadDependencies } | Where-Object { $_ })
        foreach ($packageId in $runtimePackIds | Select-Object -Unique)
        {
            $download = $downloadDependencies | Where-Object { $_.name -eq $packageId } | Select-Object -First 1
            if (-not $download) { throw "Required self-contained runtime package was not restored: $packageId" }
            $versionMatch = [regex]::Match([string]$download.version, '^\[(?<minimum>[^,\]]+),\s*(?<maximum>[^\]]+)\]$')
            if (-not $versionMatch.Success -or $versionMatch.Groups['minimum'].Value -ne $versionMatch.Groups['maximum'].Value) { throw "Runtime package version was not an exact assets lock: $packageId ($($download.version))" }
            $version = $versionMatch.Groups['minimum'].Value
            $packagePath = $packageId.ToLowerInvariant() + '/' + $version.ToLowerInvariant()
            $runtimeLibrary = [pscustomobject]@{ type = 'package'; path = $packagePath }
            $runtimeMetadata = Resolve-NuGetLicenseMetadata -Assets $assets -LibraryName "$packageId/$version" -Library $runtimeLibrary
            if ($runtimeMetadata.licenseType -eq 'unknown') { throw "Could not resolve runtime license metadata for $packageId/$version ($($runtimeMetadata.resolutionReason))." }
            $documents = Copy-ReleasePackageLicenseDocuments -PackageId $packageId -Version $version -LicenseMetadata $runtimeMetadata -DestinationRoot $stagingPublishDirectory -SpdxDirectory (Join-Path $repositoryRoot 'docs\third-party-licenses') -DocumentCategory runtime
            $runtimeLicenses += [pscustomobject]@{ id = $packageId; version = $version; license = $runtimeMetadata.license; documents = $documents }
        }
    }

    $applicationLicenseCandidates = @('LICENSE', 'LICENSE.txt', 'LICENSE.md') | ForEach-Object { Join-Path $repositoryRoot $_ }
    $applicationLicense = $applicationLicenseCandidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if ($applicationLicense)
    {
        $target = Join-Path $stagingPublishDirectory ('licenses/application/' + [IO.Path]::GetFileName($applicationLicense))
        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
        Copy-Item -LiteralPath $applicationLicense -Destination $target -Force
        $applicationLicenseInfo = [pscustomobject]@{ status = 'declared'; path = [IO.Path]::GetRelativePath($stagingPublishDirectory, $target).Replace([string][IO.Path]::DirectorySeparatorChar, '/'); sha256 = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant() }
    }
    else
    {
        Write-Warning 'No application LICENSE file is declared in the repository; third-party documents are packaged, but the application distribution terms still require confirmation by the rights holder.'
        $applicationLicenseInfo = [pscustomobject]@{ status = 'not-declared'; path = $null; sha256 = $null }
    }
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
        applicationLicense = $applicationLicenseInfo
        packageLicenses = $dependencyLicenses
        runtimeRequirements = $runtimeRequirements
        runtimeLicenses = $runtimeLicenses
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
