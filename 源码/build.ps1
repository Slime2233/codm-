param([switch]$CheckOnly)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$project=Join-Path $PSScriptRoot '击杀音效助手.csproj'
$source=Join-Path $PSScriptRoot '击杀音效助手.cs'
$manifest=Join-Path $PSScriptRoot '击杀音效助手.manifest'
$icon=Join-Path $PSScriptRoot '应用图标.ico'
$outDir=Join-Path $PSScriptRoot 'obj\deploy'
$output=Join-Path $root '击杀音效助手.exe'
$infoPath=Join-Path $PSScriptRoot '构建信息.json'

if(-not (Test-Path -LiteralPath $project)){throw '工程文件缺失：击杀音效助手.csproj'}
if(-not (Test-Path -LiteralPath $source)){throw '源码缺失'}
if(-not (Test-Path -LiteralPath $manifest)){throw '清单缺失'}
if(-not (Test-Path -LiteralPath $icon)){throw '应用图标缺失'}
$manifestText=[IO.File]::ReadAllText($manifest)
if(-not $manifestText.Contains('level="asInvoker"')){throw '清单必须为 asInvoker（普通权限运行）'}
$dotnet=Get-Command dotnet.exe -ErrorAction SilentlyContinue
if(-not $dotnet){$dotnet=Get-Command dotnet -ErrorAction SilentlyContinue}
if(-not $dotnet){throw '未找到 .NET SDK（dotnet）。请安装 .NET 8 SDK 或更高版本后重试。'}
if($CheckOnly){
    Write-Output ('PASS: 编译输入完整；.NET SDK=' + (& $dotnet.Source --version) + '；输出目录=' + $root)
    exit 0
}
if(Test-Path -LiteralPath $output){
    try { $fs=[IO.File]::Open($output,'Open','ReadWrite','None'); $fs.Close() }
    catch { throw '请先从托盘退出音效助手，再编译。' }
}

# SDK 风格工程：net462 / x64，ONNX Runtime GPU 包同时提供 CUDA 与 CPU 执行后端。
# 运行时文件（EXE/DLL/config）复制到上级目录；config.ini、模型、音效库等用户文件不覆盖。
if(Test-Path -LiteralPath $outDir){ Remove-Item -LiteralPath $outDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$buildLog=Join-Path $PSScriptRoot '构建日志.txt'
& $dotnet.Source build $project -c Release -p:Platform=x64 -o $outDir --nologo *> $buildLog
if($LASTEXITCODE -ne 0){
    Get-Content -LiteralPath $buildLog -Tail 60 -ErrorAction SilentlyContinue
    throw 'dotnet 编译失败（详见 源码\构建日志.txt）'
}
$builtExe=Join-Path $outDir '击杀音效助手.exe'
if(-not (Test-Path -LiteralPath $builtExe)){throw '编译输出缺少 击杀音效助手.exe'}

$copied=0
Get-ChildItem -LiteralPath $outDir -File | Where-Object {
    $_.Name -notlike '*.lib' -and
    $_.Name -ne 'onnxruntime_providers_tensorrt.dll' -and
    $_.Name -notlike '*.pdb'
} | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $root $_.Name) -Force
    $copied++
}

$yoloHash=(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'Yolo') -Filter '*.cs' | Sort-Object Name | ForEach-Object { (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }) -join ''
$info=[ordered]@{
    version='v2-yolo'
    target_framework='net462'
    platform='x64'
    source_sha256=(Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
    yolo_sources_sha256=$yoloHash
    csproj_sha256=(Get-FileHash -LiteralPath $project -Algorithm SHA256).Hash
    exe_sha256=(Get-FileHash -LiteralPath $builtExe -Algorithm SHA256).Hash
    build_sha256=(Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256).Hash
    copied_files=$copied
    note='运行时不再保证单 exe；ONNX Runtime/CUDA 等 DLL 必须与 击杀音效助手.exe 同目录。config.ini、models、音效库不覆盖。'
}
$info | ConvertTo-Json | Set-Content -LiteralPath $infoPath -Encoding UTF8
Write-Output ('编译完成：' + $copied + ' 个运行时文件已复制到 ' + $root + '；模型请放在 models\crosshair.onnx。')
