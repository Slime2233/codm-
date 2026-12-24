param([switch]$CheckOnly)
$ErrorActionPreference='Stop'
$dev=Split-Path -Parent $PSScriptRoot
if((Split-Path -Leaf $dev) -eq '开发资料'){ $root=Split-Path -Parent $dev } else { $root=$dev }
$project=Join-Path $PSScriptRoot '击杀音效助手.csproj'
$source=Join-Path $PSScriptRoot '击杀音效助手.cs'
$manifest=Join-Path $PSScriptRoot '击杀音效助手.manifest'
$icon=Join-Path $PSScriptRoot '应用图标.ico'
$outDir=Join-Path $PSScriptRoot 'obj\deploy'
$output=Join-Path $root '击杀音效助手.exe'
$infoPath=Join-Path $PSScriptRoot '构建信息.json'
$weaversPath=Join-Path $PSScriptRoot 'FodyWeavers.xml'
$legacyRootDlls=@()
if(Test-Path -LiteralPath $root){
    $legacyRootDlls=@(Get-ChildItem -LiteralPath $root -File -Filter '*.dll' -ErrorAction SilentlyContinue)
}

if(-not (Test-Path -LiteralPath $project)){throw '工程文件缺失：击杀音效助手.csproj'}
if(-not (Test-Path -LiteralPath $source)){throw '源码缺失'}
if(-not (Test-Path -LiteralPath $manifest)){throw '清单缺失'}
if(-not (Test-Path -LiteralPath $icon)){throw '应用图标缺失'}
if(-not (Test-Path -LiteralPath $weaversPath)){throw 'FodyWeavers.xml 缺失：需要 Costura 嵌入托管 DLL'}
$weaversText=[IO.File]::ReadAllText($weaversPath)
if($weaversText -notmatch '<Costura\b'){throw 'FodyWeavers.xml 未启用 Costura'}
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

# SDK 风格工程：net462 / x64，构建时由 ONNX Runtime GPU 包提供托管封装与 CUDA 原生 DLL。
# 托管文件复制到上级目录；原生 ONNX Runtime 文件放入 runtime\cuda，避免根目录原生 DLL
# 抢在 DirectML 路径之前加载。runtime\dml 的原生文件由完整 Release 便携包提供。
# config.ini、模型、音效库等用户文件不覆盖。
if(Test-Path -LiteralPath $outDir){ Remove-Item -LiteralPath $outDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$buildLog=Join-Path $PSScriptRoot '构建日志.txt'
& $dotnet.Source build $project -c Release -p:Platform=x64 -o $outDir --nologo --no-incremental *> $buildLog
if($LASTEXITCODE -ne 0){
    Get-Content -LiteralPath $buildLog -Tail 60 -ErrorAction SilentlyContinue
    throw 'dotnet 编译失败（详见 开发资料\源码\构建日志.txt）'
}
$builtExe=Join-Path $outDir '击杀音效助手.exe'
if(-not (Test-Path -LiteralPath $builtExe)){throw '编译输出缺少 击杀音效助手.exe'}

$runtimeCuda=Join-Path $root 'runtime\cuda'
$runtimeDml=Join-Path $root 'runtime\dml'
New-Item -ItemType Directory -Force -Path $runtimeCuda | Out-Null
$onnxNative=@('onnxruntime.dll','onnxruntime_providers_cuda.dll','onnxruntime_providers_shared.dll')

$managedTop=@('击杀音效助手.exe','击杀音效助手.exe.config')
$allowedOutput=@($onnxNative + @('onnxruntime_providers_tensorrt.dll'))
$unexpected=@(Get-ChildItem -LiteralPath $outDir -File | Where-Object {
    ($managedTop -notcontains $_.Name) -and
    ($allowedOutput -notcontains $_.Name) -and
    ($_.Extension -notin @('.lib','.pdb'))
})
if($unexpected.Count -gt 0){
    throw ('存在未嵌入且未被运行时处理的项目：' + (($unexpected | ForEach-Object { $_.Name }) -join ', ') + '；请检查 Costura 配置和依赖。')
}
$copied=0
foreach($name in $managedTop){
    $src=Join-Path $outDir $name
    if(-not (Test-Path -LiteralPath $src)){throw ('编译输出缺少：' + $name)}
    Copy-Item -LiteralPath $src -Destination (Join-Path $root $name) -Force
    $copied++
}
# Native ORT files live in runtime\cuda in the universal layout.  Old root
# copies must be removed or Windows would load them before runtime\dml.
foreach($n in $onnxNative){
    $src=Join-Path $outDir $n
    if(-not (Test-Path -LiteralPath $src)){throw ('编译输出缺少原生运行库：' + $n)}
    Copy-Item -LiteralPath $src -Destination (Join-Path $runtimeCuda $n) -Force
    $copied++
}
foreach($n in $onnxNative + @('onnxruntime_providers_tensorrt.dll')){
    $old=Join-Path $root $n
    if(Test-Path -LiteralPath $old){Remove-Item -LiteralPath $old -Force}
}
# Costura 已将托管依赖嵌入 exe；升级旧目录时清掉开始构建前遗留的根目录 DLL。
foreach($oldDll in $legacyRootDlls){
    if(Test-Path -LiteralPath $oldDll.FullName){Remove-Item -LiteralPath $oldDll.FullName -Force}
}
$remainingRootDlls=@(Get-ChildItem -LiteralPath $root -File -Filter '*.dll' -ErrorAction SilentlyContinue)
if($remainingRootDlls.Count -gt 0){
    throw ('根目录仍有未处理 DLL：' + (($remainingRootDlls | ForEach-Object { $_.Name }) -join ', '))
}

$yoloHash=(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'Yolo') -Recurse -Filter '*.cs' | Sort-Object FullName | ForEach-Object { (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }) -join ''
$info=[ordered]@{
    version='v2.7.1-performance'
    target_framework='net462'
    platform='x64'
    source_sha256=(Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
    yolo_sources_sha256=$yoloHash
    csproj_sha256=(Get-FileHash -LiteralPath $project -Algorithm SHA256).Hash
    exe_sha256=(Get-FileHash -LiteralPath $builtExe -Algorithm SHA256).Hash
    build_sha256=(Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256).Hash
    copied_files=$copied
    root_dll_count=$remainingRootDlls.Count
    note='v2.7.1-performance：截图速率 0~240fps 滑条与不限/30/60/120fps 快捷按钮；自适应抓屏、DXGI Desktop Duplication + GDI CaptureBlt 回退、帧变化跳过、后台日志/GC、音效库监视。托管 DLL（含 SharpDX）已由 Costura 嵌入 exe；根目录不再放托管 DLL。保留 击杀音效助手.exe.config 以提供 .NET Framework 绑定重定向。原生 ONNX Runtime 位于 runtime\cuda，DirectML 原生文件位于 runtime\dml。config.ini、models、音效库不覆盖。'
}
$info | ConvertTo-Json | Set-Content -LiteralPath $infoPath -Encoding UTF8
if(-not (Test-Path -LiteralPath (Join-Path $runtimeDml 'onnxruntime.dll'))){
    Write-Output ('提示：尚未找到 ' + $runtimeDml + ' 的 DirectML 运行库；通用 GPU 版需从完整 Release 便携包复制该目录。')
}
Write-Output ('编译完成：' + $copied + ' 个入口/原生文件已更新；根目录 DLL=' + $remainingRootDlls.Count + '；CUDA 原生目录=' + $runtimeCuda + '；模型位于 models\crosshair_yolov8n.onnx 与 models\crosshair_yolo11s.onnx，可在识别页切换。')
