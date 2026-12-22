#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$DependencyCache,
    [string]$Revision = 'HEAD'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$git = (Get-Command git.exe -CommandType Application | Select-Object -First 1).Source
$commit = & $git -C $PSScriptRoot rev-parse --verify --end-of-options "$Revision^{commit}"
if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[0-9a-f]{40}$') { throw 'A valid Git commit is required.' }
$out = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $out) { throw 'Choose a fresh output directory.' }
$build = Join-Path ([IO.Path]::GetTempPath()) ('simplified-mpv-build-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($build) | Out-Null

function Copy-LockedRuntime($LockPath, $PayloadPath) {
    $runtime = Get-Content -LiteralPath $LockPath -Raw | ConvertFrom-Json
    $tar = (Get-Command tar.exe -CommandType Application | Select-Object -First 1).Source
    $scratch = Join-Path $build 'native'
    foreach ($entry in $runtime.packages.PSObject.Properties) {
        $record = $entry.Value
        $archive = [IO.Path]::GetFullPath((Join-Path $DependencyCache $record.binaryArchive))
        if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $record.binarySha256) {
            throw "Checksum mismatch for $($record.binaryArchive)."
        }
        $stage = Join-Path $scratch $entry.Name
        [IO.Directory]::CreateDirectory($stage) | Out-Null
        $items = @($record.files.PSObject.Properties)
        if ($record.notices) { $items += @($record.notices.PSObject.Properties) }
        $members = @($items | ForEach-Object { $_.Value.sourcePath })
        & $tar -xf $archive -C $stage -- @members
        if ($LASTEXITCODE -ne 0) { throw "Extraction failed for $($record.binaryArchive)." }
        foreach ($item in $items) {
            $inputFile = Join-Path $stage $item.Value.sourcePath
            $target = Join-Path $PayloadPath $item.Name
            if ((Get-FileHash -LiteralPath $inputFile -Algorithm SHA256).Hash -ne $item.Value.sha256) {
                throw "Checksum mismatch for $($item.Name)."
            }
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
            Copy-Item -LiteralPath $inputFile -Destination $target
        }
    }
}

try {
    $sourceZip = Join-Path $build 'source.zip'
    & $git -C $PSScriptRoot archive --format=zip "--output=$sourceZip" $commit
    if ($LASTEXITCODE -ne 0) { throw 'Git archive failed.' }
    $source = Join-Path $build 'source'
    [IO.Compression.ZipFile]::ExtractToDirectory($sourceZip, $source)
    $package = New-Item -ItemType Directory -Path (Join-Path $build 'package')
    $files = @('Install.ps1', 'dependencies.json', 'README.md', 'README.zh-TC.md',
        'README.zh-SC.md', 'CHANGELOG.md', 'THIRD-PARTY.md', 'licenses', 'payload', 'runtime-lock.json',
        'source-lock.json', 'source-notice-lock.json', 'source-corrections')
    foreach ($file in $files) { Copy-Item -LiteralPath (Join-Path $source $file) -Destination $package.FullName -Recurse }
    Copy-LockedRuntime (Join-Path $source 'runtime-lock.json') (Join-Path $package.FullName 'payload')
    $deps = New-Item -ItemType Directory -Path (Join-Path $package.FullName 'dependencies')
    $dependencies = Get-Content -LiteralPath (Join-Path $source 'dependencies.json') -Raw | ConvertFrom-Json
    $installDependencies = @(foreach ($dep in $dependencies) {
        $name = [IO.Path]::GetFileName(([uri]$dep.url).AbsolutePath)
        $file = Join-Path $DependencyCache $name
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $dep.sha256) {
            throw "Checksum mismatch for offline dependency $name."
        }
        if (-not $name.EndsWith('.zip')) {
            Copy-Item -LiteralPath $file -Destination $deps.FullName
            $dep
            continue
        }
        $zip = [IO.Compression.ZipFile]::OpenRead($file)
        $payload = Join-Path $package.FullName 'payload/portable_config'
        try {
            if ($dep.member) {
                $targets = [ordered]@{ 'MediaInfo.dll' = 'helpers/MediaInfo.dll';
                    'Developers/License.html' = 'licenses/MediaInfoLib-License.html' }
                foreach ($member in $targets.Keys) {
                    $entry = $zip.GetEntry($member)
                    if (-not $entry) { throw "Missing archive member $member." }
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $payload $targets[$member]), $false)
                }
            }
            else {
                $base = [IO.Path]::GetFullPath($payload).TrimEnd('\') + '\'
                foreach ($entry in $zip.Entries) {
                    $relative = $entry.FullName
                    if (-not $entry.Name -or $relative -notmatch '^(scripts/uosc/|fonts/)' -or
                        ($relative.StartsWith('scripts/uosc/bin/') -and $entry.Name -ne 'ziggy-windows.exe')) { continue }
                    $target = [IO.Path]::GetFullPath([IO.Path]::Combine($base, $relative))
                    if (-not $target.StartsWith($base, [StringComparison]::OrdinalIgnoreCase)) {
                        throw "Invalid archive path $relative."
                    }
                    if (Test-Path -LiteralPath $target) { continue }
                    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $false)
                }
            }
        }
        finally { $zip.Dispose() }
    })
    ConvertTo-Json -InputObject $installDependencies -Depth 4 |
        Set-Content -LiteralPath (Join-Path $package.FullName 'dependencies.json') -Encoding UTF8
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
    # This Lua extension uses only Windows APIs. No C runtime or DLL entry point is needed.
    $ratioSource = Join-Path $source 'src/WindowRatio.c'
    $ratioModule = Join-Path $helpers 'WindowRatio.dll'
    $cc = (Get-Command gcc.exe -CommandType Application | Select-Object -First 1).Source
    $ccArgs = @('-m64', '-std=c11', '-Os', '-Wall', '-Wextra', '-Werror', '-nostdlib',
        '-shared', '-s', '-Wl,--entry,0', '-o', $ratioModule, $ratioSource, '-luser32', '-lkernel32')
    & $cc @ccArgs
    if ($LASTEXITCODE -ne 0) { throw 'WindowRatio compilation failed.' }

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
