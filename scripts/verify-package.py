#!/usr/bin/env python3
"""GPT-6：最终发布包隔离验收，使用标准库，不安装Python依赖或修改全局环境。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import time


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("executable", type=Path)
    parser.add_argument("--stress-files", type=int, default=10000)
    parser.add_argument("--allow-non-win64", action="store_true")
    args = parser.parse_args()
    if not args.allow_non_win64:
        parser.error("默认仅测试win64；用户明确要求其他平台后才可指定--allow-non-win64")
    import resource
    executable = args.executable.resolve()
    version = subprocess.check_output([str(executable), "--version"], text=True).strip()

    def emit(**item):
        print(json.dumps(item, ensure_ascii=False), flush=True)

    def digest(path):
        return hashlib.sha256(path.read_bytes()).hexdigest()

    with tempfile.TemporaryDirectory(prefix="bc-package-verify-") as temporary:
        root = Path(temporary)
        environment = os.environ.copy()
        home = root / "fresh-home"
        home.mkdir()
        environment["HOME"] = str(home)
        environment.pop("XDG_DATA_HOME", None)
        environment["XDG_CONFIG_HOME"] = str(root / "fresh-config")
        environment.pop("BATCHCOMPRESS_7ZZ_PATH", None)
        environment.pop("BATCHCOMPRESS_RAR_PATH", None)

        def invoke(*values, expected=0):
            process = subprocess.run([str(executable), *map(str, values)], env=environment,
                                     text=True, capture_output=True, timeout=180)
            if process.returncode != expected:
                raise RuntimeError(f"exit={process.returncode}, expected={expected}: {process.stderr[-2000:]}")
            return process

        source = root / "中文 空格.txt"
        source.write_text("最终包真实内容\n", encoding="utf-8")
        formats = ["7z", "zip"]
        if (executable.parent / "tools/rarLinux/rar").is_file():
            formats.append("rar")
        for fmt in formats:
            source.write_text("最终包真实内容 " + fmt, encoding="utf-8")
            os.utime(source, (time.time(), time.time()))
            output = root / ("archives-" + fmt)
            extracted = root / ("extracted-" + fmt)
            invoke("compress", "--input", source, "--output", output, "--format", fmt,
                   "--no-random-password", "--test", "--quiet")
            archive = output / (source.name + "." + fmt)
            invoke("extract", "--input", archive, "--output", extracted, "--format", fmt,
                   "--no-random-password", "--strict-extract", "--quiet")
            assert digest(source) == digest(extracted / source.name)
            target = extracted / source.name
            target.write_text("target is newer", encoding="utf-8")
            future = time.time() + 604800
            os.utime(target, (future, future))
            invoke("extract", "--input", archive, "--output", extracted, "--format", fmt,
                   "--existing", "update", "--no-random-password", "--quiet")
            assert target.read_text(encoding="utf-8") == "target is newer"
            assert not list(extracted.glob("*_1*"))
            source.write_text("updated latest input " + fmt, encoding="utf-8")
            newest = time.time() + 691200
            os.utime(source, (newest, newest))
            invoke("compress", "--input", source, "--output", output, "--format", fmt,
                   "--existing", "update", "--no-random-password", "--quiet")
            invoke("extract", "--input", archive, "--output", extracted, "--format", fmt,
                   "--existing", "update", "--no-random-password", "--quiet")
            assert digest(source) == digest(target)
            emit(scenario="format-roundtrip-update", format=fmt, success=True)

        registry = home / ".local/share/BatchCompress/ExtractionRecovery"
        assert registry.is_dir() and not list(registry.iterdir())
        emit(scenario="fresh-account-default-data", success=True)
        volume = root / "volume"
        volume.mkdir()
        primary, victim = volume / "data.txt", volume / "data.txt.7z.001"
        primary.write_text("first input", encoding="utf-8")
        victim.write_text("second protected input", encoding="utf-8")
        before = digest(victim)
        invoke("compress", "--input", primary, victim, "--output", volume, "--format", "7z",
               "--volume-size", "1", "--volume-unit", "k", "--existing", "overwrite",
               "--no-random-password", "--delete-source", "--quiet", expected=1)
        assert primary.exists() and before == digest(victim)
        emit(scenario="volume-source-protection", success=True)
        parent = root / "parent"
        parent.mkdir()
        child = parent / "child.txt"
        child.write_text("nested source", encoding="utf-8")
        invoke("compress", "--input", parent, child, "--output", root / "nested-output", "--format", "7z",
               "--delete-source", "--no-random-password", "--quiet", expected=1)
        assert child.exists() and not (root / "nested-output").exists()
        emit(scenario="nested-source-protection", success=True)
        invoke("compress", "--input", source, root / "missing.txt", "--output", root / "missing-output",
               "--format", "7z", "--no-random-password", "--quiet", expected=1)
        if args.stress_files:
            stress = root / "stress"
            stress.mkdir()
            for index in range(args.stress_files):
                (stress / f"{index}.txt").write_text(f"payload {index}", encoding="utf-8")
            start = time.monotonic()
            invoke("compress", "--input", stress, "--output", root / "stress-archives", "--format", "7z",
                   "--no-random-password", "--quiet")
            invoke("extract", "--input", root / "stress-archives/stress.7z", "--output", root / "stress-extract",
                   "--format", "7z", "--no-random-password", "--strict-extract", "--quiet")
            results = root / "stress-extract/stress"
            assert len(list(results.iterdir())) == args.stress_files
            for original in stress.iterdir():
                assert digest(original) == digest(results / original.name)
            emit(scenario="small-files", files=args.stress_files, seconds=round(time.monotonic()-start, 3),
                 childPeakRssKiB=resource.getrusage(resource.RUSAGE_CHILDREN).ru_maxrss, success=True)
        emit(scenario="package-acceptance", version=version, success=True)


if __name__ == "__main__":
    main()
