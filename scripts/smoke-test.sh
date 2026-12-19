#!/usr/bin/env bash
# Antigravity, 2026-11-04：批次 10——快速全功能冒烟自检脚本。
# 在 5 秒内完成 Release 构建、全量单元测试、多语言 CLI 帮助、参数校验与打包检查。
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

VERSION="$(tr -d ' \r\n' < "$ROOT/VERSION")"
echo "== BatchCompress.Avalonia v${VERSION} 快速冒烟自检 =="

echo "1. 编译验证 (Release)..."
dotnet build BatchCompress.Avalonia.sln -c Release --nologo > /dev/null

echo "2. 单元与表征测试套件..."
dotnet run -c Release --project BatchCompress.Avalonia.Tests/BatchCompress.Avalonia.Tests.csproj --nologo > /dev/null

APP_CMD="dotnet run -c Release --no-build --"

echo "3. 命令行版本与帮助冒烟..."
cli_version=$($APP_CMD --version)
if [[ "$cli_version" != "BatchCompress.Avalonia $VERSION" ]]; then
  echo "Error: Version mismatch. Expected 'BatchCompress.Avalonia $VERSION', got '$cli_version'"
  exit 1
fi

# 检查多语言帮助文案
$APP_CMD --help > /dev/null
$APP_CMD --lang en --help > /dev/null
$APP_CMD --lang ja --help > /dev/null
$APP_CMD --lang de --help > /dev/null
$APP_CMD --lang zh-TW --help > /dev/null

echo "4. 参数异常路径阻断验证..."
expect_exit_code() {
  local expected="$1" label="$2" actual
  shift 2
  if "$@" 2> /dev/null; then actual=0; else actual=$?; fi
  if [[ "$actual" -ne "$expected" ]]; then
    echo "Error: Expected $label to exit with code $expected, got $actual"
    exit 1
  fi
}

# 参数错误必须精确返回约定的退出码 2。
expect_exit_code 2 '--lang fr' dotnet run -c Release --no-build -- --lang fr
expect_exit_code 2 '--concurrency 0' dotnet run -c Release --no-build -- --concurrency 0
expect_exit_code 2 '--log-retention-days 0' dotnet run -c Release --no-build -- --log-retention-days 0

echo "5. 打包脚本自检..."
bash scripts/package-all.sh --check > /dev/null

echo "== 全部冒烟检查通过 (PASS) =="
