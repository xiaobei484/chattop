#!/usr/bin/env bash
# 在 Linux / macOS 上交叉编译 Windows 客户端（需要 .NET 8 SDK）
# 用法：  ./scripts/build-exe.sh
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
project="$root/src/ChatTop.Client/ChatTop.Client.csproj"

echo "== 自包含单文件 EXE（推荐发给朋友）=="
dotnet publish "$project" -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true \
  -p:EnableWindowsTargeting=true \
  -o "$root/publish/win-x64"

echo "== 依赖框架版（体积小，需 .NET 8 Desktop Runtime）=="
dotnet publish "$project" -c Release -r win-x64 --self-contained false \
  -p:PublishSingleFile=true \
  -p:EnableWindowsTargeting=true \
  -o "$root/publish/win-x64-framework"

ls -lh "$root/publish/win-x64"/*.exe
