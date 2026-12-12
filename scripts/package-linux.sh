#!/usr/bin/env bash
set -euo pipefail

# GLM-5.3, 2026-11-04：批次 6——Linux 便携版打包（linux-x64 / linux-arm64 自包含 tar.gz）。
# Gemini-4-Neon, 2026-12-07：批次 50——扩展 --arch x64|arm64 并修正 RAR 包文件计数笔误。
# 可在任意支持 .NET SDK 的 Unix 环境交叉打包。tar.gz 内容包含：
# - 主程序（自包含单文件，无需安装 .NET 运行时）；
# - 官方 7-Zip（tools/7zip/linux-x64 或 tools/7zip/linux-arm64，csproj 按 RID 自动复制）；
# - 仅 x64（非 --no-rar）：官方完整未修改 RAR Linux x64 分发包（tools/rarLinux 全部 11 个文件——许可第 3a 条
#   要求整包携带，不得只挑二进制；详见 docs/20260929-2351 RAR 许可风险说明“已落实方案 B”）；
#   arm64 仅携带 7zz（RAR 官方未提供 Linux arm64 分发包，解压 RAR 自动回退至 7zz）；
# - MIT LICENSE。
# 产物名与根目录 VERSION 严格绑定：BatchCompress.Avalonia_<版本>_linux-<arch>.tar.gz。
# 用法：package-linux.sh [--dist|--check] [--arch x64|arm64] [--no-rar]；默认 dist / x64。
repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
mode="--dist"
arch="x64"
no_rar=0

usage() {
  echo "usage: package-linux.sh [--dist|--check] [--arch x64|arm64] [--no-rar]" >&2
  exit 2
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --check) mode="--check"; shift ;;
    --dist) mode="--dist"; shift ;;
    --no-rar) no_rar=1; shift ;;
    --arch)
      [[ $# -ge 2 ]] || usage
      arch="$2"
      shift 2
      ;;
    --arch=*)
      arch="${1#--arch=}"
      shift
      ;;
    *)
      usage
      ;;
  esac
done

case "$arch" in
  x64|arm64) ;;
  *)
    echo "unsupported linux arch: $arch (expected x64 or arm64)" >&2
    exit 2
    ;;
esac

if [[ "$arch" == "arm64" ]]; then
  no_rar=1
fi

rid="linux-${arch}"
sevenzip_rel="tools/7zip/${rid}/7zz"

if [[ "$mode" == "--check" ]]; then
  command -v dotnet >/dev/null 2>&1 || { echo "check failed: dotnet missing" >&2; exit 1; }
  [[ -f "$repo_root/VERSION" ]] || { echo "check failed: VERSION missing" >&2; exit 1; }
  if [[ "$no_rar" == 0 ]]; then
    for f in rar unrar license.txt readme.txt; do
      [[ -f "$repo_root/tools/rarLinux/$f" ]] || { echo "check failed: tools/rarLinux/$f missing" >&2; exit 1; }
    done
  fi
  [[ -f "$repo_root/$sevenzip_rel" ]] || { echo "check failed: $sevenzip_rel missing" >&2; exit 1; }
  echo "check ok: dotnet/VERSION/7zip ready (arch=$arch, no_rar=$no_rar)"
  exit 0
fi

app_version="$(tr -d '[:space:]' < "$repo_root/VERSION")"
if [[ -z "$app_version" ]]; then
  echo "empty version file: $repo_root/VERSION" >&2
  exit 1
fi

dist_dir="${BATCHCOMPRESS_DIST_DIR:-$repo_root/.artifacts/dist}"
publish_dir="$repo_root/.artifacts/${rid}-publish"
stage_root="$dist_dir/stage-${rid}"
if [[ "$arch" == "x64" && "$no_rar" == 1 ]]; then
  archive_path="$dist_dir/BatchCompress.Avalonia_${app_version}_${rid}-no-rar.tar.gz"
else
  archive_path="$dist_dir/BatchCompress.Avalonia_${app_version}_${rid}.tar.gz"
fi

# 自包含单文件发布：csproj 的 RID 条件会把对应平台的 7zz 与（仅 x64）tools/rarLinux/**
# 整体复制进产物（Content 项），脚本只做存在性核验，不自行挑选文件。
dotnet publish "$repo_root/BatchCompress.Avalonia.csproj" -c Release -r "$rid" \
  --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -o "$publish_dir" --nologo

if [[ ! -f "$publish_dir/BatchCompress.Avalonia" ]]; then
  echo "publish output missing executable: $publish_dir/BatchCompress.Avalonia" >&2
  exit 1
fi
if [[ ! -f "$publish_dir/$sevenzip_rel" ]]; then
  echo "publish output missing bundled tool file: $publish_dir/$sevenzip_rel" >&2
  exit 1
fi
if [[ "$arch" == "x64" ]]; then
  for f in "tools/rarLinux/rar" "tools/rarLinux/unrar" "tools/rarLinux/license.txt"; do
    if [[ ! -f "$publish_dir/$f" ]]; then
      echo "publish output missing bundled tool file: $publish_dir/$f" >&2
      exit 1
    fi
  done
fi

rm -rf "$stage_root"
mkdir -p "$stage_root/BatchCompress.Avalonia"
cp "$publish_dir/BatchCompress.Avalonia" "$stage_root/BatchCompress.Avalonia/"
chmod +x "$stage_root/BatchCompress.Avalonia/BatchCompress.Avalonia"
cp -R "$publish_dir/tools" "$stage_root/BatchCompress.Avalonia/tools"
# GPT-6：Windows上传源码不保留执行位，所有目标架构的随包工具必须显式赋权。
chmod +x "$stage_root/BatchCompress.Avalonia/$sevenzip_rel"
if [[ "$no_rar" == 0 ]]; then
  chmod +x "$stage_root/BatchCompress.Avalonia/tools/rarLinux/rar" "$stage_root/BatchCompress.Avalonia/tools/rarLinux/unrar"
fi
if [[ "$no_rar" == 1 ]]; then
  rm -rf "$stage_root/BatchCompress.Avalonia/tools/rarLinux"
  if [[ "$arch" == "x64" ]]; then
    echo "Stripped tools/rarLinux for --no-rar distribution"
  fi
fi
cp "$repo_root/LICENSE" "$stage_root/BatchCompress.Avalonia/"
rm -f "$archive_path"
(cd "$stage_root" && tar -czf "../${archive_path##*/}" "BatchCompress.Avalonia")
rm -rf "$stage_root" "$publish_dir"
if [[ ! -f "$archive_path" ]]; then
  echo "archive packaging failed: $archive_path" >&2
  exit 1
fi
echo "Packaged: $archive_path (v$app_version)"
