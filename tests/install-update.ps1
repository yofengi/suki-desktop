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
    $app = [IO.Directory]::CreateDirectory((Join-Path $dir 'app')).FullName
    Compile library (Join-Path $app 'suki-desktop.dll') "[assembly:System.Reflection.AssemblyFileVersion(`"$version.0`")] public class Payload {}"
    Compile winexe (Join-Path $dir 'suki-desktop.exe') @"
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
    Compile winexe (Join-Path $app 'suki-desktop.exe') @'
class Host {
    static void Main(string[] args) {
        if (args.Length != 0) { System.Threading.Thread.Sleep(2000); return; }
        System.IO.File.WriteAllText(System.Environment.GetEnvironmentVariable("HEARTHROOM_INSTALL_TEST_MARKER"), "bypassed launcher");
    }
}
'@
    Copy-Item -LiteralPath (Join-Path $lab 'new-worker.exe') -Destination (Join-Path $app 'suki-desktop.Updater.exe')
    Write-Text (Join-Path $app 'ZZ-last.txt') $version
    if ($version -eq '1.2.0') { Write-Text (Join-Path $app 'obsolete.txt') 'old' }
    else {
        [void][IO.Directory]::CreateDirectory((Join-Path $app 'nested'))
        Write-Text (Join-Path $app 'nested/new.txt') 'new'
    }
    $files = Get-ChildItem -LiteralPath $dir -Recurse -File | ForEach-Object { $_.FullName.Substring($dir.Length + 1) }
    [IO.File]::WriteAllLines((Join-Path $app 'update-files.txt'), [string[]]$files)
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
        $parent = Start-Process -FilePath (Join-Path $install 'app/suki-desktop.exe') -ArgumentList 'hold' -PassThru -WindowStyle Hidden
        $parentId = $parent.Id
    }
    $worker = Start-Process -FilePath (Join-Path $updates 'worker.exe') -ArgumentList @("`"$install`"", $parentId, $version, $hash) -PassThru -WindowStyle Hidden
    if ($ParentWait) {
        Start-Sleep -Milliseconds 300
        Assert (!$worker.HasExited -and !$parent.HasExited) 'Worker did not wait for parent'
        Assert (([IO.File]::ReadAllText((Join-Path $install 'app/ZZ-last.txt'))) -eq '1.2.0') 'Installation changed before parent exited'
        $parent.WaitForExit()
    }
    Assert ($worker.WaitForExit(20000)) 'Worker timed out'
    $errorText = if ([IO.File]::Exists($errorFile)) { [IO.File]::ReadAllText($errorFile) } else { '' }
    Assert (($worker.ExitCode -eq 0) -eq $success) "Worker exit $($worker.ExitCode). $errorText"
    Assert (([bool]$errorText) -ne $success) 'Unexpected error-report state'
    $deadline = [datetime]::UtcNow.AddSeconds(8)
    while (![IO.File]::Exists($marker) -and [datetime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 25 }
    $expected = if ($success) { '1.3.0' } else { '1.2.0' }
    Assert (([IO.File]::ReadAllText($marker)) -eq $expected) "Did not restart $expected"
    Assert (([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $install 'app/suki-desktop.dll')).FileVersion) -eq "$expected.0") 'Wrong installed DLL version'
    Assert (([IO.File]::ReadAllText((Join-Path $install 'my notes.txt'))) -eq 'personal') 'User file changed'
    Assert (([IO.File]::ReadAllText((Join-Path $install 'app/uninstall/unins000.dat'))) -eq 'installer-owned') 'Uninstaller data changed'
    Assert (!(Get-ChildItem -LiteralPath $install -Force -Filter '.hearthroom-update-*')) 'Temporary transaction directory remains'
    if (!$success) { Assert ([IO.File]::Exists((Join-Path $install 'app/obsolete.txt'))) 'Retired file not restored' }
}

