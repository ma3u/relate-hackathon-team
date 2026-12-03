#!/usr/bin/env python3
"""Build librelate_ffi.so for Android (arm64-v8a & x86_64) from vendored/locked Relate sources."""
from __future__ import annotations

import argparse
import os
import shutil
import subprocess
import sys
from pathlib import Path

DEFAULT_RELATE_SRC = Path(r"c:\Users\tarun\Documents\Codex\2026-11-30\new-chat\work\relate-src")
DEFAULT_RUST = Path(r"c:\Users\tarun\Documents\Codex\2026-11-30\new-chat\work\rust\1.99.1")
DEFAULT_CARGO_HOME = Path(r"c:\Users\tarun\Documents\Codex\2026-11-30\new-chat\work\rust\cargo-home")
DEFAULT_NDK = Path(r"c:\Users\tarun\Documents\Codex\2026-11-30\new-chat\work\android-sdk\ndk\27.3.13750724")

TARGETS = [
    ("aarch64-linux-android", "arm64-v8a", "aarch64-linux-android28-clang"),
    ("x86_64-linux-android", "x86_64", "x86_64-linux-android28-clang"),
]


def main() -> int:
    parser = argparse.ArgumentParser(description="Compile Relate C FFI (.so) for Android ABIs")
    parser.add_argument("--relate-src", type=Path, default=DEFAULT_RELATE_SRC)
    parser.add_argument("--rust", type=Path, default=DEFAULT_RUST)
    parser.add_argument("--cargo-home", type=Path, default=DEFAULT_CARGO_HOME)
    parser.add_argument("--ndk", type=Path, default=DEFAULT_NDK)
    parser.add_argument("--offline", action="store_true")
    args = parser.parse_args()

    script_dir = Path(__file__).resolve().parent
    android_root = script_dir.parent
    jni_libs = android_root / "relate-android" / "src" / "main" / "jniLibs"
    cpp_include = android_root / "relate-android" / "src" / "main" / "cpp" / "include"

    cargo_exe = args.rust / "bin" / ("cargo.exe" if os.name == "nt" else "cargo")
    rustc_exe = args.rust / "bin" / ("rustc.exe" if os.name == "nt" else "rustc")
    if not cargo_exe.is_file():
        raise FileNotFoundError(f"Cargo not found at {cargo_exe}")
    if not (args.relate_src / "Cargo.toml").is_file():
        raise FileNotFoundError(f"Relate Cargo.toml not found under {args.relate_src}")

    host_tag = "windows-x86_64" if os.name == "nt" else ("darwin-x86_64" if sys.platform == "darwin" else "linux-x86_64")
    llvm_bin = args.ndk / "toolchains" / "llvm" / "prebuilt" / host_tag / "bin"
    if not llvm_bin.is_dir():
        raise FileNotFoundError(f"NDK llvm bin dir not found at {llvm_bin}")

    env = os.environ.copy()
    env["RELATE_TELEMETRY"] = "0"
    env["DO_NOT_TRACK"] = "1"
    env["CARGO_HOME"] = str(args.cargo_home)
    env["RUSTC"] = str(rustc_exe)

    self_contained = args.rust / "lib" / "rustlib" / "x86_64-pc-windows-gnu" / "bin" / "self-contained"
    extra_paths = [str(args.rust / "bin")]
    if self_contained.is_dir():
        extra_paths.append(str(self_contained))
        host_cc = self_contained / "x86_64-w64-mingw32-gcc.exe"
        if host_cc.is_file():
            env["HOST_CC"] = str(host_cc)
            env["CC_x86_64_pc_windows_gnu"] = str(host_cc)
            env["CARGO_TARGET_X86_64_PC_WINDOWS_GNU_LINKER"] = str(host_cc)
    env["PATH"] = os.pathsep.join(extra_paths + [env.get("PATH", "")])

    ar = str(llvm_bin / ("llvm-ar.exe" if os.name == "nt" else "llvm-ar"))
    ranlib = str(llvm_bin / ("llvm-ranlib.exe" if os.name == "nt" else "llvm-ranlib"))

    cpp_include.mkdir(parents=True, exist_ok=True)
    shutil.copy2(args.relate_src / "surfaces" / "relate-ffi" / "include" / "relate.h", cpp_include / "relate.h")

    for triple, abi, cc_stem in TARGETS:
        ext = ".cmd" if os.name == "nt" else ""
        cc = str(llvm_bin / f"{cc_stem}{ext}")
        cxx = str(llvm_bin / f"{cc_stem}++{ext}")
        triple_env = triple.replace("-", "_")
        triple_upper = triple_env.upper()

        env[f"CC_{triple_env}"] = cc
        env[f"CXX_{triple_env}"] = cxx
        env[f"AR_{triple_env}"] = ar
        env[f"RANLIB_{triple_env}"] = ranlib
        env[f"CARGO_TARGET_{triple_upper}_LINKER"] = cc
        env[f"CARGO_TARGET_{triple_upper}_AR"] = ar
        env[f"CARGO_TARGET_{triple_upper}_RUSTFLAGS"] = (
            "-C link-arg=-Wl,-soname,librelate_ffi.so -C link-arg=-Wl,-z,max-page-size=16384"
        )

        cmd = [
            str(cargo_exe),
            "build",
            "--manifest-path",
            str(args.relate_src / "Cargo.toml"),
            "-p",
            "relate-ffi",
            "--release",
            "--locked",
            "--target",
            triple,
        ]
        if args.offline:
            cmd.append("--offline")

        print(f"Building librelate_ffi.so for {triple} ({abi})...", flush=True)
        proc = subprocess.run(cmd, env=env)
        if proc.returncode != 0:
            return proc.returncode

        built = args.relate_src / "target" / triple / "release" / "librelate_ffi.so"
        if not built.is_file():
            raise FileNotFoundError(f"Expected built library missing: {built}")

        out_dir = jni_libs / abi
        out_dir.mkdir(parents=True, exist_ok=True)
        out_so = out_dir / "librelate_ffi.so"
        shutil.copy2(built, out_so)
        print(f"Staged {out_so} ({out_so.stat().st_size:,} bytes)", flush=True)

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
