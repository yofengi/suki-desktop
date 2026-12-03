#requires -Version 7.0
param([ValidateSet('Release','DesktopSmoke')] [string]$Configuration='Release', [string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$stage = Join-Path $PSScriptRoot '.build'
$localSdk = Join-Path $stage 'sdk/dotnet.exe'
$dotnet = if (Test-Path $localSdk) { $localSdk } else { 'dotnet' }
$env:DOTNET_CLI_HOME = Join-Path $stage 'home'
$env:NUGET_PACKAGES = Join-Path $stage 'nuget'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:TEMP = (New-Item -ItemType Directory -Force (Join-Path $stage 'tmp')).FullName
$env:TMP = $env:TEMP
$project = Join-Path $PSScriptRoot 'src/SukiDesktop/suki-desktop.csproj'
$version = ([xml](Get-Content -Raw -LiteralPath $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
& $dotnet restore $project --configfile NuGet.Config
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$target = if ($OutputDirectory) { $OutputDirectory } elseif ($Configuration -eq 'Release') { "release/v$version/绮梦社" } else { '.build/desktop-smoke/绮梦社' }
$output = (New-Item -ItemType Directory -Force ([IO.Path]::GetFullPath($target,$PSScriptRoot))).FullName
$publish = (New-Item -ItemType Directory (Join-Path $stage ('publish-' + [guid]::NewGuid().ToString('N')))).FullName
try {
    $distribution = (New-Item -ItemType Directory (Join-Path $publish '绮梦社')).FullName
    $app = (New-Item -ItemType Directory (Join-Path $distribution 'app')).FullName
    & $dotnet publish $project -c $Configuration --no-restore -o $app -p:UseSharedCompilation=false -p:DebugType=None
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    $csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    $icon = Join-Path $PSScriptRoot 'src\SukiDesktop\Assets\suki.ico'
    $stamp = Join-Path $publish 'Version.cs'
    [IO.File]::WriteAllText($stamp, "[assembly:System.Reflection.AssemblyFileVersion(`"$version.0`")]")
    $flags = '/nologo','/target:winexe','/codepage:65001','/optimize+',"/win32icon:$icon"
    & $csc @flags /reference:System.Windows.Forms.dll "/out:$distribution\suki-desktop.exe" $stamp (Join-Path $PSScriptRoot 'installer\Launcher.cs')
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    $shim = Join-Path $publish 'Hearthroom.exe'
    & $csc @flags /reference:System.Windows.Forms.dll "/out:$shim" (Join-Path $PSScriptRoot 'installer\LegacyLauncher.cs')
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    $legacyDirs = Join-Path $PSScriptRoot 'installer\legacy-dirs.txt'
    & $csc @flags /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll "/resource:$shim,Hearthroom.LegacyLauncher.exe" "/resource:$legacyDirs,Hearthroom.LegacyDirs.txt" "/out:$app\suki-desktop.Updater.exe" $stamp (Join-Path $PSScriptRoot 'installer\Worker.cs')
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    $licenses = (New-Item -ItemType Directory -Force (Join-Path $app 'licenses')).FullName
    Copy-Item -LiteralPath 'licenses/Hearthroom-assets-LICENSE.txt' -Destination $licenses
    $assets = Get-Content -LiteralPath 'src/SukiDesktop/obj/project.assets.json' -Raw | ConvertFrom-Json -AsHashtable
    $packages = @($assets.libraries.Keys)
    foreach ($framework in $assets.project.frameworks.Values) {
        $packages += $framework.downloadDependencies | ForEach-Object {
            $_.name + '/' + $_.version.TrimStart('[').Split(',')[0]
        }
    }
    foreach ($package in $packages) {
        if ($package -notmatch '^Microsoft\.(WindowsAppSDK\.(WinUI|Runtime)|Web\.WebView2|NetCore\.App\.Runtime\.win-x64|WindowsDesktop\.App\.Runtime\.win-x64)/') { continue }
        $id = $package.Split('/')[0]
        $dir = Join-Path $env:NUGET_PACKAGES $package.ToLowerInvariant()
        Get-ChildItem -LiteralPath $dir -File | Where-Object Name -Match '^(license|notice|third-party-notices)(\.txt)?$' | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $licenses "$id-$($_.Name)")
        }
    }
    Copy-Item -LiteralPath 'README.md','CHANGELOG.md' -Destination $app

    $files = @(Get-ChildItem -LiteralPath $distribution -Recurse -File | ForEach-Object {
        [IO.Path]::GetRelativePath($distribution, $_.FullName).Replace('\','/')
    } | Sort-Object -CaseSensitive)
    [IO.File]::WriteAllLines((Join-Path $app 'update-files.txt'), [string[]]$files)
    foreach ($relative in ($files + 'app/update-files.txt')) {
        $dest = Join-Path $output $relative
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
        [IO.File]::Copy((Join-Path $distribution $relative), $dest, $true)
    }
} finally {
    $tempDir = (Resolve-Path -LiteralPath $publish).Path
    if ([IO.Path]::GetDirectoryName($tempDir) -eq (Resolve-Path -LiteralPath $stage).Path -and [IO.Path]::GetFileName($tempDir) -match '^publish-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $tempDir -Recurse -Force
    }
}
