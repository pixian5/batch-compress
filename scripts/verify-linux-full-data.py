#!/usr/bin/env python3
"""GPT-6：使用项目虚拟环境验证已授权Linux x64服务器的最终包，不依赖第三方Python库。"""
import argparse
import os
from pathlib import Path
import platform
import stat
import struct
import subprocess
import tempfile


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("executable", type=Path)
    parser.add_argument("--allow-non-win64", action="store_true")
    args = parser.parse_args()
    if not args.allow_non_win64 or platform.system() != "Linux" or platform.machine() != "x86_64":
        parser.error("只允许已明确授权的Linux x64服务器")
    if "microsoft" in platform.release().lower():
        parser.error("本项目禁止WSL测试")
    executable = args.executable.resolve()
    passed = 0

    def check(value, name):
        nonlocal passed
        if not value:
            raise AssertionError(name)
        passed += 1
        print("PASS " + name, flush=True)

    def metadata(path):
        info = path.stat()
        return (info.st_uid, info.st_gid, stat.S_IMODE(info.st_mode),
                {name: os.getxattr(path, name) for name in os.listxattr(path)})

    with tempfile.TemporaryDirectory(prefix="bc-full-data-final-") as temporary:
        root = Path(temporary)
        env = os.environ.copy()
        env["XDG_DATA_HOME"] = str(root / "data")
        env["XDG_CONFIG_HOME"] = str(root / "config")

        def invoke(*values, expected=0):
            process = subprocess.run([str(executable), *map(str, values)], env=env,
                                     capture_output=True, text=True, timeout=120)
            if process.returncode != expected:
                raise RuntimeError(f"exit={process.returncode}, expected={expected}: {process.stdout[-2000:]} {process.stderr[-2000:]}")
            return process.stdout.strip()

        check(invoke("--version").startswith("BatchCompress.Avalonia "), "最终包可独立启动")
        tree = root / "中文 空格"
        empty = tree / "empty"
        empty.mkdir(parents=True)
        file = tree / "item.txt"
        file.write_bytes(b"main-content")
        os.chmod(tree, 0o750)
        os.chmod(file, 0o640)
        os.setxattr(file, "user.test", bytes([0, 10, 255]))
        os.setxattr(empty, "user.directory", b"directory-value")
        # 二进制POSIX ACL：命名用户65534、mask；同时检验目录默认ACL。
        entries = [(1, 6, 0xffffffff), (2, 4, 65534), (4, 4, 0xffffffff), (16, 4, 0xffffffff), (32, 0, 0xffffffff)]
        acl = struct.pack("<I", 2) + b"".join(struct.pack("<HHI", *entry) for entry in entries)
        os.setxattr(file, "system.posix_acl_access", acl)
        os.setxattr(empty, "system.posix_acl_default", acl)
        expected = {path.relative_to(tree): metadata(path) for path in (tree, empty, file)}
        output = root / "archives"
        invoke("compress", "--input", tree, "--output", output, "--format", "tar", "--preserve-full-data",
               "--no-random-password", "--no-add-enclosures", "--existing", "overwrite", "--test", "--delete-source", "--quiet")
        archive = output / (tree.name + ".tar")
        check(archive.is_file() and not tree.exists(), "权限与扩展属性收入后删除来源")
        conflict = root / "conflict"
        conflict.mkdir()
        (conflict / tree.name).write_text("occupied")
        invoke("extract", "--input", archive, "--output", conflict, "--format", "tar", "--preserve-full-data",
               "--no-random-password", "--existing", "overwrite", "--delete-source", "--quiet", expected=1)
        check(archive.is_file() and (conflict / tree.name).read_text() == "occupied", "目标冲突保留归档与既有文件")
        restored = root / "restored"
        invoke("extract", "--input", archive, "--output", restored, "--format", "tar", "--preserve-full-data",
               "--no-random-password", "--existing", "overwrite", "--delete-source", "--quiet")
        target = restored / tree.name
        check(not archive.exists(), "最终提取证明通过后删除归档")
        check((target / "item.txt").read_bytes() == b"main-content", "主数据一致")
        for relative, expected_metadata in expected.items():
            check(metadata(target / relative) == expected_metadata, "所有者权限ACL扩展属性一致：" + str(relative))
        invoke("compress", "--input", target, "--output", root / "invalid", "--format", "zip", "--preserve-full-data",
               "--no-random-password", "--quiet", expected=2)
        check(not (root / "invalid").exists(), "不支持格式在预检拒绝且零输出")

        # 在原目录已有默认 ACL、文件已有访问 ACL 的条件下锁定写入位，验证只读往返。
        os.setxattr(target, "user.readonly", bytes([0, 10, 255]))
        os.setxattr(target / "empty", "user.zero", b"")
        os.chmod(target / "item.txt", 0o440)
        os.chmod(target / "empty", 0o550)
        os.chmod(target, 0o550)
        try:
            readonly = {rel: metadata(target / rel) for rel in expected}
            packages = root / "readonly-packages"
            options = ("--format", "tar", "--preserve-full-data", "--no-random-password", "--quiet")
            invoke("compress", "--input", target, "--output", packages, *options, "--test")
            packed = packages / (target.name + ".tar")
            check(packed.is_file() and all(metadata(target / rel) == value for rel, value in readonly.items()),
                  "只读文件与目录归档后保留原件权限和属性")
            result = root / "readonly-restore"
            invoke("extract", "--input", packed, "--output", result, *options, "--strict-extract", "--delete-source")
            check(not packed.exists() and (result / target.name / "item.txt").read_bytes() == b"main-content",
                  "只读目录严格提取后删除归档")
            for rel, value in readonly.items():
                check(metadata(result / target.name / rel) == value, "只读权限、访问控制和用户属性一致：" + str(rel))
            check(not list(root.rglob(".batchcompress-extract-*")), "只读解压无暂存残留")
        finally:
            # 仅在验收结束后恢复本次临时目录的清理权限。
            for directory in (target, root / "readonly-restore" / target.name):
                if directory.is_dir():
                    os.chmod(directory, 0o700)
                    if (directory / "empty").is_dir():
                        os.chmod(directory / "empty", 0o700)
    print(f"最终Linux包扩展数据与访问权限验收：{passed} 项通过。", flush=True)


if __name__ == "__main__":
    main()
