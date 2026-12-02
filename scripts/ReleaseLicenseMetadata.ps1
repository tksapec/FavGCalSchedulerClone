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
                        return [pscustomobject]@{ id = $parts[0]; version = $parts[1]; license = if ($exists) { "SEE LICENSE FILE: $licenseValue" } else { 'UNKNOWN - declared license file is missing' }; licenseType = 'file'; licenseFileExists = $exists; resolutionReason = if ($exists) { 'Resolved' } else { 'DeclaredLicenseFileMissing' } }
                    }

                    if ($licenseType -in @('expression', 'url')) {
                        return [pscustomobject]@{ id = $parts[0]; version = $parts[1]; license = $licenseValue; licenseType = $licenseType; licenseFileExists = $false; resolutionReason = 'Resolved' }
                    }
                    break
                }

                $licenseUrlNode = $document.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='licenseUrl']")
                if ($licenseUrlNode -and -not [string]::IsNullOrWhiteSpace($licenseUrlNode.InnerText)) {
                    return [pscustomobject]@{ id = $parts[0]; version = $parts[1]; license = $licenseUrlNode.InnerText.Trim(); licenseType = 'legacy-url'; licenseFileExists = $false; resolutionReason = 'ResolvedFromLegacyLicenseUrl' }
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
