function Resolve-NuGetLicenseMetadata {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [object] $Assets,
        [Parameter(Mandatory)] [string] $LibraryName,
        [Parameter(Mandatory)] [object] $Library
    )

    $parts = $LibraryName.Split('/', 2)
    if ($Library.type -ne 'package' -or $parts.Count -ne 2 -or [string]::IsNullOrWhiteSpace($Library.path)) {
        return [pscustomobject]@{ id = $parts[0]; version = if ($parts.Count -gt 1) { $parts[1] } else { '' }; license = 'UNKNOWN - package metadata is incomplete'; licenseType = 'unknown'; licenseFileExists = $false; resolutionReason = 'AssetsPackagePathMissing' }
    }

    $relativeParts = ([string]$Library.path).Replace('\', '/').Split('/')
    if (
        ([IO.Path]::IsPathRooted([string]$Library.path)) -or
        ([string]$Library.path -match '^[A-Za-z]:') -or
        ($relativeParts.Where({ $_ -in @('', '.', '..') }).Count -gt 0)
    ) {
        return [pscustomobject]@{ id = $parts[0]; version = $parts[1]; license = 'UNKNOWN - package path was rejected'; licenseType = 'unknown'; licenseFileExists = $false; resolutionReason = 'UnsafeAssetsPackagePath' }
    }

    $comparison = if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
    $invalidNuspec = $false
    foreach ($folder in $Assets.packageFolders.PSObject.Properties) {
        try {
            $root = [IO.Path]::GetFullPath($folder.Name)
            $rootPrefix = $root.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
            $packageDirectory = [IO.Path]::GetFullPath((Join-Path $root ([string]$Library.path.Replace('/', [IO.Path]::DirectorySeparatorChar))))
            if (-not $packageDirectory.StartsWith($rootPrefix, $comparison) -or -not (Test-Path -LiteralPath $packageDirectory -PathType Container)) {
                continue
            }

            foreach ($nuspecFile in Get-ChildItem -LiteralPath $packageDirectory -File -Filter '*.nuspec' -ErrorAction SilentlyContinue) {
                $settings = [System.Xml.XmlReaderSettings]::new()
                $settings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
                $settings.XmlResolver = $null
                $document = [System.Xml.XmlDocument]::new()
                $document.XmlResolver = $null
                $textReader = [System.IO.StringReader]::new((Get-Content -LiteralPath $nuspecFile.FullName -Raw))
                $xmlReader = [System.Xml.XmlReader]::Create($textReader, $settings)
                try {
                    $document.Load($xmlReader)
                }
                catch {
                    $invalidNuspec = $true
                    continue
                }
                finally {
                    $xmlReader.Dispose()
                    $textReader.Dispose()
                }

                $idNode = $document.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='id']")
                $versionNode = $document.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='version']")
                if (
                    -not $idNode -or -not $versionNode -or
                    -not [string]::Equals($idNode.InnerText, $parts[0], [StringComparison]::OrdinalIgnoreCase) -or
                    -not [string]::Equals($versionNode.InnerText, $parts[1], [StringComparison]::OrdinalIgnoreCase)
                ) {
                    continue
                }

                $licenseNode = $document.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='license']")
                if ($licenseNode) {
                    $licenseValue = $licenseNode.InnerText.Trim()
                    $licenseType = $licenseNode.GetAttribute('type').Trim().ToLowerInvariant()
                    if ([string]::IsNullOrWhiteSpace($licenseValue)) { break }

                    if ($licenseType -eq 'file') {
                        $licenseParts = $licenseValue.Replace('\', '/').Split('/')
                        if (
                            ([IO.Path]::IsPathRooted($licenseValue)) -or
                            ($licenseValue -match '^[A-Za-z]:') -or
                            ($licenseParts.Where({ $_ -in @('', '.', '..') }).Count -gt 0)
                        ) {
                            return [pscustomobject]@{ id = $parts[0]; version = $parts[1]; license = 'UNKNOWN - declared license file path was rejected'; licenseType = 'file'; licenseFileExists = $false; resolutionReason = 'UnsafeLicenseFilePath' }
                        }
                        $licensePath = [IO.Path]::GetFullPath((Join-Path $packageDirectory ($licenseValue.Replace('/', [IO.Path]::DirectorySeparatorChar))))
                        if (-not $licensePath.StartsWith($packageDirectory.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar, $comparison)) {
                            return [pscustomobject]@{ id = $parts[0]; version = $parts[1]; license = 'UNKNOWN - declared license file path was rejected'; licenseType = 'file'; licenseFileExists = $false; resolutionReason = 'UnsafeLicenseFilePath' }
                        }
                        $exists = Test-Path -LiteralPath $licensePath -PathType Leaf
                        $copyrightNode = $document.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='copyright']")
                        return [pscustomobject]@{ id = $parts[0]; version = $parts[1]; license = if ($exists) { "SEE LICENSE FILE: $licenseValue" } else { 'UNKNOWN - declared license file is missing' }; licenseType = 'file'; licenseFileExists = $exists; licenseSourcePath = if ($exists) { $licensePath } else { $null }; packageDirectory = $packageDirectory; nuspecSourcePath = $nuspecFile.FullName; copyright = if ($copyrightNode -and -not [string]::IsNullOrWhiteSpace($copyrightNode.InnerText)) { $copyrightNode.InnerText.Trim() } else { $null }; resolutionReason = if ($exists) { 'Resolved' } else { 'DeclaredLicenseFileMissing' } }
                    }

                    if ($licenseType -in @('expression', 'url')) {
                        $copyrightNode = $document.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='copyright']")
                        return [pscustomobject]@{ id = $parts[0]; version = $parts[1]; license = $licenseValue; licenseType = $licenseType; licenseFileExists = $false; licenseSourcePath = $null; packageDirectory = $packageDirectory; nuspecSourcePath = $nuspecFile.FullName; copyright = if ($copyrightNode -and -not [string]::IsNullOrWhiteSpace($copyrightNode.InnerText)) { $copyrightNode.InnerText.Trim() } else { $null }; resolutionReason = 'Resolved' }
                    }
                    break
                }

                $licenseUrlNode = $document.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='licenseUrl']")
                if ($licenseUrlNode -and -not [string]::IsNullOrWhiteSpace($licenseUrlNode.InnerText)) {
                    $copyrightNode = $document.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='copyright']")
                    return [pscustomobject]@{ id = $parts[0]; version = $parts[1]; license = $licenseUrlNode.InnerText.Trim(); licenseType = 'legacy-url'; licenseFileExists = $false; licenseSourcePath = $null; packageDirectory = $packageDirectory; nuspecSourcePath = $nuspecFile.FullName; copyright = if ($copyrightNode -and -not [string]::IsNullOrWhiteSpace($copyrightNode.InnerText)) { $copyrightNode.InnerText.Trim() } else { $null }; resolutionReason = 'ResolvedFromLegacyLicenseUrl' }
                }
                break
            }
        }
        catch {
            $invalidNuspec = $true
        }
    }

    $reason = if ($invalidNuspec) { 'NuspecInvalidOrUnreadable' } else { 'NuspecOrLicenseMetadataMissing' }
    return [pscustomobject]@{ id = $parts[0]; version = $parts[1]; license = "UNKNOWN - review package license ($reason)"; licenseType = 'unknown'; licenseFileExists = $false; resolutionReason = $reason }
}

