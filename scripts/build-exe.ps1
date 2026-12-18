# 在 Windows 上打包 chattop 客户端为 EXE
# 用法（PowerShell）：  .\scripts\build-exe.ps1
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src\ChatTop.Client\ChatTop.Client.csproj"
$out = Join-Path $root "publish\win-x64"

Write-Host "== 打包自包含单文件 chattop.exe（体积大，但对方无需装 .NET）==" -ForegroundColor Cyan
dotnet publish $project -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -o $out

Write-Host "== 打包依赖框架版（约 1MB，需要装 .NET 8 Desktop Runtime）==" -ForegroundColor Cyan
dotnet publish $project -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true `
    -o (Join-Path $root "publish\win-x64-framework")

Write-Host ""
Write-Host "完成：" -ForegroundColor Green
Get-ChildItem $out -Filter *.exe | ForEach-Object { Write-Host ("  " + $_.FullName + "  " + [math]::Round($_.Length / 1MB, 1) + " MB") }
