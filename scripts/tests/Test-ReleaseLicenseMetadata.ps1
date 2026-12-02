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

    'Release license metadata fixtures passed.'
}
finally {
    $env:NUGET_PACKAGES = $previousNuGetPackages
    Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
}