function Get-ReleaseRuntimePackIds {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string[]] $FrameworkNames,
        [Parameter(Mandatory)] [bool] $SelfContained
    )

    $packageIds = [System.Collections.Generic.List[string]]::new()
    if ($SelfContained) {
        if ($FrameworkNames -contains 'Microsoft.NETCore.App') { $packageIds.Add('Microsoft.NETCore.App.Runtime.win-x64') }
        if ($FrameworkNames -contains 'Microsoft.WindowsDesktop.App') { $packageIds.Add('Microsoft.WindowsDesktop.App.Runtime.win-x64') }
    }

    # Both FDD and SCD publish a win-x64 apphost executable. FDD does not
    # bundle framework runtime packs, but it does bundle this apphost pack.
    $packageIds.Add('Microsoft.NETCore.App.Host.win-x64')
    return @($packageIds | Select-Object -Unique)
}

function Get-ReleaseAppHostPackVersion {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [object[]] $KnownAppHostPacks,
        [Parameter(Mandatory)] [string] $TargetFramework,
        [Parameter(Mandatory)] [string] $RuntimeIdentifier,
        [string] $PackageId = 'Microsoft.NETCore.App.Host.win-x64'
    )

    $frameworkMatch = [regex]::Match($TargetFramework, '^(net\d+\.\d+)')
    if (-not $frameworkMatch.Success) { throw "Could not resolve the .NET target framework moniker from '$TargetFramework'." }

    $matches = @(
        foreach ($pack in $KnownAppHostPacks) {
            $packName = ([string]$pack.AppHostPackNamePattern).Replace('**RID**', $RuntimeIdentifier)
            $runtimeIdentifiers = @(([string]$pack.AppHostRuntimeIdentifiers).Split(';', [StringSplitOptions]::RemoveEmptyEntries))
            if (
                [string]::Equals([string]$pack.TargetFramework, $frameworkMatch.Groups[1].Value, [StringComparison]::OrdinalIgnoreCase) -and
                [string]::Equals($packName, $PackageId, [StringComparison]::OrdinalIgnoreCase) -and
                $runtimeIdentifiers -contains $RuntimeIdentifier -and
                -not [string]::IsNullOrWhiteSpace([string]$pack.AppHostPackVersion)
            ) {
                $pack
            }
        }
    )
    if ($matches.Count -ne 1) { throw "Expected one SDK apphost pack entry for $($frameworkMatch.Groups[1].Value)/$RuntimeIdentifier/$PackageId; found $($matches.Count)." }

    $version = [string]$matches[0].AppHostPackVersion
    if ($version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw "SDK apphost pack version is not exact: '$version'." }
    return $version
}

