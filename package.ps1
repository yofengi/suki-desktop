#requires -Version 7.0
param([switch]$SkipBuild, [switch]$WithInstaller, [string]$SourceDirectory, [string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$project = [xml](Get-Content -LiteralPath "$PSScriptRoot/src/SukiDesktop/suki-desktop.csproj" -Raw)
$version = $project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$out = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory, $PSScriptRoot) } else { Join-Path $PSScriptRoot "release/v$version" }
$source = if ($SourceDirectory) { [IO.Path]::GetFullPath($SourceDirectory, $PSScriptRoot) } else { Join-Path $out '绮梦社' }
if (!$SkipBuild) {
    & (Join-Path $PSScriptRoot 'build.ps1') -OutputDirectory $source
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}
[void][IO.Directory]::CreateDirectory($out)
$manifest = 'app/update-files.txt'
$files = @([IO.File]::ReadAllLines((Join-Path $source $manifest))) + $manifest
$clean = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($name in $files) {
    if (($name -cne 'suki-desktop.exe' -and !$name.StartsWith('app/')) -or $name -match '(^/|/$|//|[:\\]|(^|/)\.{1,2}(/|$)|^app/uninstall/)') { throw "无效发行路径 $name" }
    $clean.Add($name, (Join-Path $source $name))
}
foreach ($required in 'suki-desktop.exe','app/suki-desktop.exe','app/suki-desktop.dll','app/suki-desktop.Updater.exe','app/licenses/Hearthroom-assets-LICENSE.txt') {
    if (!$clean.ContainsKey($required)) { throw "缺少发行文件 $required" }
}
function Write-Package($name, $entries) {
    $tempZip = Join-Path $out ('package-' + [guid]::NewGuid().ToString('N') + '.tmp')
    $target = Join-Path $out $name
    try {
        $zip = [IO.Compression.ZipFile]::Open($tempZip, 'Create')
        try {
            foreach ($entry in $entries.GetEnumerator()) {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $entry.Value, ('绮梦社/' + $entry.Key), 'Optimal')
            }
        } finally { $zip.Dispose() }
        $zip = [IO.Compression.ZipFile]::OpenRead($tempZip)
        try {
            if ($zip.Entries.Count -ne $entries.Count) { throw "归档文件数不符 $name" }
            foreach ($entry in $entries.GetEnumerator()) {
                $stream = $zip.GetEntry('绮梦社/' + $entry.Key).Open()
                try { $hash = (Get-FileHash -InputStream $stream).Hash } finally { $stream.Dispose() }
                if ($hash -ne (Get-FileHash -LiteralPath $entry.Value).Hash) { throw "归档内容不符 $($entry.Key)" }
            }
        } finally { $zip.Dispose() }
        [IO.File]::Move($tempZip, $target, $true)
        Get-FileHash -LiteralPath $target
    } finally { if (Test-Path -LiteralPath $tempZip) { Remove-Item -LiteralPath $tempZip -Force } }
}
Write-Package 'suki-desktop-win-x64.zip' $clean

$stage = (New-Item -ItemType Directory -Force (Join-Path $PSScriptRoot '.build')).FullName
$temp = (New-Item -ItemType Directory (Join-Path $stage ('legacy-' + [guid]::NewGuid().ToString('N')))).FullName
try {
    $legacy = [Collections.Generic.Dictionary[string,string]]::new($clean, [StringComparer]::OrdinalIgnoreCase)
    $worker = $clean['app/suki-desktop.Updater.exe']
    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($worker))
    $stream = $assembly.GetManifestResourceStream('Hearthroom.LegacyLauncher.exe')
    if (!$stream) { throw '更新器缺少旧版迁移入口' }
    $shim = Join-Path $temp 'Hearthroom.exe'
    $file = [IO.File]::Create($shim)
    try { $stream.CopyTo($file) } finally { $file.Dispose(); $stream.Dispose() }
    $legacy.Add('Hearthroom.exe', $shim)
    $legacy.Add('Hearthroom.dll', $clean['app/suki-desktop.dll'])
    $legacy.Add('Hearthroom.Updater.exe', $worker)
    $oldManifest = Join-Path $temp 'update-files.txt'
    [IO.File]::WriteAllLines($oldManifest, [string[]]($legacy.Keys | Sort-Object -CaseSensitive))
    $legacy.Add('update-files.txt', $oldManifest)
    Write-Package 'Hearthroom-win-x64.zip' $legacy
} finally {
    $resolved = (Resolve-Path -LiteralPath $temp).Path
    if ([IO.Path]::GetDirectoryName($resolved) -eq $stage -and [IO.Path]::GetFileName($resolved) -match '^legacy-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
if ($WithInstaller) {
    & (Join-Path $PSScriptRoot 'installer/setup/build.ps1') -SourceDirectory $source -OutputDirectory $out
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}
