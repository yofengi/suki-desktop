#requires -Version 7.0
param([switch]$SkipBuild, [string]$SourceDirectory = 'release/绮梦社')
$ErrorActionPreference = 'Stop'
if (!$SkipBuild) {
    & (Join-Path $PSScriptRoot 'build.ps1') -OutputDirectory $SourceDirectory
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}

$release = Join-Path $PSScriptRoot 'release'
$folder = '绮梦社'
$source = [IO.Path]::GetFullPath($SourceDirectory, $PSScriptRoot)
$asset = Join-Path $release 'Hearthroom-win-x64.zip'
$manifest = 'update-files.txt'
$files = @([IO.File]::ReadAllLines((Join-Path $source $manifest))) + $manifest
foreach ($required in 'Hearthroom.exe','Hearthroom.dll','Hearthroom.Updater.exe','licenses/Hearthroom-assets-LICENSE.txt') {
    if ($required -cnotin $files) { throw "发行清单缺少 $required" }
}
$expected = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($name in $files) {
    if ($name -match '(^/|/$|//|[:\\]|(^|/)\.{1,2}(/|$))' -or !$name -or !$expected.Add("$folder/$name")) {
        throw "发行清单含有无效或重复路径 $name"
    }
}

$tempZip = Join-Path $release ('package-' + [guid]::NewGuid().ToString('N') + '.tmp')
try {
    $zip = [IO.Compression.ZipFile]::Open($tempZip, 'Create')
    try {
        foreach ($name in $files) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $source $name), "$folder/$name", 'Optimal')
        }
    } finally { $zip.Dispose() }

    $zip = [IO.Compression.ZipFile]::OpenRead($tempZip)
    try {
        if ($zip.Entries.Count -ne $files.Count) { throw '归档与发行清单的文件数不同' }
        foreach ($name in $files) {
            $entry = $zip.GetEntry("$folder/$name")
            if (!$entry) { throw "归档缺少 $name" }
            $stream = $entry.Open()
            try { $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
            finally { $stream.Dispose() }
            if ($hash -ne (Get-FileHash -LiteralPath (Join-Path $source $name) -Algorithm SHA256).Hash) {
                throw "归档文件校验失败 $name"
            }
        }
    } finally { $zip.Dispose() }
    [IO.File]::Move($tempZip, $asset, $true)
    Get-FileHash -LiteralPath $asset -Algorithm SHA256
} finally {
    if (Test-Path -LiteralPath $tempZip) { Remove-Item -LiteralPath $tempZip -Force }
}
