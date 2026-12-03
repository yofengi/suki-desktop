param([switch]$Scroll, [switch]$RouteColors, [switch]$Menus, [switch]$TabAudio, [switch]$Folders, [switch]$Fullscreen, [switch]$FolderLayout, [switch]$Workspaces, [switch]$Settings, [switch]$Graphics, [switch]$WorkspaceBar, [switch]$WorkspaceActions, [switch]$WorkspaceHover, [switch]$Updates)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Join-Path $PSScriptRoot '..')
& ./build.ps1 -Configuration DesktopSmoke
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$phases = @(
    if ($Updates) { 'update-service','update-ui' }
    if ($Workspaces) { 'workspaces','workspace-restart','workspace-legacy' }
    if ($WorkspaceBar) { 'workspace-bar' }
    if ($WorkspaceHover) { 'workspace-hover' }
    if ($WorkspaceActions) { 'workspace-actions' }
    if ($Settings) { 'settings' }
    if ($Graphics) { 'graphics' }
    if ($FolderLayout) { 'folder-layout','folder-restart' }
    if ($Fullscreen) { 'fullscreen' }
    if ($Folders) { 'folders' }
    if ($TabAudio) { 'audio' }
    if ($Menus) { 'menus' }
    if ($RouteColors) { 'handoff','colors' }
    if ($Scroll) { 'scroll' }
)
if (!$phases) { $phases = '0','1' }
foreach ($restart in $phases) {
    Write-Output "Testing $restart"
    if ($restart -notin @('1','folder-restart','workspace-restart')) {
        $env:HEARTHROOM_SMOKE_PROFILE = Join-Path ([IO.Path]::GetTempPath()) ('Hearthroom-WinUI-' + [guid]::NewGuid().ToString('N'))
    }
    if ($restart -eq 'workspace-legacy') {
        $dir = New-Item -ItemType Directory -Path $env:HEARTHROOM_SMOKE_PROFILE
        $old = @{ FolderSets = @{ oldWindow = @(@{ Name = '旧文件夹'; Expanded = $false; Children = @(@{ Name = '旧标签'; Url = 'https://hearthroom.club/play/42'; Muted = $true }) }) } }
        $old | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $dir.FullName 'window.json') -Encoding utf8
    }
    $env:HEARTHROOM_SMOKE_RESTART = $restart
    $env:HEARTHROOM_SMOKE_RESULT = Join-Path (Get-Location) ('.build/smoke-' + [guid]::NewGuid().ToString('N') + '.txt')
    $test = Start-Process -FilePath './.build/desktop-smoke/绮梦社/app/suki-desktop.exe' -PassThru -WindowStyle Hidden
    if (!$test.WaitForExit(165000)) { $test.Kill(); throw 'WinUI smoke test timed out' }
    if (!(Test-Path $env:HEARTHROOM_SMOKE_RESULT)) { throw "WinUI exited before loading the window ($($test.ExitCode))" }
    $lines = Get-Content -LiteralPath $env:HEARTHROOM_SMOKE_RESULT
    if ($test.ExitCode -ne 0 -or $lines[-1] -ne 'COMPLETE') { $lines; exit 1 }
    $lines
}
