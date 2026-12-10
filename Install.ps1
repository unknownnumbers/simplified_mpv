#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [string]$DependencyCache = (Join-Path $PSScriptRoot 'dependencies')
)

$ErrorActionPreference = 'Stop'
if (-not [Environment]::Is64BitOperatingSystem) { throw 'Windows x64 is required.' }
$destinationPath = [IO.Path]::GetFullPath($Destination)
$payloadPath = Join-Path $PSScriptRoot 'payload'
if (-not (Test-Path -LiteralPath (Join-Path $payloadPath 'portable_config/helpers/PlaylistPanel.exe'))) {
    throw 'Use the Windows settings package, or run Build.ps1 from a source checkout first.'
}
if ($destinationPath.TrimEnd('\') -eq [IO.Path]::GetPathRoot($destinationPath).TrimEnd('\')) {
    throw 'Choose a dedicated installation folder.'
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$dependencies = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'dependencies.json') -Raw | ConvertFrom-Json
$work = Join-Path ([IO.Path]::GetTempPath()) ('simplified-mpv-' + [Guid]::NewGuid().ToString('N'))
$image = Join-Path $work 'image'
$downloads = Join-Path $work 'downloads'
New-Item -ItemType Directory -Path $image, $downloads | Out-Null

function Copy-ReleaseFile($Source, $Target) {
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Target)) | Out-Null
    [IO.File]::Copy($Source, $Target, $true)
}

function Expand-UpstreamAsset($Dependency, $AssetPath) {
    $zip = [IO.Compression.ZipFile]::OpenRead($AssetPath)
    try {
        if ($Dependency.member) {
            $entry = $zip.GetEntry($Dependency.member)
            if ($null -eq $entry) { throw "Missing archive entry $($Dependency.member)." }
            $target = Join-Path $image $Dependency.target
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $false)
            return
        }
        $root = $image
        if ($Dependency.target) { $root = Join-Path $root $Dependency.target }
        $root = [IO.Path]::GetFullPath($root).TrimEnd('\') + '\'
        foreach ($entry in $zip.Entries) {
            if (-not $entry.Name) { continue }
            if ($Dependency.name -eq 'uosc' -and $entry.FullName -like 'scripts/uosc/bin/*' -and
                $entry.Name -ne 'ziggy-windows.exe') { continue }
            $target = [IO.Path]::GetFullPath([IO.Path]::Combine($root, $entry.FullName))
            if (-not $target.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) {
                throw "Invalid archive path $($entry.FullName)."
            }
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $false)
        }
    }
    finally { $zip.Dispose() }
}

function Assert-NoLinks($Path) {
    $item = Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
    while ($Path) {
        if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Installation path contains a link or junction. Choose another folder. $Path"
        }
        $Path = [IO.Path]::GetDirectoryName($Path)
        if ($Path) { $item = Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue }
    }
}

try {
    foreach ($dep in $dependencies) {
        $asset = [IO.Path]::GetFileName(([uri]$dep.url).AbsolutePath)
        $file = Join-Path $downloads $asset
        $cached = Join-Path $DependencyCache $asset
        if (-not (Test-Path -LiteralPath $cached -PathType Leaf)) { throw "Missing offline dependency $asset." }
        Copy-ReleaseFile $cached $file
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $dep.sha256) {
            throw "Checksum mismatch for $asset."
        }
        if ($asset.EndsWith('.zip')) { Expand-UpstreamAsset $dep $file }
        else { Copy-ReleaseFile $file (Join-Path $image $dep.target) }
    }
    foreach ($file in Get-ChildItem -LiteralPath $payloadPath -Force -Recurse -File) {
        $relative = $file.FullName.Substring($payloadPath.Length + 1)
        Copy-ReleaseFile $file.FullName (Join-Path $image $relative)
    }

    $receiptPath = Join-Path $destinationPath '.simplified-mpv-install.json'
    Assert-NoLinks $receiptPath
    $previous = @{}
    if (Test-Path -LiteralPath $receiptPath) {
        $receipt = Get-Content -LiteralPath $receiptPath -Raw | ConvertFrom-Json
        if ($receipt.schema -ne 1 -or $null -eq $receipt.files) { throw 'Unrecognized install receipt.' }
        foreach ($entry in $receipt.files.PSObject.Properties) { $previous[$entry.Name] = $entry.Value }
    }
    $next = [ordered]@{}
    $changes = @(
        foreach ($file in Get-ChildItem -LiteralPath $image -Force -Recurse -File) {
            $relative = $file.FullName.Substring($image.Length + 1).Replace('\', '/')
            $target = Join-Path $destinationPath $relative
            Assert-NoLinks $target
            $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
            $next[$relative] = $hash
            $exists = Test-Path -LiteralPath $target -PathType Leaf
            if ($exists) {
                $current = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
                if ($current -eq $hash) { continue }
                if ($current -ne $previous[$relative]) {
                    if ($relative -match '^portable_config/(?:[^/]+\.conf|script-opts/[^/]+\.conf)$') {
                        Write-Host "Kept customized setting $relative"
                        if ($previous.ContainsKey($relative)) { $next[$relative] = $previous[$relative] }
                        else { $next.Remove($relative) }
                        continue
                    }
                    throw "Cannot replace an unrecognized file. Use a fresh folder or restore the managed file first. $relative"
                }
            }
            elseif (Test-Path -LiteralPath $target) { throw "A directory occupies $relative." }
            [pscustomobject]@{ Target = $target; Source = $file.FullName; Existing = $exists }
        }
    )
    $receiptSource = Join-Path $work 'receipt.json'
    @{ schema = 1; files = $next } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $receiptSource -Encoding UTF8
    $changes += [pscustomobject]@{ Target = $receiptPath; Source = $receiptSource;
        Existing = (Test-Path -LiteralPath $receiptPath -PathType Leaf) }

    $applied = New-Object 'System.Collections.Generic.List[object]'
    try {
        foreach ($change in $changes) {
            $backup = Join-Path $work ('original-' + $applied.Count)
            if ($change.Existing) { Copy-ReleaseFile $change.Target $backup }
            $pending = $change.Target + '.incoming-' + [Guid]::NewGuid().ToString('N')
            try {
                Copy-ReleaseFile $change.Source $pending
                if ($change.Existing) { [IO.File]::Replace($pending, $change.Target, [NullString]::Value) }
                else { [IO.File]::Move($pending, $change.Target) }
            }
            finally { [IO.File]::Delete($pending) }
            $applied.Add([pscustomobject]@{ Change = $change; Backup = $backup })
        }
    }
    catch {
        for ($i = $applied.Count - 1; $i -ge 0; --$i) {
            $entry = $applied[$i]
            if ($entry.Change.Existing) { Copy-ReleaseFile $entry.Backup $entry.Change.Target }
            else { [IO.File]::Delete($entry.Change.Target) }
        }
        throw
    }
    Write-Host "Ready. Open $(Join-Path $destinationPath 'mpv.exe')."
}
finally {
    [IO.Directory]::Delete($work, $true)
}
