#requires -Version 7.0
param([string]$SourceDirectory, [switch]$Fixture, [switch]$CompileOnly)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$id = [guid]::NewGuid()
$work = Join-Path $root ".build/setup-test-$id"
$identity = "SukiDesktop-Test-$id"
$install = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) $identity
$output = Join-Path $work '输出'
$profile = Join-Path $work 'Hearthroom/Desktop'
$uninstallKey = "Software\Microsoft\Windows\CurrentVersion\Uninstall\${identity}_is1"
$key = "HKLM:\$uninstallKey"
$oldKey = "HKCU:\$uninstallKey"
$shortcut = "绮梦社测试-$id.lnk"
$start = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) $shortcut
$desktop = Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) $shortcut
$uninstaller = Join-Path $install 'app/uninstall/unins000.exe'

function Assert($condition, $message) { if (!$condition) { throw $message } }
function Run-Setup($exe, $arguments, $log, [switch]$ExpectFailure, [switch]$ClientUpdate) {
    $mode = if ($ClientUpdate) { '/SILENT' } else { '/VERYSILENT','/SUPPRESSMSGBOXES' }
    $arguments = @($mode) + @('/SP-','/NORESTART',"/LOG=`"$work/$log.log`"") + $arguments
    $p = Start-Process -FilePath $exe -ArgumentList $arguments -WindowStyle Hidden -PassThru -Wait
    if ($ExpectFailure) { Assert ($p.ExitCode -ne 0) "安装器应拒绝此操作，详见 $work/$log.log" }
    else { Assert ($p.ExitCode -eq 0) "安装器返回 $($p.ExitCode)，详见 $work/$log.log" }
}
function Test-ClientUpdate {
    $ticket = [guid]::NewGuid().ToString('N')
    $name = "Local\SukiDesktop.Update.$ticket"
    $permissions = [Security.AccessControl.EventWaitHandleSecurity]::new()
    $admins = [Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
    $permissions.AddAccessRule([Security.AccessControl.EventWaitHandleAccessRule]::new($user.User, 'FullControl', 'Allow'))
    $permissions.AddAccessRule([Security.AccessControl.EventWaitHandleAccessRule]::new($admins, 'Modify', 'Allow'))
    $created = $false
    $ready = [Threading.EventWaitHandleAcl]::Create($false, 'ManualReset', $name, [ref]$created, $permissions)
    $restart = [Threading.EventWaitHandle]::new($false, 'ManualReset', "Local\SukiDesktop.Test.Restart.$id.$($user.User.Value).$isAdmin")
    try {
        $wait = "if (![Threading.EventWaitHandle]::OpenExisting('$name').WaitOne(120000)) { exit 1 }"
        $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($wait))
        $client = Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -ArgumentList '-NoProfile','-EncodedCommand',$encoded -WindowStyle Hidden -PassThru
        Run-Setup $setup @("/SUKIUPDATE=$ticket","/SUKIPID=$($client.Id)") 'update' -ClientUpdate
        Assert ($client.WaitForExit(1000) -and $client.ExitCode -eq 0 -and $restart.WaitOne(10000)) '客户端未以原用户及原权限重启。'
    } finally { [void]$ready.Set(); $ready.Dispose(); $restart.Dispose() }
}
if (!$CompileOnly) {
    $user = [Security.Principal.WindowsIdentity]::GetCurrent()
    $isAdmin = [Security.Principal.WindowsPrincipal]::new($user).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    Assert ([Environment]::Is64BitProcess -and ($isAdmin -or $Fixture)) '请在 64 位管理员 PowerShell 运行完整安装测试；标准用户可用 -Fixture 验证更新和原权限重启。'
    foreach ($path in $install,$key,$oldKey,$start,$desktop) { Assert (!(Test-Path -LiteralPath $path)) "测试标识已被占用 $path" }
}
[void][IO.Directory]::CreateDirectory($profile)
if ($Fixture) {
    $source = Join-Path $work '样例'
    [void][IO.Directory]::CreateDirectory((Join-Path $source 'app'))
    $names = @('suki-desktop.exe','app/suki-desktop.exe','app/suki-desktop.dll','app/suki-desktop.Updater.exe')
    foreach ($name in $names) { [IO.File]::WriteAllText((Join-Path $source $name), "test $name") }
    $probe = Join-Path $work 'RestartProbe.cs'
    [IO.File]::WriteAllText($probe, @"
using System.Threading;
using System.Security.Principal;
class RestartProbe {
    static void Main() {
        var user = WindowsIdentity.GetCurrent();
        var admin = new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
        EventWaitHandle signal;
        if (EventWaitHandle.TryOpenExisting(@"Local\SukiDesktop.Test.Restart.$id." + user.User.Value + "." + admin, out signal))
            using (signal) signal.Set();
    }
}
"@)
    & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /target:winexe "/out:$source/suki-desktop.exe" $probe
    if ($LASTEXITCODE) { throw '无法构建测试启动器。' }
    [IO.File]::WriteAllLines((Join-Path $source 'app/update-files.txt'), $names)
} else {
    if (!$SourceDirectory) {
        $project = [xml](Get-Content -LiteralPath "$root/src/SukiDesktop/suki-desktop.csproj" -Raw)
        $version = $project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
        $SourceDirectory = Join-Path $root "release/v$version/绮梦社"
    }
    $source = (Get-Item -LiteralPath $SourceDirectory).FullName
}
[IO.File]::WriteAllText("$profile/settings.json", '{"test":"保留个人设置"}')
$profileHash = (Get-FileHash -LiteralPath "$profile/settings.json").Hash
& "$root/installer/setup/build.ps1" -SourceDirectory $source -OutputDirectory $output -TestId $id
$setup = Join-Path $output 'suki-desktop-setup-x64.exe'
if ($CompileOnly) { return }
$shell = New-Object -ComObject WScript.Shell
try {
    [void](New-Item -Path $oldKey)
    $oldInstall = Join-Path $work '旧版'
    [void](New-ItemProperty -LiteralPath $oldKey -Name 'Inno Setup: App Path' -Value $oldInstall)
    Run-Setup $setup @() 'install'
    $entry = Get-ItemProperty -LiteralPath $key
    Assert ($entry.DisplayVersion -eq (Get-Item -LiteralPath $setup).VersionInfo.ProductVersion.Trim()) '安装包与卸载注册版本不一致。'
    Assert ($entry.UninstallString.Trim('"') -eq $uninstaller) '卸载入口错误。'
    Assert ($entry.InstallLocation.TrimEnd('\') -eq $install) '安装器没有使用 Program Files 默认目录。'
    Assert ((Test-Path -LiteralPath $start) -and $shell.CreateShortcut($start).TargetPath -eq "$install\suki-desktop.exe") '开始菜单快捷方式无效。'
    Assert (!(Test-Path -LiteralPath $desktop)) '桌面快捷方式没有默认关闭。'
    Assert ((@(Get-ChildItem -LiteralPath $install).Name | Sort-Object) -join ',' -eq 'app,suki-desktop.exe') '安装顶层有多余文件。'
    foreach ($name in @([IO.File]::ReadAllLines("$source/app/update-files.txt")) + 'app/update-files.txt') {
        Assert ((Get-FileHash -LiteralPath "$source/$name").Hash -eq (Get-FileHash -LiteralPath "$install/$name").Hash) "安装内容不匹配 $name"
    }
    if ($Fixture) { Test-ClientUpdate }
    if (!$isAdmin) {
        Run-Setup $uninstaller @() 'uninstall'
        foreach ($path in $install,$key,$start) { Assert (!(Test-Path -LiteralPath $path)) "卸载残留 $path" }
        Assert ((Get-FileHash -LiteralPath "$profile/settings.json").Hash -eq $profileHash) '用户数据被更改。'
        Write-Host "通过：标准用户安装、UAC 更新、以原用户及非提升令牌重启、卸载。日志 $work"
        return
    }
    $note = Join-Path $install '个人笔记.txt'
    [IO.File]::WriteAllText($note, 'keep')
    [IO.File]::WriteAllText("$install/app/suki-desktop.dll", 'damaged')
    [IO.File]::WriteAllText("$install/app/obsolete.dll", 'obsolete')
    [IO.File]::AppendAllLines("$install/app/update-files.txt", [string[]]@('app/obsolete.dll'))
    Run-Setup $setup @('/SUKIUPDATE=invalid',"/SUKIPID=$PID") 'invalid-update' -ExpectFailure
    $ticket = [guid]::NewGuid().ToString('N')
    Run-Setup $setup @("/SUKIUPDATE=$ticket","/SUKIPID=$PID") 'missing-event' -ExpectFailure
    $eventName = "Local\SukiDesktop.Update.$ticket"
    $ready = [Threading.EventWaitHandle]::new($false, 'ManualReset', $eventName)
    try {
        Run-Setup $setup @("/SUKIUPDATE=$ticket","/SUKIPID=$PID") 'busy-client' -ExpectFailure
        Assert ($ready.WaitOne(0) -and [IO.File]::ReadAllText("$install/app/suki-desktop.dll") -eq 'damaged') '客户端仍在运行时安装器不应替换文件。'
    } finally { $ready.Dispose() }
    Run-Setup $setup @('/TASKS=desktopicon') 'reinstall'
    Assert ((Get-FileHash -LiteralPath "$install/app/suki-desktop.dll").Hash -eq (Get-FileHash -LiteralPath "$source/app/suki-desktop.dll").Hash) '重装未修复程序文件。'
    Assert (!(Test-Path -LiteralPath "$install/app/obsolete.dll")) '覆盖安装未清理旧清单中的过时文件。'
    Assert ((Test-Path -LiteralPath $desktop) -and $shell.CreateShortcut($desktop).TargetPath -eq "$install\suki-desktop.exe") '桌面快捷方式无效。'
    $lock = [IO.File]::Open("$install/app/suki-desktop.exe", 'Open', 'Read', 'Read')
    try { Run-Setup $uninstaller @() 'in-use' -ExpectFailure } finally { $lock.Dispose() }
    Assert (Test-Path -LiteralPath $key) '应用占用时卸载器移除了注册信息。'
    $extra = 'app/新组件/new-file.dll'
    [void][IO.Directory]::CreateDirectory((Split-Path "$install/$extra"))
    [IO.File]::WriteAllText("$install/$extra", 'updated')
    [IO.File]::AppendAllLines("$install/app/update-files.txt", [string[]]@($extra,'app/../个人笔记.txt'))
    Run-Setup $uninstaller @() 'uninstall'
    foreach ($path in $key,$start,$desktop,$uninstaller,"$install/app","$install/suki-desktop.exe") {
        Assert (!(Test-Path -LiteralPath $path)) "卸载残留 $path"
    }
    Assert ((Get-FileHash -LiteralPath "$profile/settings.json").Hash -eq $profileHash -and [IO.File]::ReadAllText($note) -eq 'keep') '用户数据被更改。'
    Assert (!(Test-Path -LiteralPath $oldInstall) -and (Get-ItemPropertyValue -LiteralPath $oldKey -Name 'Inno Setup: App Path') -eq $oldInstall) '机器安装意外修改旧版安装。'
    Write-Host "通过：机器安装、程序文件校验、重装修复、公共快捷方式、更新保护、卸载及数据保留。日志 $work"
} finally {
    if ((Test-Path -LiteralPath $key) -and (Test-Path -LiteralPath $uninstaller)) {
        Run-Setup $uninstaller @() 'cleanup'
    }
    if (Test-Path -LiteralPath $oldKey) { Remove-Item -LiteralPath $oldKey }
    if ($note -and (Test-Path -LiteralPath $note)) { Remove-Item -LiteralPath $note }
    if ([IO.Directory]::Exists($install) -and ![IO.Directory]::GetFileSystemEntries($install).Length) { [IO.Directory]::Delete($install) }
}
