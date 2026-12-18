#!/usr/bin/env bash
# 本机启动服务端（调试用）：没有 Supabase / EmailJS 时会退化成内存存储 + 验证码打到控制台
# 用法：  ./scripts/run-server.sh
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"

export CHATTOP_DEV=1
export PORT="${PORT:-5000}"
export CHATTOP_SECRET="${CHATTOP_SECRET:-chattop-local-dev-secret}"

echo "服务端：http://127.0.0.1:$PORT"
echo "安全中心：http://127.0.0.1:$PORT/security"
echo "（DEV 模式下验证码会打印在本终端）"
dotnet run --project src/ChatTop.Server/ChatTop.Server.csproj
