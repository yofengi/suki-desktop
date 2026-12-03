param([switch]$FullClient)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$base = [IO.Path]::GetFullPath((Join-Path $project '.build'))
$lab = Join-Path $base ('update-test-' + [guid]::NewGuid().ToString('N'))
$profileDir = Join-Path $lab ('profile-' + [guid]::NewGuid().ToString('N'))
$updates = if ($FullClient) { Join-Path $profileDir 'updates' } else { Join-Path $lab '更新 cache' }
$install = Join-Path $lab '便携 client'
$outside = Join-Path $lab 'outside'
$source = Join-Path $lab 'new'
$zipPath = Join-Path $updates 'package.zip'
$errorFile = Join-Path $updates 'install-error.txt'
$marker = Join-Path $lab 'restarted.txt'
$csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$previousMarker = $env:HEARTHROOM_INSTALL_TEST_MARKER
$env:HEARTHROOM_INSTALL_TEST_MARKER = $marker
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Assert($condition, $message) { if (!$condition) { throw $message } }
function Write-Text($file, $content) { [IO.File]::WriteAllText($file, $content) }
function Compile($target, $out, $code) {
    $cs = Join-Path $lab 'stub.cs'
    Write-Text $cs $code
    & $csc /nologo /langversion:5 "/target:$target" "/out:$out" $cs
    Assert ($LASTEXITCODE -eq 0) "Could not compile $out"
}
function Make-Release($dir, $version) {
    Compile library (Join-Path $dir 'Hearthroom.dll') "[assembly:System.Reflection.AssemblyFileVersion(`"$version.0`")] public class Payload {}"
    Compile winexe (Join-Path $dir 'Hearthroom.exe') @"
using System;
using System.IO;
using System.Threading;
class App {
    static void Main(string[] args) {
        if (args.Length != 0) { Thread.Sleep(2000); return; }
        File.WriteAllText(Environment.GetEnvironmentVariable("HEARTHROOM_INSTALL_TEST_MARKER"), "$version");
    }
}
"@
    Copy-Item -LiteralPath (Join-Path $updates 'worker.exe') -Destination (Join-Path $dir 'Hearthroom.Updater.exe')
    Write-Text (Join-Path $dir 'ZZ-last.txt') $version
    if ($version -eq '1.0.0') { Write-Text (Join-Path $dir 'obsolete.txt') 'old' }
    else {
        [void][IO.Directory]::CreateDirectory((Join-Path $dir 'nested'))
        Write-Text (Join-Path $dir 'nested/new.txt') 'new'
    }
    $files = Get-ChildItem -LiteralPath $dir -Recurse -File | ForEach-Object { $_.FullName.Substring($dir.Length + 1) }
    [IO.File]::WriteAllLines((Join-Path $dir 'update-files.txt'), [string[]]$files)
}
function Package($extra = '') {
    if (Test-Path -LiteralPath $zipPath) { [IO.File]::Delete($zipPath) }
    $zip = [IO.Compression.ZipFile]::Open($zipPath, 'Create')
    try {
        foreach ($file in (Get-ChildItem -LiteralPath $source -Recurse -File)) {
            $rel = $file.FullName.Substring($source.Length + 1).Replace('\','/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, "绮梦社/$rel")
        }
        if ($extra) { [void]$zip.CreateEntry($extra) }
    } finally { $zip.Dispose() }
    (Get-FileHash -Algorithm SHA256 -LiteralPath $zipPath).Hash
}
function Run-Update($hash, $version, $success, [switch]$ParentWait) {
    [IO.File]::Delete($marker)
    [IO.File]::Delete($errorFile)
    $parentId = [int]::MaxValue
    if ($ParentWait) {
        $parent = Start-Process -FilePath (Join-Path $install 'Hearthroom.exe') -ArgumentList 'hold' -PassThru -WindowStyle Hidden
        $parentId = $parent.Id
    }
    $worker = Start-Process -FilePath (Join-Path $updates 'worker.exe') -ArgumentList @("`"$install`"", $parentId, $version, $hash) -PassThru -WindowStyle Hidden
    if ($ParentWait) {
        Start-Sleep -Milliseconds 300
        Assert (!$worker.HasExited -and !$parent.HasExited) 'Worker did not wait for parent'
        Assert (([IO.File]::ReadAllText((Join-Path $install 'ZZ-last.txt'))) -eq '1.0.0') 'Installation changed before parent exited'
        $parent.WaitForExit()
    }
    Assert ($worker.WaitForExit(20000)) 'Worker timed out'
    $errorText = if ([IO.File]::Exists($errorFile)) { [IO.File]::ReadAllText($errorFile) } else { '' }
    Assert (($worker.ExitCode -eq 0) -eq $success) "Worker exit $($worker.ExitCode). $errorText"
    Assert (([bool]$errorText) -ne $success) 'Unexpected error-report state'
    $deadline = [datetime]::UtcNow.AddSeconds(8)
    while (![IO.File]::Exists($marker) -and [datetime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 25 }
    $expected = if ($success) { '1.1.0' } else { '1.0.0' }
    Assert (([IO.File]::ReadAllText($marker)) -eq $expected) "Did not restart $expected"
    Assert (([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $install 'Hearthroom.dll')).FileVersion) -eq "$expected.0") 'Wrong installed DLL version'
    Assert (([IO.File]::ReadAllText((Join-Path $install 'my notes.txt'))) -eq 'personal') 'User file changed'
    Assert (!(Get-ChildItem -LiteralPath $install -Force -Filter '.hearthroom-update-*')) 'Temporary transaction directory remains'
    if (!$success) { Assert ([IO.File]::Exists((Join-Path $install 'obsolete.txt'))) 'Retired file not restored' }
}

