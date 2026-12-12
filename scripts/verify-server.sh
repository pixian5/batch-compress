#!/usr/bin/env bash
set -euo pipefail
# GPT-6, 2026-12-13：仅在SSH服务器独立工作区构建测试，禁止从WSL调用。
[[ "${BATCHCOMPRESS_EXPLICIT_NONWIN64_TEST:-}" == 1 ]] || { echo '默认仅测试win64；其他平台需要用户明确要求' >&2; exit 2; }
workspace="${1:?usage: verify-server.sh WORKSPACE [SDK_DIRECTORY]}"
sdk="${2:-$workspace/sdk}"
case "$(uname -r)" in *[Mm]icrosoft*|*[Ww][Ss][Ll]*) echo 'WSL测试被项目规则禁止' >&2; exit 2 ;; esac
workspace="$(cd "$workspace" && pwd)"
repo="$workspace/source"
[[ -f "$repo/BatchCompress.Avalonia.csproj" ]] || { echo 'isolated source directory missing' >&2; exit 2; }
export DOTNET_ROOT="$sdk"
export PATH="$sdk:$PATH"
export DOTNET_CLI_HOME="$workspace/dotnet-home"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
export NUGET_PACKAGES="$workspace/packages"
export XDG_CONFIG_HOME="$workspace/test-config"
export XDG_DATA_HOME="$workspace/test-data"
export TMPDIR="$workspace/tmp"
if [[ ! -x "$workspace/.venv/bin/python" ]]; then python3 -m venv --without-pip "$workspace/.venv"; fi
source "$workspace/.venv/bin/activate"
mkdir -p "$TMPDIR" "$XDG_CONFIG_HOME"
case "$(uname -m)" in x86_64) arch=x64 ;; aarch64|arm64) arch=arm64 ;; *) echo 'unsupported server architecture' >&2; exit 2 ;; esac
export BATCHCOMPRESS_7ZZ_PATH="$repo/tools/7zip/linux-$arch/7zz"
if [[ "$arch" == x64 ]]; then export BATCHCOMPRESS_RAR_PATH="$repo/tools/rarLinux/rar"; chmod +x "$BATCHCOMPRESS_RAR_PATH"; fi
chmod +x "$BATCHCOMPRESS_7ZZ_PATH"
cd "$repo"
printf 'server=%s architecture=%s version=%s\n' "$(uname -sr)" "$arch" "$(cat VERSION)"
dotnet --version
dotnet build BatchCompress.Avalonia.sln -c Release --nologo --disable-build-servers > "$workspace/build.log" 2>&1
tail -n 7 "$workspace/build.log"
dotnet run --project BatchCompress.Avalonia.Tests/BatchCompress.Avalonia.Tests.csproj -c Release --no-build > "$workspace/tests.log" 2>&1
tail -n 12 "$workspace/tests.log"
dotnet run --project BatchCompress.Avalonia.UiTests/BatchCompress.Avalonia.UiTests.csproj -c Release --no-build > "$workspace/ui-tests.log" 2>&1
cat "$workspace/ui-tests.log"
printf 'PASS server native build and tests\n'
