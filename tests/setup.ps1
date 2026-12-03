#requires -Version 7.0
param([string]$SourceDirectory, [switch]$Fixture)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$id = [guid]::NewGuid()
$work = Join-Path $root ".build/setup-test-$id"
$install = Join-Path $work '安装目录'
$output = Join-Path $work '输出'
$profile = Join-Path $work 'Hearthroom/Desktop'
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\SukiDesktop-Test-${id}_is1"
$shortcut = "绮梦社测试-$id.lnk"
$start = Join-Path ([Environment]::GetFolderPath('Programs')) $shortcut
$desktop = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) $shortcut
$uninstaller = Join-Path $install 'app/uninstall/unins000.exe'

function Assert($condition, $message) { if (!$condition) { throw $message } }
function Run-Setup($exe, $arguments, $log, [switch]$ExpectFailure) {
    $arguments = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-',"/LOG=`"$work/$log.log`"") + $arguments
    $p = Start-Process -FilePath $exe -ArgumentList $arguments -WindowStyle Hidden -PassThru -Wait
    if ($ExpectFailure) { Assert ($p.ExitCode -ne 0) "安装器应拒绝此操作，详见 $work/$log.log" }
    else { Assert ($p.ExitCode -eq 0) "安装器返回 $($p.ExitCode)，详见 $work/$log.log" }
}
Assert (!(Test-Path -LiteralPath $key) -and !(Test-Path -LiteralPath $start) -and !(Test-Path -LiteralPath $desktop)) '测试标识已被占用。'
[void][IO.Directory]::CreateDirectory($profile)
if ($Fixture) {
    $source = Join-Path $work '样例'
    [void][IO.Directory]::CreateDirectory((Join-Path $source 'app'))
    $names = @('suki-desktop.exe','app/suki-desktop.exe','app/suki-desktop.dll','app/suki-desktop.Updater.exe')
    foreach ($name in $names) { [IO.File]::WriteAllText((Join-Path $source $name), "test $name") }
    [IO.File]::WriteAllLines((Join-Path $source 'app/update-files.txt'), $names)
} else {
    if (!$SourceDirectory) { $SourceDirectory = Join-Path $root 'release/v1.2.0/绮梦社' }
    $source = (Get-Item -LiteralPath $SourceDirectory).FullName
}
[IO.File]::WriteAllText("$profile/settings.json", '{"test":"保留个人设置"}')
$profileHash = (Get-FileHash -LiteralPath "$profile/settings.json").Hash
& "$root/installer/setup/build.ps1" -SourceDirectory $source -OutputDirectory $output -TestId $id
$setup = Join-Path $output 'suki-desktop-setup-x64.exe'
$shell = New-Object -ComObject WScript.Shell
try {
    Run-Setup $setup @("/DIR=`"$install`"") 'install'
    $entry = Get-ItemProperty -LiteralPath $key
    Assert ($entry.DisplayVersion -eq (Get-Item -LiteralPath $setup).VersionInfo.ProductVersion.Trim()) '安装包与卸载注册版本不一致。'
    Assert ($entry.UninstallString.Trim('"') -eq $uninstaller) '卸载入口错误。'
    Assert ((Test-Path -LiteralPath $start) -and $shell.CreateShortcut($start).TargetPath -eq "$install\suki-desktop.exe") '开始菜单快捷方式无效。'
    Assert (!(Test-Path -LiteralPath $desktop)) '桌面快捷方式没有默认关闭。'
    Assert ((@(Get-ChildItem -LiteralPath $install).Name | Sort-Object) -join ',' -eq 'app,suki-desktop.exe') '安装顶层有多余文件。'
    foreach ($name in @([IO.File]::ReadAllLines("$source/app/update-files.txt")) + 'app/update-files.txt') {
        Assert ((Get-FileHash -LiteralPath "$source/$name").Hash -eq (Get-FileHash -LiteralPath "$install/$name").Hash) "安装内容不匹配 $name"
    }
    $note = Join-Path $install '个人笔记.txt'
    [IO.File]::WriteAllText($note, 'keep')
    [IO.File]::WriteAllText("$install/app/suki-desktop.dll", 'damaged')
    [IO.File]::WriteAllText("$install/app/obsolete.dll", 'obsolete')
    [IO.File]::AppendAllLines("$install/app/update-files.txt", [string[]]@('app/obsolete.dll'))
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
    Write-Host "通过：单用户安装、程序文件校验、重装修复、快捷方式、占用保护、卸载及数据保留。日志 $work"
} finally {
    if ((Test-Path -LiteralPath $key) -and (Test-Path -LiteralPath $uninstaller)) {
        Run-Setup $uninstaller @() 'cleanup'
    }
}
