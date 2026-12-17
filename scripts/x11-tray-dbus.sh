#!/usr/bin/env bash
# GPT-6：在隔离 Xvfb 与 D-Bus 会话中验收真实托盘交互，不注入鼠标键盘事件。
# 仅限已授权 Linux x64 服务器，禁止在本机或 WSL 运行。
set -euo pipefail
root="${1:?用法: x11-tray-dbus.sh <服务器工作目录> [显示编号]}"
display="${2:-:137}"
sdk="${DOTNET_ROOT:-/home/ubuntu/.cache/batchcompress-0844/sdk}"
dll="$root/source/BatchCompress.Avalonia.UiTests/bin/Release/net11.0/BatchCompress.Avalonia.UiTests.dll"
out="$root/tray-dbus"
rm -rf "$out"
dbus-run-session -- bash -c '
set -u
Xvfb '"$display"' -screen 0 1600x1000x24 -nolisten tcp >/tmp/bc-xvfb-tray.log 2>&1 &
xvfb=$!
trap "kill $xvfb 2>/dev/null || true" EXIT
sleep 1
export DISPLAY='"$display"'
export BATCHCOMPRESS_TEST_VIRTUAL_DISPLAY=1
export DOTNET_ROOT='"$sdk"'
"$DOTNET_ROOT/dotnet" "'"$dll"'" --x11-tray-probe "'"$out"'" >/tmp/bc-tray-probe.log 2>&1 &
probe=$!
"$DOTNET_ROOT/dotnet" "'"$dll"'" --x11-tray-host "'"$out"'"
wait "$probe"
'
echo "=== host-result.json"
cat "$out/host-result.json"
echo
echo "=== state.json after menu hide/show"
cat "$out/state.json"
echo
echo "=== exit-requested.json"
cat "$out/exit-requested.json"
echo
echo "=== result.json"
cat "$out/result.json"
echo