function New-ReleaseRuntimePackDownloadProject {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string] $PackageId,
        [Parameter(Mandatory)] [string] $Version,
        [string] $TargetFramework = 'net10.0'
    )

    if ($PackageId -notmatch '^[A-Za-z0-9][A-Za-z0-9_.-]*$') { throw "Runtime pack package ID is invalid: '$PackageId'." }
    if ($Version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw "Runtime pack package version is not exact: '$Version'." }
    if ($TargetFramework -notmatch '^net\d+\.\d+$') { throw "Runtime pack download target framework is invalid: '$TargetFramework'." }

    return @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>$TargetFramework</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <PackageDownload Include="$PackageId" Version="[$Version]" />
  </ItemGroup>
</Project>
"@
}

function Copy-ReleasePackageLicenseDocuments {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string] $PackageId,
        [Parameter(Mandatory)] [string] $Version,
        [Parameter(Mandatory)] [object] $LicenseMetadata,
        [Parameter(Mandatory)] [string] $DestinationRoot,
        [Parameter(Mandatory)] [string] $SpdxDirectory,
        [ValidateSet('nuget', 'runtime')] [string] $DocumentCategory = 'nuget'
    )

    if ($PackageId -notmatch '^[A-Za-z0-9_.-]+$' -or $Version -notmatch '^[A-Za-z0-9_.+-]+$') {
        throw "Unsafe package ID or version for license document path: $PackageId/$Version"
    }
    if ($LicenseMetadata.licenseType -eq 'unknown' -or [string]::IsNullOrWhiteSpace($LicenseMetadata.packageDirectory)) {
        throw "NuGet license metadata is incomplete for $PackageId/$Version ($($LicenseMetadata.resolutionReason))."
    }

    $packageDirectory = [IO.Path]::GetFullPath([string]$LicenseMetadata.packageDirectory)
    $packagePrefix = $packageDirectory.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    $pathComparison = if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
    $sources = [System.Collections.Generic.List[IO.FileInfo]]::new()
    if ($LicenseMetadata.licenseType -eq 'file') {
        if (-not $LicenseMetadata.licenseFileExists -or -not (Test-Path -LiteralPath $LicenseMetadata.licenseSourcePath -PathType Leaf)) {
            throw "Declared license file is missing for $PackageId/$Version."
        }
        $licenseSource = Get-Item -LiteralPath $LicenseMetadata.licenseSourcePath
        if (-not ([IO.Path]::GetFullPath($licenseSource.FullName).StartsWith($packagePrefix, $pathComparison))) {
            throw "Declared license source is outside the NuGet package directory for $PackageId/$Version."
        }
        $sources.Add($licenseSource)
    }

    $legalNamePattern = '^(license|copying|notice|third[-_. ]party[-_. ]notices?)([-_. ].*)?$'
    foreach ($file in Get-ChildItem -LiteralPath $packageDirectory -File) {
        if ($file.Name -match $legalNamePattern -and [IO.Path]::GetFullPath($file.FullName).StartsWith($packagePrefix, $pathComparison) -and @($sources | Where-Object { [string]::Equals($_.FullName, $file.FullName, $pathComparison) }).Count -eq 0) {
            $sources.Add($file)
        }
    }

    $hasLicenseText = $LicenseMetadata.licenseType -eq 'file' -or @($sources | Where-Object { $_.Name -match '^(license|copying)' }).Count -gt 0
    $upstreamRoot = Join-Path $SpdxDirectory 'upstream'
    if ($PackageId -eq 'NodaTime' -and $Version -eq '3.2.2') {
        foreach ($name in 'NodaTime-3.2.2-LICENSE.txt', 'NodaTime-3.2.2-NOTICE.txt') {
            $upstreamPath = Join-Path $upstreamRoot $name
            if (-not (Test-Path -LiteralPath $upstreamPath -PathType Leaf)) {
                throw "Verified upstream license/notice document is unavailable for $PackageId/$Version ($name)."
            }
            $sources.Add((Get-Item -LiteralPath $upstreamPath))
        }
        if ([string]::IsNullOrWhiteSpace([string]$LicenseMetadata.nuspecSourcePath) -or -not (Test-Path -LiteralPath $LicenseMetadata.nuspecSourcePath -PathType Leaf)) {
            throw "The official package nuspec is unavailable for $PackageId/$Version."
        }
        $nuspec = Get-Item -LiteralPath $LicenseMetadata.nuspecSourcePath
        if (-not [IO.Path]::GetFullPath($nuspec.FullName).StartsWith($packagePrefix, $pathComparison)) {
            throw "The package nuspec is outside the restored package directory for $PackageId/$Version."
        }
        $sources.Add($nuspec)
        $hasLicenseText = $true
    }
    if (-not $hasLicenseText -and $LicenseMetadata.licenseType -eq 'expression') {
        $ids = [regex]::Matches([string]$LicenseMetadata.license, '[A-Za-z0-9][A-Za-z0-9.+-]*') |
            ForEach-Object { $_.Value } |
            Where-Object { $_ -notin @('AND', 'OR', 'WITH') } |
            Select-Object -Unique
        foreach ($licenseId in $ids) {
            $spdxPath = Join-Path $SpdxDirectory ($licenseId + '.txt')
            if (-not (Test-Path -LiteralPath $spdxPath -PathType Leaf)) {
                throw "SPDX license text is unavailable for expression '$($LicenseMetadata.license)' ($PackageId/$Version)."
            }
            $sources.Add((Get-Item -LiteralPath $spdxPath))
        }
        if ([string]::IsNullOrWhiteSpace([string]$LicenseMetadata.nuspecSourcePath) -or -not (Test-Path -LiteralPath $LicenseMetadata.nuspecSourcePath -PathType Leaf)) {
            throw "The official package nuspec is unavailable for SPDX fallback attribution of $PackageId/$Version."
        }
        $nuspec = Get-Item -LiteralPath $LicenseMetadata.nuspecSourcePath
        if (-not [IO.Path]::GetFullPath($nuspec.FullName).StartsWith($packagePrefix, $pathComparison)) {
            throw "The package nuspec is outside the restored package directory for $PackageId/$Version."
        }
        $sources.Add($nuspec)
    }
    elseif (-not $hasLicenseText) {
        throw "A full license text could not be collected for $PackageId/$Version ($($LicenseMetadata.licenseType))."
    }

    if ($sources.Count -eq 0) {
        throw "No redistributable license/notice document was found for $PackageId/$Version."
    }

    $destinationDirectory = Join-Path $DestinationRoot (Join-Path ("licenses/" + $DocumentCategory) (Join-Path $PackageId $Version))
    New-Item -ItemType Directory -Path $destinationDirectory -Force | Out-Null
    $spdxPrefix = [IO.Path]::GetFullPath($SpdxDirectory).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    $upstreamPrefix = [IO.Path]::GetFullPath($upstreamRoot).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    # Windows distribution paths are case-insensitive even when built on Linux.
    $usedDocumentNames = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $result = @(
        foreach ($source in $sources | Sort-Object FullName -Unique -CaseSensitive) {
            $documentName = if ($source.FullName.StartsWith($spdxPrefix, [StringComparison]::Ordinal) -and -not $source.FullName.StartsWith($upstreamPrefix, $pathComparison)) {
                'SPDX-' + $source.Name
            } else { $source.Name }
            $baseName = [IO.Path]::GetFileNameWithoutExtension($documentName)
            $extension = [IO.Path]::GetExtension($documentName)
            $suffix = 2
            while (-not $usedDocumentNames.Add($documentName)) {
                $documentName = "$baseName-$suffix$extension"
                $suffix++
            }
            $target = Join-Path $destinationDirectory $documentName
            Copy-Item -LiteralPath $source.FullName -Destination $target -Force
            [pscustomobject]@{
                path = [IO.Path]::GetRelativePath($DestinationRoot, $target).Replace([string][IO.Path]::DirectorySeparatorChar, '/')
                sha256 = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant()
                source = if ($source.FullName.StartsWith($upstreamPrefix, $pathComparison)) { 'Verified upstream repository' } elseif ($source.FullName.StartsWith($spdxPrefix, [StringComparison]::Ordinal)) { 'SPDX license list' } else { 'NuGet package' }
            }
        }
    )
    return ,$result
}