function Test-FullClient {
    $published = Join-Path $base '测试版'
    $files = @([IO.File]::ReadAllLines((Join-Path $published 'update-files.txt'))) + 'update-files.txt'
    $expected = @{}
    $versionFile = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $published 'Hearthroom.dll'))
    $version = "$($versionFile.FileMajorPart).$($versionFile.FileMinorPart).$($versionFile.FileBuildPart)"
    Copy-Item -LiteralPath (Join-Path $published 'Hearthroom.Updater.exe') -Destination (Join-Path $updates 'worker.exe')
    Make-Release $install '1.0.0'
    Write-Text (Join-Path $install 'my notes.txt') 'personal'
    $zip = [IO.Compression.ZipFile]::Open($zipPath, 'Create')
    try {
        foreach ($file in $files) {
            $path = Join-Path $published $file
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $path, "绮梦社/$file")
            $expected[$file] = (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash
        }
    } finally { $zip.Dispose() }
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zipPath).Hash
    $size = ([IO.FileInfo]$zipPath).Length
    Write-Text (Join-Path $updates 'ready.json') (@{ Tag = "v$version"; Hash = $hash; Size = $size; Notes = 'full package smoke' } | ConvertTo-Json)
    $vars = @{}
    foreach ($key in 'HEARTHROOM_SMOKE_PROFILE','HEARTHROOM_SMOKE_RESTART','HEARTHROOM_SMOKE_RESULT') { $vars[$key] = [Environment]::GetEnvironmentVariable($key) }
    try {
        $env:HEARTHROOM_SMOKE_PROFILE = $profileDir
        $env:HEARTHROOM_SMOKE_RESTART = 'update-service'
        $env:HEARTHROOM_SMOKE_RESULT = Join-Path $lab 'service.txt'
        $parent = Start-Process -FilePath (Join-Path $install 'Hearthroom.exe') -ArgumentList 'hold' -PassThru -WindowStyle Hidden
        $worker = Start-Process -FilePath (Join-Path $updates 'worker.exe') -ArgumentList @("`"$install`"", $parent.Id, $version, $hash) -PassThru -WindowStyle Hidden
        Assert ($worker.WaitForExit(120000)) 'Full install timed out'
        if ($worker.ExitCode -ne 0) {
            $message = if ([IO.File]::Exists($errorFile)) { [IO.File]::ReadAllText($errorFile) }
            throw "Full installer exited $($worker.ExitCode) $message"
        }
        $app = Join-Path $install 'Hearthroom.exe'
        $running = @(Get-Process -Name Hearthroom -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $app })
        Assert ($running.Length -eq 1) 'Could not find the WinUI app relaunched from the target'
        [void]$running[0].Handle
        Assert (([Diagnostics.FileVersionInfo]::GetVersionInfo($app)).FileVersion -eq "$version.0") 'Wrong relaunched host version'
        foreach ($file in $files) {
            Assert ((Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $install $file)).Hash -eq $expected[$file]) "Changed payload: $file"
        }
        Assert (([IO.File]::ReadAllText((Join-Path $install 'my notes.txt'))) -eq 'personal') 'Personal marker lost'
        Assert (@(Get-ChildItem -LiteralPath $install -Recurse -File).Length -eq ($files.Length + 1)) 'Unexpected file survived install'
        Assert (!(Get-ChildItem -LiteralPath $install -Force -Filter '.hearthroom-update-*')) 'Transaction staging remains'
        "PASS full package installed WinUI $version and relaunched that host, $($files.Length) file hashes matched, $size ZIP bytes, personal marker intact"
        Assert ($running[0].WaitForExit(165000)) 'Relaunched WinUI app timed out'
        Assert ([IO.File]::Exists($env:HEARTHROOM_SMOKE_RESULT)) "Relaunched WinUI exited $($running[0].ExitCode) before producing a result"
        $log = Get-Content -LiteralPath $env:HEARTHROOM_SMOKE_RESULT
        $log
        Assert ($running[0].ExitCode -eq 0 -and $log[-1] -eq 'COMPLETE') 'Relaunched WinUI app did not finish its smoke'
        Assert (!(Get-ChildItem -LiteralPath $updates -Force)) 'Update cache or worker remains'
        'PASS relaunched app smoke and empty main update cache including worker'
    } finally { foreach ($key in $vars.Keys) { [Environment]::SetEnvironmentVariable($key, $vars[$key]) } }
}

try {
    foreach ($dir in @($updates, $install, $source, $outside)) { [void][IO.Directory]::CreateDirectory($dir) }
    if ($FullClient) { Test-FullClient; return }
    $workerSource = Join-Path $project 'installer/Worker.cs'
    Assert ([IO.File]::Exists($workerSource)) 'Expected a standalone update worker source'
    & $csc /nologo /langversion:5 /target:winexe "/out:$(Join-Path $updates 'worker.exe')" /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll $workerSource
    Assert ($LASTEXITCODE -eq 0) 'Worker did not compile'
    Make-Release $install '1.0.0'
    Make-Release $source '1.1.0'
    Write-Text (Join-Path $install 'my notes.txt') 'personal'
    $hash = Package
    Run-Update ('1' * 64) '1.1.0' $false
    'PASS hash mismatch restarts old app'
    $hash = Package
    Run-Update $hash '1.2.0' $false
    'PASS DLL version mismatch'
    $hash = Package '绮梦社/../escape.txt'
    Run-Update $hash '1.1.0' $false
    Assert (![IO.File]::Exists((Join-Path $lab 'escape.txt'))) 'Archive escaped the target'
    'PASS unsafe archive path'
    $hash = Package
    [void][IO.Directory]::CreateDirectory((Join-Path $install 'nested'))
    Write-Text (Join-Path $install 'nested/new.txt') 'private collision'
    Run-Update $hash '1.1.0' $false
    Assert (([IO.File]::ReadAllText((Join-Path $install 'nested/new.txt'))) -eq 'private collision') 'Collision overwrote user file'
    [IO.File]::Delete((Join-Path $install 'nested/new.txt'))
    [IO.Directory]::Delete((Join-Path $install 'nested'))
    'PASS unmanaged collision'
    $link = Join-Path $install 'nested'
    [void](New-Item -ItemType Junction -Path $link -Target $outside)
    try {
        $hash = Package
        Run-Update $hash '1.1.0' $false
        Assert (!(Get-ChildItem -LiteralPath $outside -Force)) 'Update followed a junction'
    } finally { [IO.Directory]::Delete($link) }
    'PASS junction containment'
    $hash = Package
    $locked = [IO.File]::Open((Join-Path $install 'ZZ-last.txt'), 'Open', 'Read', 'None')
    try { Run-Update $hash '1.1.0' $false } finally { $locked.Dispose() }
    Assert (![IO.Directory]::Exists((Join-Path $install 'nested'))) 'New files were not rolled back'
    'PASS locked file rolls back replacements and deletions'
    $hash = Package
    Run-Update $hash '1.1.0' $true -ParentWait
    Assert (![IO.File]::Exists((Join-Path $install 'obsolete.txt'))) 'Retired file remains'
    Assert (([IO.File]::ReadAllText((Join-Path $install 'nested/new.txt'))) -eq 'new') 'New file missing'
    Assert (![IO.File]::Exists($zipPath)) 'Installed package was not cleaned'
    'PASS parent wait, install, restart, cleanup and user data preservation'
} finally {
    $env:HEARTHROOM_INSTALL_TEST_MARKER = $previousMarker
    $resolved = [IO.Path]::GetFullPath($lab)
    if ((Split-Path -Parent $resolved) -eq $base -and (Split-Path -Leaf $resolved) -match '^update-test-[a-f0-9]{32}$' -and [IO.Directory]::Exists($resolved)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