function Make-CompatibilityPackage($dir, $shim) {
    Copy-Item -LiteralPath $shim -Destination (Join-Path $dir 'Hearthroom.exe')
    Copy-Item -LiteralPath (Join-Path $dir 'app/suki-desktop.dll') -Destination (Join-Path $dir 'Hearthroom.dll')
    Copy-Item -LiteralPath (Join-Path $dir 'app/suki-desktop.Updater.exe') -Destination (Join-Path $dir 'Hearthroom.Updater.exe')
    $files = Get-ChildItem -LiteralPath $dir -Recurse -File | ForEach-Object { [IO.Path]::GetRelativePath($dir,$_.FullName).Replace('\','/') }
    [IO.File]::WriteAllLines((Join-Path $dir 'update-files.txt'), [string[]]$files)
}

function Run-LegacyWorker($hash, $version) {
    $worker = Start-Process -FilePath (Join-Path $updates 'worker.exe') -ArgumentList @("`"$install`"", [int]::MaxValue, $version, $hash) -PassThru -WindowStyle Hidden
    Assert ($worker.WaitForExit(120000)) 'v1.1.0 installer timed out'
    $detail = if ([IO.File]::Exists($errorFile)) { [IO.File]::ReadAllText($errorFile) }
    Assert ($worker.ExitCode -eq 0) "v1.1.0 worker exited $($worker.ExitCode) $detail"
    $deadline = [datetime]::UtcNow.AddSeconds(20)
    while ([IO.File]::Exists((Join-Path $install 'Hearthroom.exe')) -and [datetime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 50 }
    foreach ($legacy in 'Hearthroom.exe','Hearthroom.dll','Hearthroom.Updater.exe','update-files.txt') {
        Assert (!(Test-Path -LiteralPath (Join-Path $install $legacy))) "Legacy file remains: $legacy"
    }
}

function Test-LegacyCleanup($dir) {
    $worker = Join-Path $dir 'app/suki-desktop.Updater.exe'
    function Finish { (Start-Process -FilePath $worker -ArgumentList @('--finish-legacy',[int]::MaxValue) -PassThru -WindowStyle Hidden -Wait).ExitCode }
    foreach ($name in 'Hearthroom.exe','Hearthroom.dll','Hearthroom.Updater.exe','update-files.txt') {
        $file = Join-Path $dir $name
        $saved = [IO.File]::ReadAllBytes($file)
        try {
            Write-Text $file 'personal replacement'
            Assert ((Finish) -ne 0) "Accepted modified $name"
            Assert (([IO.File]::ReadAllText($file)) -eq 'personal replacement') "Removed modified $name"
        } finally { [IO.File]::WriteAllBytes($file, $saved) }
    }
    $link = Join-Path $dir 'de-DE'
    [void](New-Item -ItemType Junction -Path $link -Target $outside)
    try {
        [IO.File]::Delete((Join-Path $dir 'Hearthroom.dll'))
        Assert ((Finish) -eq 0) 'Interrupted migration cleanup did not resume'
        Assert ((Get-Item -LiteralPath $link).Attributes -band [IO.FileAttributes]::ReparsePoint) 'Removed personal junction'
    } finally { [IO.Directory]::Delete($link) }
    'PASS modified old-name files and junction preserved, interrupted cleanup resumed'
}

function Test-FullClient {
    $published = Join-Path $base 'desktop-smoke/绮梦社'
    $legacy = Join-Path $project 'release/v1.1.0/绮梦社'
    $files = @([IO.File]::ReadAllLines((Join-Path $published 'app/update-files.txt'))) + 'app/update-files.txt'
    $oldFiles = @([IO.File]::ReadAllLines((Join-Path $legacy 'update-files.txt'))) + 'update-files.txt'
    $dll = [IO.File]::ReadAllBytes((Join-Path $published 'app/suki-desktop.dll'))
    $smokeKey = [Convert]::ToHexString([Text.Encoding]::Unicode.GetBytes('HEARTHROOM_SMOKE_PROFILE'))
    Assert ([Convert]::ToHexString($dll).Contains($smokeKey)) 'Refusing to launch a build without the isolated smoke profile'
    foreach ($file in $oldFiles) {
        $dest = Join-Path $install $file
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
        [IO.File]::Copy((Join-Path $legacy $file), $dest)
    }
    Compile winexe (Join-Path $install 'Hearthroom.exe') 'class Old { static void Main() {} }'
    Copy-Item -LiteralPath (Join-Path $install 'Hearthroom.Updater.exe') -Destination (Join-Path $updates 'worker.exe')
    $expected = @{}
    foreach ($file in $files) {
        $path = Join-Path $published $file
        $dest = Join-Path $source $file
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
        [IO.File]::Copy($path,$dest)
        $expected[$file] = (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash
    }
    $resource = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $published 'app/suki-desktop.Updater.exe'))).GetManifestResourceStream('Hearthroom.LegacyLauncher.exe')
    $shim = Join-Path $lab 'release-shim.exe'
    $output = [IO.File]::Create($shim)
    try { $resource.CopyTo($output) } finally { $output.Dispose(); $resource.Dispose() }
    Make-CompatibilityPackage $source $shim
    Write-Text (Join-Path $install 'my notes.txt') 'personal'
    Write-Text (Join-Path $install 'licenses/my-note.txt') 'keep'
    Write-Text (Join-Path $profileDir 'existing-profile.txt') 'keep profile'
    $versionInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $source 'app/suki-desktop.dll'))
    $version = "$($versionInfo.FileMajorPart).$($versionInfo.FileMinorPart).$($versionInfo.FileBuildPart)"
    $hash = Package
    $size = ([IO.FileInfo]$zipPath).Length
    Write-Text (Join-Path $updates 'ready.json') (@{ Tag = "v$version"; Hash = $hash; Size = $size; Notes = 'migration smoke' } | ConvertTo-Json)
    $vars = @{}
    foreach ($key in 'HEARTHROOM_SMOKE_PROFILE','HEARTHROOM_SMOKE_RESTART','HEARTHROOM_SMOKE_RESULT') { $vars[$key] = [Environment]::GetEnvironmentVariable($key) }
    try {
        $env:HEARTHROOM_SMOKE_PROFILE = $profileDir
        $env:HEARTHROOM_SMOKE_RESTART = 'update-service'
        $env:HEARTHROOM_SMOKE_RESULT = Join-Path $lab 'service.txt'
        Run-LegacyWorker $hash $version
        $app = Join-Path $install 'app/suki-desktop.exe'
        $deadline = [datetime]::UtcNow.AddSeconds(15)
        do {
            $running = @(Get-Process -Name suki-desktop -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $app })
            if (!$running) { Start-Sleep -Milliseconds 40 }
        } while (!$running -and [datetime]::UtcNow -lt $deadline)
        Assert ($running.Length -eq 1) 'Relaunched WinUI app not found'
        [void]$running[0].Handle
        Assert (([Diagnostics.FileVersionInfo]::GetVersionInfo($app)).FileVersion -eq "$version.0") 'Wrong relaunched host version'
        foreach ($file in $files) {
            Assert ((Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $install $file)).Hash -eq $expected[$file]) "Changed payload: $file"
        }
        Assert (([IO.File]::ReadAllText((Join-Path $install 'my notes.txt'))) -eq 'personal') 'Personal marker lost'
        Assert (([IO.File]::ReadAllText((Join-Path $install 'licenses/my-note.txt'))) -eq 'keep') 'Personal license file lost'
        Assert (@(Get-ChildItem -LiteralPath $install -Force | Where-Object Name -notin 'app','suki-desktop.exe','my notes.txt','licenses').Length -eq 0) 'Old root entries remain'
        Assert (@(Get-ChildItem -LiteralPath $install -Recurse -File).Length -eq ($files.Length + 2)) 'Unexpected installed files'
        "PASS real v1.1.0 worker and installation migrated to WinUI $version, $($files.Length) file hashes matched, personal files kept"
        Assert ($running[0].WaitForExit(165000)) 'Relaunched WinUI app timed out'
        Assert ([IO.File]::Exists($env:HEARTHROOM_SMOKE_RESULT)) "Relaunched WinUI exited $($running[0].ExitCode) without results"
        $log = Get-Content -LiteralPath $env:HEARTHROOM_SMOKE_RESULT
        $log
        Assert ($running[0].ExitCode -eq 0 -and $log[-1] -eq 'COMPLETE') 'Relaunched WinUI smoke failed'
        Assert (([IO.File]::ReadAllText((Join-Path $profileDir 'existing-profile.txt'))) -eq 'keep profile') 'Existing profile file changed'
        Assert (!(Get-ChildItem -LiteralPath $updates -Force)) 'Update cache or worker remains'
        'PASS relaunched WinUI and empty update cache'
    } finally {
        $testHost = Join-Path $install 'app/suki-desktop.exe'
        Get-Process -Name suki-desktop -ErrorAction SilentlyContinue | Where-Object Path -eq $testHost | ForEach-Object {
            if (!$_.HasExited) { $_.Kill(); [void]$_.WaitForExit(10000) }
        }
        foreach ($key in $vars.Keys) { [Environment]::SetEnvironmentVariable($key, $vars[$key]) }
    }
}

try {
    foreach ($dir in @($updates, $install, $source, $outside)) { [void][IO.Directory]::CreateDirectory($dir) }
    if ($FullClient) { Test-FullClient; return }
    $shim = Join-Path $lab 'legacy-shim.exe'
    & $csc /nologo /langversion:5 /codepage:65001 /target:winexe "/out:$shim" (Join-Path $project 'installer/LegacyLauncher.cs')
    Assert ($LASTEXITCODE -eq 0) 'Legacy launcher did not compile'
    & $csc /nologo /langversion:5 /codepage:65001 /target:winexe "/out:$(Join-Path $lab 'new-worker.exe')" "/resource:$shim,Hearthroom.LegacyLauncher.exe" "/resource:$(Join-Path $project 'installer/legacy-dirs.txt'),Hearthroom.LegacyDirs.txt" /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll (Join-Path $project 'installer/Worker.cs')
    Assert ($LASTEXITCODE -eq 0) 'Worker did not compile'
    $oldSource = Join-Path $lab 'Worker-v1.1.0.cs'
    $oldLines = & git -C $project show v1.1.0:installer/Worker.cs
    Assert ($LASTEXITCODE -eq 0) 'Could not read v1.1.0 source'
    [IO.File]::WriteAllLines($oldSource,[string[]]$oldLines)
    & $csc /nologo /langversion:5 /codepage:65001 /target:winexe "/out:$(Join-Path $updates 'worker.exe')" /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll $oldSource
    Assert ($LASTEXITCODE -eq 0) 'v1.1.0 worker did not compile'
    Compile winexe (Join-Path $install 'Hearthroom.exe') 'class Old { static void Main() {} }'
    Compile library (Join-Path $install 'Hearthroom.dll') '[assembly:System.Reflection.AssemblyFileVersion("1.1.0.0")] public class Payload {}'
    [IO.Directory]::CreateDirectory((Join-Path $install 'zh-CN')) | Out-Null
    [IO.Directory]::CreateDirectory((Join-Path $install 'my folder')) | Out-Null
    Write-Text (Join-Path $install 'zh-CN/old.pri') 'old'
    Copy-Item -LiteralPath (Join-Path $updates 'worker.exe') -Destination (Join-Path $install 'Hearthroom.Updater.exe')
    [IO.File]::WriteAllLines((Join-Path $install 'update-files.txt'),@('Hearthroom.exe','Hearthroom.dll','Hearthroom.Updater.exe','zh-CN/old.pri'))
    Write-Text (Join-Path $install 'my notes.txt') 'personal'
    Make-Release $source '1.2.0'
    Make-CompatibilityPackage $source $shim
    Run-LegacyWorker (Package) '1.2.0'
    Assert (([IO.File]::ReadAllText($marker)) -eq '1.2.0') 'Migration did not relaunch new launcher'
    Assert (!(Test-Path -LiteralPath (Join-Path $install 'zh-CN'))) 'Retired locale directory still present'
    Assert ([IO.Directory]::Exists((Join-Path $install 'my folder'))) 'Personal empty directory removed'
    Assert (([IO.File]::ReadAllText((Join-Path $install 'my notes.txt'))) -eq 'personal') 'Personal file lost during migration'
    'PASS tagged v1.1.0 worker migrated the old layout to 1.2.0, relaunched, removed its four aliases and old locale, preserved personal data'
    Test-LegacyCleanup $source
    $source = Join-Path $lab 'next'
    [void][IO.Directory]::CreateDirectory($source)
    [IO.File]::Copy((Join-Path $install 'app/suki-desktop.Updater.exe'),(Join-Path $updates 'worker.exe'),$true)
    Make-Release $source '1.3.0'
    Write-Text (Join-Path $install 'my notes.txt') 'personal'
    [void][IO.Directory]::CreateDirectory((Join-Path $install 'app/uninstall'))
    Write-Text (Join-Path $install 'app/uninstall/unins000.dat') 'installer-owned'
    $reserved = [IO.Directory]::CreateDirectory((Join-Path $source 'app/uninstall')).FullName
    Write-Text (Join-Path $reserved 'readme.txt') 'unexpected'
    $manifest = Join-Path $source 'app/update-files.txt'
    $original = [IO.File]::ReadAllBytes($manifest)
    [IO.File]::AppendAllText($manifest, "app/uninstall/readme.txt" + [Environment]::NewLine)
    Run-Update (Package) '1.3.0' $false
    Assert (![IO.File]::Exists((Join-Path $install 'app/uninstall/readme.txt'))) 'Updater modified uninstaller directory'
    [IO.File]::WriteAllBytes($manifest, $original)
    [IO.File]::Delete((Join-Path $reserved 'readme.txt'))
    [IO.Directory]::Delete($reserved)
    'PASS installer-owned uninstall directory reserved'
    $hash = Package
    Run-Update ('1' * 64) '1.3.0' $false
    'PASS hash mismatch restarts old app'
    $hash = Package
    Run-Update $hash '1.4.0' $false
    'PASS DLL version mismatch'
    $hash = Package '绮梦社/../escape.txt'
    Run-Update $hash '1.3.0' $false
    Assert (![IO.File]::Exists((Join-Path $lab 'escape.txt'))) 'Archive escaped the target'
    'PASS unsafe archive path'
    $hash = Package
    [void][IO.Directory]::CreateDirectory((Join-Path $install 'app/nested'))
    Write-Text (Join-Path $install 'app/nested/new.txt') 'private collision'
    Run-Update $hash '1.3.0' $false
    Assert (([IO.File]::ReadAllText((Join-Path $install 'app/nested/new.txt'))) -eq 'private collision') 'Collision overwrote user file'
    [IO.File]::Delete((Join-Path $install 'app/nested/new.txt'))
    [IO.Directory]::Delete((Join-Path $install 'app/nested'))
    'PASS unmanaged collision'
    $link = Join-Path $install 'app/nested'
    [void](New-Item -ItemType Junction -Path $link -Target $outside)
    try {
        $hash = Package
        Run-Update $hash '1.3.0' $false
        Assert (!(Get-ChildItem -LiteralPath $outside -Force)) 'Update followed a junction'
    } finally { [IO.Directory]::Delete($link) }
    'PASS junction containment'
    $hash = Package
    $locked = [IO.File]::Open((Join-Path $install 'app/ZZ-last.txt'), 'Open', 'Read', 'None')
    try { Run-Update $hash '1.3.0' $false } finally { $locked.Dispose() }
    Assert (![IO.Directory]::Exists((Join-Path $install 'app/nested'))) 'New files were not rolled back'
    'PASS locked file rolls back replacements and deletions'
    $hash = Package
    Run-Update $hash '1.3.0' $true -ParentWait
    Assert (![IO.File]::Exists((Join-Path $install 'app/obsolete.txt'))) 'Retired file remains'
    Assert (([IO.File]::ReadAllText((Join-Path $install 'app/nested/new.txt'))) -eq 'new') 'New file missing'
    Assert (![IO.File]::Exists($zipPath)) 'Installed package was not cleaned'
    'PASS parent wait, install, restart, cleanup and user data preservation'
} finally {
    $env:HEARTHROOM_INSTALL_TEST_MARKER = $previousMarker
    $resolved = [IO.Path]::GetFullPath($lab)
    if ((Split-Path -Parent $resolved) -eq $base -and (Split-Path -Leaf $resolved) -match '^update-test-[a-f0-9]{32}$' -and [IO.Directory]::Exists($resolved)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
