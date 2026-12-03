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
& $dotnet restore Hearthroom.csproj --configfile NuGet.Config
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$target = if ($OutputDirectory) { $OutputDirectory } elseif ($Configuration -eq 'Release') { 'release/绮梦社' } else { '.build/测试版' }
$output = (New-Item -ItemType Directory -Force ([IO.Path]::GetFullPath($target,$PSScriptRoot))).FullName
$publish = (New-Item -ItemType Directory (Join-Path $stage ('publish-' + [guid]::NewGuid().ToString('N')))).FullName
try {
    & $dotnet publish Hearthroom.csproj -c $Configuration --no-restore -o $publish -p:UseSharedCompilation=false -p:DebugType=None
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    $csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    & $csc /nologo /target:winexe /codepage:65001 /optimize+ /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll "/out:$publish\Hearthroom.Updater.exe" (Join-Path $PSScriptRoot 'installer\Worker.cs')
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    $licenses = (New-Item -ItemType Directory -Force (Join-Path $publish 'licenses')).FullName
    Copy-Item -LiteralPath 'Hearthroom-assets-LICENSE.txt' -Destination $licenses
    $assets = Get-Content -LiteralPath 'obj/project.assets.json' -Raw | ConvertFrom-Json -AsHashtable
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
    Copy-Item -LiteralPath 'README.md','CHANGELOG.md' -Destination $publish

    $files = @(Get-ChildItem -LiteralPath $publish -Recurse -File | ForEach-Object {
        [IO.Path]::GetRelativePath($publish, $_.FullName).Replace('\','/')
    } | Sort-Object -CaseSensitive)
    [IO.File]::WriteAllLines((Join-Path $publish 'update-files.txt'), [string[]]$files)
    foreach ($relative in ($files + 'update-files.txt')) {
        $dest = Join-Path $output $relative
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
        [IO.File]::Copy((Join-Path $publish $relative), $dest, $true)
    }
} finally {
    $tempDir = (Resolve-Path -LiteralPath $publish).Path
    if ([IO.Path]::GetDirectoryName($tempDir) -eq (Resolve-Path -LiteralPath $stage).Path -and [IO.Path]::GetFileName($tempDir) -match '^publish-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $tempDir -Recurse -Force
    }
}
