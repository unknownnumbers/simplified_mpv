#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$DependencyCache,
    [string]$Revision = 'HEAD'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$git = (Get-Command git -CommandType Application).Source
$commit = & $git -C $PSScriptRoot rev-parse --verify --end-of-options "$Revision^{commit}"
if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[0-9a-f]{40}$') { throw 'A valid Git commit is required.' }
$out = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $out) { throw 'Choose a fresh output directory.' }
$build = Join-Path ([IO.Path]::GetTempPath()) ('simplified-mpv-build-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($build) | Out-Null
try {
    $sourceZip = Join-Path $build 'source.zip'
    & $git -C $PSScriptRoot archive --format=zip "--output=$sourceZip" $commit
    if ($LASTEXITCODE -ne 0) { throw 'Git archive failed.' }
    $source = Join-Path $build 'source'
    [IO.Compression.ZipFile]::ExtractToDirectory($sourceZip, $source)
    $package = New-Item -ItemType Directory -Path (Join-Path $build 'package')
    $files = @('Install.ps1', 'dependencies.json', 'README.md', 'README.zh-TC.md',
        'README.zh-SC.md', 'CHANGELOG.md', 'THIRD-PARTY.md', 'licenses', 'payload')
    foreach ($file in $files) { Copy-Item -LiteralPath (Join-Path $source $file) -Destination $package.FullName -Recurse }
    $deps = New-Item -ItemType Directory -Path (Join-Path $package.FullName 'dependencies')
    $dependencies = Get-Content -LiteralPath (Join-Path $source 'dependencies.json') -Raw | ConvertFrom-Json
    foreach ($dep in $dependencies) {
        $name = [IO.Path]::GetFileName(([uri]$dep.url).AbsolutePath)
        $file = Join-Path $DependencyCache $name
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $dep.sha256) {
            throw "Checksum mismatch for offline dependency $name."
        }
        Copy-Item -LiteralPath $file -Destination $deps.FullName
    }
    $helpers = Join-Path $package.FullName 'payload/portable_config/helpers'
    $exe = Join-Path $helpers 'PlaylistPanel.exe'
    $manifest = Join-Path $helpers 'PlaylistPanel.manifest'
    $csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    $inputs = @(Get-ChildItem -LiteralPath (Join-Path $source 'src/PlaylistPanel') -Filter 'PlaylistPanel*.cs' -File |
        Sort-Object Name | Select-Object -ExpandProperty FullName)
    $options = @('/nologo', '/optimize+', '/debug-', '/warnaserror+', '/platform:x64', '/target:winexe',
        '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Web.Extensions.dll',
        "/win32manifest:$manifest", "/out:$exe")
    & $csc @options @inputs
    if ($LASTEXITCODE -ne 0) { throw 'PlaylistPanel compilation failed.' }
    Set-Content -LiteralPath (Join-Path $package.FullName 'source-commit.txt') -Value $commit -Encoding ASCII
    $runtimeZip = Join-Path $build 'windows-x64.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($package.FullName, $runtimeZip)
    [IO.Directory]::CreateDirectory($out) | Out-Null
    Copy-Item -LiteralPath $runtimeZip -Destination (Join-Path $out 'simplified_mpv-windows-x64.zip')
    Copy-Item -LiteralPath $sourceZip -Destination (Join-Path $out 'simplified_mpv-source.zip')
    $hashes = foreach ($file in Get-ChildItem -LiteralPath $out -Filter '*.zip' -File) {
        '{0}  {1}' -f (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $file.Name
    }
    $hashes | Set-Content -LiteralPath (Join-Path $out 'SHA256SUMS.txt') -Encoding ASCII
}
finally {
    [IO.Directory]::Delete($build, $true)
}
