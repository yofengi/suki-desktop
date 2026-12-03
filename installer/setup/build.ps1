#requires -Version 7.0
param(
    [Parameter(Mandatory)][string]$SourceDirectory,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [guid]$TestId = [guid]::Empty
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath('../..', $PSScriptRoot)
$source = (Get-Item -LiteralPath $SourceDirectory).FullName
$output = [IO.Path]::GetFullPath($OutputDirectory, $PWD.Path)
if ($output -eq $source -or $output.StartsWith("$source\", [StringComparison]::OrdinalIgnoreCase)) {
    throw '安装包输出目录不能位于待打包目录内。'
}
$project = [xml](Get-Content -LiteralPath "$root/src/SukiDesktop/suki-desktop.csproj" -Raw)
$version = [string]$project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw '客户端版本号无效。' }

$manifest = 'app/update-files.txt'
$expected = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
[void]$expected.Add($manifest)
foreach ($file in [IO.File]::ReadAllLines((Join-Path $source $manifest))) {
    if (($file -cne 'suki-desktop.exe' -and !$file.StartsWith('app/')) -or
        $file -match '^/|/$|//|[:\\*?"<>|]|(^|/)\.{1,2}(/|$)|^app/uninstall(/|$)' -or !$expected.Add($file)) {
        throw "发行清单含无效或重复路径 $file"
    }
}
foreach ($required in 'suki-desktop.exe','app/suki-desktop.exe','app/suki-desktop.dll','app/suki-desktop.Updater.exe') {
    if (!$expected.Contains($required)) { throw "发行清单缺少 $required" }
}
foreach ($entry in Get-ChildItem -LiteralPath $source -Force -Recurse) {
    if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "发行目录含链接 $($entry.FullName)" }
    if ($entry.PSIsContainer) { continue }
    $name = [IO.Path]::GetRelativePath($source, $entry.FullName).Replace('\', '/')
    if (!$expected.Remove($name)) { throw "发行目录含清单外文件 $name" }
}
if ($expected.Count) { throw "发行文件缺失 $($expected -join ', ')" }

$cache = Join-Path $root '.build/inno-6.7.4'
[void][IO.Directory]::CreateDirectory($cache)
function Get-VerifiedFile($url, $path, $sha256) {
    if ((Test-Path -LiteralPath $path -PathType Leaf) -and (Get-FileHash -LiteralPath $path).Hash -eq $sha256) { return }
    $download = "$path.$([guid]::NewGuid()).tmp"
    try {
        Invoke-WebRequest $url -OutFile $download -TimeoutSec 120
        if ((Get-FileHash -LiteralPath $download).Hash -ne $sha256) { throw "工具文件校验失败 $url" }
        [IO.File]::Move($download, $path, $true)
    } finally { if (Test-Path -LiteralPath $download) { Remove-Item -LiteralPath $download -Force } }
}
$compiler = Join-Path $cache 'compiler/ISCC.exe'
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) {
    $bootstrap = Join-Path $cache 'innosetup-6.7.4.exe'
    Get-VerifiedFile 'https://github.com/jrsoftware/issrc/releases/download/is-6_7_4/innosetup-6.7.4.exe' $bootstrap 'A549929319F9120716677C685535CA4671E4B937B5FDC87E2585F32D8EB30E8C'
    $signature = Get-AuthenticodeSignature -LiteralPath $bootstrap
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike 'CN=Pyrsys B.V.,*') {
        throw 'Inno Setup 官方签名无效。'
    }
    $process = Start-Process -FilePath $bootstrap -ArgumentList @('/PORTABLE=1','/CURRENTUSER','/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOICONS',"/DIR=`"$cache\compiler`"") -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode) { throw "解包 Inno Setup 失败 ($($process.ExitCode))" }
}
$language = Join-Path $cache 'ChineseSimplified.isl'
Get-VerifiedFile 'https://raw.githubusercontent.com/jrsoftware/issrc/is-6_7_4/Files/Languages/Unofficial/ChineseSimplified.isl' $language '7D544B9BB1D142CFA11F2E5D3CC8ABE2E55F8E066C5124E3772675AA236E1278'
$identity = 'SukiDesktop'
$title = '绮梦社'
if ($TestId -ne [guid]::Empty) {
    $identity = "SukiDesktop-Test-$TestId"
    $title = "绮梦社测试-$TestId"
}
[void][IO.Directory]::CreateDirectory($output)
& $compiler '/Qp' "/O$output" "/DIdentity=$identity" "/DTitle=$title" "/DVersion=$version" "/DPayload=$source" "/DIcon=$root/src/SukiDesktop/Assets/suki.ico" "/DLanguageFile=$language" "$PSScriptRoot/suki.iss"
if ($LASTEXITCODE) { throw "Inno Setup 编译失败 ($LASTEXITCODE)" }
Get-Item -LiteralPath (Join-Path $output 'suki-desktop-setup-x64.exe')
