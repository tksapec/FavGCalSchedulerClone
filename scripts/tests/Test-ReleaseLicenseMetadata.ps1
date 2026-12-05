#requires -Version 7.0

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..' 'ReleaseLicenseMetadata.ps1')

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ("release-license-test-" + [guid]::NewGuid().ToString('N'))
$rootA = Join-Path $tempRoot 'packages-a'
$rootB = Join-Path $tempRoot 'packages-b'
$previousNuGetPackages = $env:NUGET_PACKAGES
New-Item -ItemType Directory -Path $rootA, $rootB -Force | Out-Null
$env:NUGET_PACKAGES = Join-Path $tempRoot 'wrong-global-packages-root'

function Write-Nuspec([string]$root, [string]$path, [string]$xml) {
    $directory = Join-Path $root $path
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $directory (($path.Split('/')[0]) + '.nuspec').ToLowerInvariant()) -Value $xml -Encoding utf8
    return $directory
}

try {
    $expressionPath = Write-Nuspec $rootA 'widgets.a/1.2.3' '<package><metadata><id>Widgets.A</id><version>1.2.3</version><license type="expression">MIT OR Apache-2.0</license></metadata></package>'
    $filePath = Write-Nuspec $rootB 'file.license/2.0' '<package><metadata><id>File.License</id><version>2.0</version><license type="file">LICENSE.txt</license></metadata></package>'
    Set-Content -LiteralPath (Join-Path $filePath 'LICENSE.txt') -Value 'synthetic license text' -Encoding utf8
    [void](Write-Nuspec $rootB 'url.license/3.0' '<package><metadata><id>Url.License</id><version>3.0</version><license type="url">https://example.invalid/license</license></metadata></package>')
    [void](Write-Nuspec $rootA 'bad.xml/1.0' '<package><metadata>')

    $assets = '{"packageFolders":{"' + $rootA.Replace('\', '\\') + '/":{},"' + $rootB.Replace('\', '\\') + '/":{}},"libraries":{"Widgets.A/1.2.3":{"type":"package","path":"widgets.a/1.2.3"},"File.License/2.0":{"type":"package","path":"file.license/2.0"},"Url.License/3.0":{"type":"package","path":"url.license/3.0"},"Missing.Package/1.0":{"type":"package","path":"missing.package/1.0"},"Bad.Xml/1.0":{"type":"package","path":"bad.xml/1.0"},"Escape.Package/1.0":{"type":"package","path":"../escape.package/1.0"}}}' | ConvertFrom-Json
    $actual = @{}
    foreach ($entry in $assets.libraries.PSObject.Properties) {
        $actual[$entry.Name] = Resolve-NuGetLicenseMetadata -Assets $assets -LibraryName $entry.Name -Library $entry.Value
    }

    if ($actual['Widgets.A/1.2.3'].license -ne 'MIT OR Apache-2.0' -or $actual['Widgets.A/1.2.3'].licenseType -ne 'expression') { throw 'expression license lookup failed' }
    if ($actual['File.License/2.0'].license -ne 'SEE LICENSE FILE: LICENSE.txt' -or -not $actual['File.License/2.0'].licenseFileExists) { throw 'license file metadata was misrepresented' }
    if ($actual['Url.License/3.0'].license -ne 'https://example.invalid/license' -or $actual['Url.License/3.0'].licenseType -ne 'url') { throw 'URL license lookup failed' }
    foreach ($name in 'Missing.Package/1.0', 'Bad.Xml/1.0', 'Escape.Package/1.0') {
        if ($actual[$name].license -notlike 'UNKNOWN*' -or [string]::IsNullOrWhiteSpace($actual[$name].resolutionReason)) { throw "unknown reason missing for $name" }
    }

    $spdxRoot = Join-Path $tempRoot 'spdx'
    $outputRoot = Join-Path $tempRoot 'out'
    $upstreamRoot = Join-Path $spdxRoot 'upstream'
    New-Item -ItemType Directory -Path $spdxRoot -Force | Out-Null
    New-Item -ItemType Directory -Path $upstreamRoot -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $spdxRoot 'MIT.txt') -Value 'synthetic SPDX MIT' -Encoding utf8
    Set-Content -LiteralPath (Join-Path $spdxRoot 'Apache-2.0.txt') -Value 'synthetic SPDX Apache' -Encoding utf8
    Set-Content -LiteralPath (Join-Path $upstreamRoot 'NodaTime-3.2.2-LICENSE.txt') -Value 'verified upstream license fixture' -Encoding utf8
    Set-Content -LiteralPath (Join-Path $upstreamRoot 'NodaTime-3.2.2-NOTICE.txt') -Value 'verified upstream notice fixture' -Encoding utf8
    $expressionMetadata = $actual['Widgets.A/1.2.3']
    $expressionMetadata | Add-Member -NotePropertyName packageDirectory -NotePropertyValue $expressionPath -Force
    $expressionDocuments = Copy-ReleasePackageLicenseDocuments -PackageId 'Widgets.A' -Version '1.2.3' -LicenseMetadata $expressionMetadata -DestinationRoot $outputRoot -SpdxDirectory $spdxRoot
    if ($expressionDocuments.Count -ne 3 -or @($expressionDocuments | Where-Object { -not (Test-Path -LiteralPath (Join-Path $outputRoot $_.path) -PathType Leaf) }).Count -ne 0) { throw 'SPDX license texts and the original package nuspec were not copied into the package-specific directory' }

    $frameworkNames = @('Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App')
    $fddRuntimePacks = @(Get-ReleaseRuntimePackIds -FrameworkNames $frameworkNames -SelfContained:$false)
    $scdRuntimePacks = @(Get-ReleaseRuntimePackIds -FrameworkNames $frameworkNames -SelfContained:$true | Sort-Object)
    if ($fddRuntimePacks.Count -ne 1 -or $fddRuntimePacks[0] -ne 'Microsoft.NETCore.App.Host.win-x64') { throw "FDD must bundle only its apphost pack, not framework runtimes: $($fddRuntimePacks -join ', ')" }
    $expectedScdRuntimePacks = @('Microsoft.NETCore.App.Host.win-x64', 'Microsoft.NETCore.App.Runtime.win-x64', 'Microsoft.WindowsDesktop.App.Runtime.win-x64') | Sort-Object
    if (($scdRuntimePacks -join '|') -ne ($expectedScdRuntimePacks -join '|')) { throw "SCD must include its apphost and configured framework packs: $($scdRuntimePacks -join ', ')" }

    $knownAppHostPacks = @(
        [pscustomobject]@{ TargetFramework = 'net10.0'; AppHostPackNamePattern = 'Microsoft.NETCore.App.Host.**RID**'; AppHostPackVersion = '10.0.15'; AppHostRuntimeIdentifiers = 'win-x64;linux-x64' },
        [pscustomobject]@{ TargetFramework = 'net9.0'; AppHostPackNamePattern = 'Microsoft.NETCore.App.Host.**RID**'; AppHostPackVersion = '9.0.23'; AppHostRuntimeIdentifiers = 'win-x64;linux-x64' }
    )
    $localAppHostVersion = Get-ReleaseAppHostPackVersion -KnownAppHostPacks $knownAppHostPacks -TargetFramework 'net10.0-windows10.0.17763.0' -RuntimeIdentifier 'win-x64'
    if ($localAppHostVersion -ne '10.0.15') { throw "Windows SDK bundled apphost pack version was not resolved: $localAppHostVersion" }
    $downloadProject = New-ReleaseRuntimePackDownloadProject -PackageId 'Microsoft.NETCore.App.Host.win-x64' -Version $localAppHostVersion
    [xml]$downloadXml = $downloadProject
    $packageDownload = $downloadXml.Project.ItemGroup.PackageDownload
    if ($packageDownload.Include -ne 'Microsoft.NETCore.App.Host.win-x64' -or $packageDownload.Version -ne '[10.0.15]') { throw 'Apphost package restore must use an exact PackageDownload version' }
    $invalidPackageIdRejected = $false
    try { [void](New-ReleaseRuntimePackDownloadProject -PackageId '../unsafe' -Version '10.0.15') } catch { $invalidPackageIdRejected = $true }
    if (-not $invalidPackageIdRejected) { throw 'Runtime pack project accepted an unsafe package ID' }

    $nodaPath = Write-Nuspec $rootA 'nodatime/3.2.2' '<package><metadata><id>NodaTime</id><version>3.2.2</version><authors>Jon Skeet</authors><license type="expression">Apache-2.0</license></metadata></package>'
    $nodaAssets = ('{"packageFolders":{"' + $rootA.Replace('\', '\\') + '/":{}},"libraries":{"NodaTime/3.2.2":{"type":"package","path":"nodatime/3.2.2"}}}') | ConvertFrom-Json
    $nodaMetadata = Resolve-NuGetLicenseMetadata $nodaAssets 'NodaTime/3.2.2' $nodaAssets.libraries.'NodaTime/3.2.2'
    $nodaDocuments = Copy-ReleasePackageLicenseDocuments -PackageId 'NodaTime' -Version '3.2.2' -LicenseMetadata $nodaMetadata -DestinationRoot $outputRoot -SpdxDirectory $spdxRoot
    if ($nodaMetadata.copyright -or @($nodaDocuments | Where-Object { $_.source -ne 'Verified upstream repository' -and $_.source -ne 'NuGet package' }).Count -gt 0) { throw 'NodaTime attribution must preserve upstream files without inferring a copyright holder or substituting SPDX text' }
    if (@($nodaDocuments | Where-Object { $_.source -eq 'Verified upstream repository' }).Count -ne 2) { throw 'NodaTime upstream license and notice were not included' }
    Remove-Item -LiteralPath (Join-Path $upstreamRoot 'NodaTime-3.2.2-NOTICE.txt')
    $missingUpstreamNoticeRejected = $false
    try { [void](Copy-ReleasePackageLicenseDocuments -PackageId 'NodaTime' -Version '3.2.2' -LicenseMetadata $nodaMetadata -DestinationRoot $outputRoot -SpdxDirectory $spdxRoot) } catch { $missingUpstreamNoticeRejected = $true }
    if (-not $missingUpstreamNoticeRejected) { throw 'Missing verified upstream notice was accepted' }
    Set-Content -LiteralPath (Join-Path $upstreamRoot 'NodaTime-3.2.2-NOTICE.txt') -Value 'verified upstream notice fixture' -Encoding utf8

    $namedLicensePath = Write-Nuspec $rootA 'named.license/1.0' '<package><metadata><id>Named.License</id><version>1.0</version><license type="file">legal/terms.txt</license></metadata></package>'
    New-Item -ItemType Directory -Path (Join-Path $namedLicensePath 'legal') -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $namedLicensePath 'legal/terms.txt') -Value 'declared terms' -Encoding utf8
    $namedMetadata = Resolve-NuGetLicenseMetadata $assets 'Named.License/1.0' ([pscustomobject]@{ type = 'package'; path = 'named.license/1.0' })
    $namedDocuments = Copy-ReleasePackageLicenseDocuments -PackageId 'Named.License' -Version '1.0' -LicenseMetadata $namedMetadata -DestinationRoot $outputRoot -SpdxDirectory $spdxRoot
    if ($namedDocuments.Count -ne 1 -or (Get-Content -LiteralPath (Join-Path $outputRoot $namedDocuments[0].path) -Raw).Trim() -ne 'declared terms') { throw 'arbitrarily named declared license was not copied' }

    $collisionPath = Write-Nuspec $rootA 'collision.license/1.0' '<package><metadata><id>Collision.License</id><version>1.0</version><license type="file">legal/LICENSE.txt</license></metadata></package>'
    New-Item -ItemType Directory -Path (Join-Path $collisionPath 'legal') -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $collisionPath 'legal/LICENSE.txt') -Value 'nested declared license' -Encoding utf8
    Set-Content -LiteralPath (Join-Path $collisionPath 'LICENSE.txt') -Value 'root supplemental license' -Encoding utf8
    $collisionMetadata = Resolve-NuGetLicenseMetadata $assets 'Collision.License/1.0' ([pscustomobject]@{ type = 'package'; path = 'collision.license/1.0' })
    $collisionDocuments = Copy-ReleasePackageLicenseDocuments -PackageId 'Collision.License' -Version '1.0' -LicenseMetadata $collisionMetadata -DestinationRoot $outputRoot -SpdxDirectory $spdxRoot
    if ($collisionDocuments.Count -ne 2 -or @($collisionDocuments.path | Select-Object -Unique).Count -ne 2) { throw 'same-name documents within a package collided' }
    $collisionTexts = @()
    foreach ($document in $collisionDocuments) {
        $target = Join-Path $outputRoot $document.path
        if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant() -ne $document.sha256) { throw 'collected license document hash differs from final file' }
        $collisionTexts += (Get-Content -LiteralPath $target -Raw).Trim()
    }
    if ('nested declared license' -notin $collisionTexts -or 'root supplemental license' -notin $collisionTexts) { throw 'one of the same-name license documents was lost' }

    if ($IsLinux) {
        $caseCollisionPath = Write-Nuspec $rootA 'case.collision/1.0' '<package><metadata><id>Case.Collision</id><version>1.0</version><license type="file">LICENSE.txt</license></metadata></package>'
        Set-Content -LiteralPath (Join-Path $caseCollisionPath 'LICENSE.txt') -Value 'uppercase license fixture' -Encoding utf8
        Set-Content -LiteralPath (Join-Path $caseCollisionPath 'license.txt') -Value 'lowercase notice fixture' -Encoding utf8
        $caseCollisionMetadata = Resolve-NuGetLicenseMetadata $assets 'Case.Collision/1.0' ([pscustomobject]@{ type = 'package'; path = 'case.collision/1.0' })
        $caseCollisionDocuments = Copy-ReleasePackageLicenseDocuments -PackageId 'Case.Collision' -Version '1.0' -LicenseMetadata $caseCollisionMetadata -DestinationRoot $outputRoot -SpdxDirectory $spdxRoot
        $caseCollisionTexts = @($caseCollisionDocuments | ForEach-Object { (Get-Content -LiteralPath (Join-Path $outputRoot $_.path) -Raw).Trim() })
        if ($caseCollisionDocuments.Count -ne 2 -or @($caseCollisionDocuments.path | ForEach-Object { [IO.Path]::GetFileName($_) } | Select-Object -Unique).Count -ne 2) { throw 'case-only license document names collided in Windows package output' }
        if ('uppercase license fixture' -notin $caseCollisionTexts -or 'lowercase notice fixture' -notin $caseCollisionTexts) { throw 'case-only source documents did not both survive collection' }
    }

    $firstPackage = Write-Nuspec $rootA 'duplicate.one/1.0' '<package><metadata><id>Duplicate.One</id><version>1.0</version><license type="file">LICENSE</license></metadata></package>'
    $secondPackage = Write-Nuspec $rootB 'duplicate.two/1.0' '<package><metadata><id>Duplicate.Two</id><version>1.0</version><license type="file">LICENSE</license></metadata></package>'
    Set-Content -LiteralPath (Join-Path $firstPackage 'LICENSE') -Value 'license one' -Encoding utf8
    Set-Content -LiteralPath (Join-Path $secondPackage 'LICENSE') -Value 'license two' -Encoding utf8
    $firstMetadata = Resolve-NuGetLicenseMetadata $assets 'Duplicate.One/1.0' ([pscustomobject]@{ type = 'package'; path = 'duplicate.one/1.0' })
    $secondMetadata = Resolve-NuGetLicenseMetadata $assets 'Duplicate.Two/1.0' ([pscustomobject]@{ type = 'package'; path = 'duplicate.two/1.0' })
    $firstDocuments = Copy-ReleasePackageLicenseDocuments -PackageId 'Duplicate.One' -Version '1.0' -LicenseMetadata $firstMetadata -DestinationRoot $outputRoot -SpdxDirectory $spdxRoot
    $secondDocuments = Copy-ReleasePackageLicenseDocuments -PackageId 'Duplicate.Two' -Version '1.0' -LicenseMetadata $secondMetadata -DestinationRoot $outputRoot -SpdxDirectory $spdxRoot
    if ($firstDocuments[0].path -eq $secondDocuments[0].path -or (Get-Content (Join-Path $outputRoot $firstDocuments[0].path) -Raw) -notmatch 'license one' -or (Get-Content (Join-Path $outputRoot $secondDocuments[0].path) -Raw) -notmatch 'license two') { throw 'same-name license files collided across packages' }
    $unsafeMetadata = [pscustomobject]@{ licenseType = 'file'; licenseFileExists = $true; licenseSourcePath = (Join-Path $tempRoot 'outside.txt'); packageDirectory = $firstPackage; resolutionReason = 'fixture' }
    Set-Content -LiteralPath $unsafeMetadata.licenseSourcePath -Value 'outside package' -Encoding utf8
    $unsafeRejected = $false
    try { [void](Copy-ReleasePackageLicenseDocuments -PackageId 'Unsafe' -Version '1.0' -LicenseMetadata $unsafeMetadata -DestinationRoot $outputRoot -SpdxDirectory $spdxRoot) } catch { $unsafeRejected = $true }
    if (-not $unsafeRejected) { throw 'license source outside the package directory was accepted' }

    'Release license metadata fixtures passed.'
}
finally {
    $env:NUGET_PACKAGES = $previousNuGetPackages
    Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
}
