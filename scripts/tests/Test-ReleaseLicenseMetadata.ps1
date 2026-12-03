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
    New-Item -ItemType Directory -Path $spdxRoot -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $spdxRoot 'MIT.txt') -Value 'synthetic SPDX MIT' -Encoding utf8
    Set-Content -LiteralPath (Join-Path $spdxRoot 'Apache-2.0.txt') -Value 'synthetic SPDX Apache' -Encoding utf8
    $expressionMetadata = $actual['Widgets.A/1.2.3']
    $expressionMetadata | Add-Member -NotePropertyName packageDirectory -NotePropertyValue $expressionPath -Force
    $expressionDocuments = Copy-ReleasePackageLicenseDocuments -PackageId 'Widgets.A' -Version '1.2.3' -LicenseMetadata $expressionMetadata -DestinationRoot $outputRoot -SpdxDirectory $spdxRoot
    if ($expressionDocuments.Count -ne 2 -or @($expressionDocuments | Where-Object { -not (Test-Path -LiteralPath (Join-Path $outputRoot $_.path) -PathType Leaf) }).Count -ne 0) { throw 'SPDX license texts were not copied into the package-specific directory' }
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
