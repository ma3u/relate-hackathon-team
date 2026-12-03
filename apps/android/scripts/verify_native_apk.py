#!/usr/bin/env python3
"""Verify Android native libraries, 16 KB ELF page alignment, and APK packaging."""

from __future__ import annotations

import argparse
import os
import shutil
import struct
import subprocess
import sys
import zipfile
from pathlib import Path

ANDROID_ROOT = Path(__file__).resolve().parent.parent
APP_APK = ANDROID_ROOT / "app" / "build" / "outputs" / "apk" / "debug" / "app-debug.apk"
RELEASE_UNSIGNED_APK = ANDROID_ROOT / "app" / "build" / "outputs" / "apk" / "release" / "app-release-unsigned.apk"
RELEASE_SIGNED_APK = ANDROID_ROOT / "app" / "build" / "outputs" / "apk" / "release" / "app-release.apk"
TEST_APK = (
    ANDROID_ROOT
    / "app"
    / "build"
    / "outputs"
    / "apk"
    / "androidTest"
    / "debug"
    / "app-debug-androidTest.apk"
)

EXPECTED_ABIS = ("arm64-v8a", "x86_64")
EXPECTED_LIBS = ("librelate_ffi.so", "libklarbefund_jni.so")
PAGE_SIZE_16K = 16384


def check_elf64_16k_alignment(elf_bytes: bytes, label: str) -> list[int]:
    """Return all PT_LOAD alignments after validating >= 16 KB page alignment."""
    if len(elf_bytes) < 64 or elf_bytes[:4] != b"\x7fELF":
        raise AssertionError(f"{label}: invalid ELF magic")
    elf_class = elf_bytes[4]
    elf_data = elf_bytes[5]
    if elf_class != 2 or elf_data != 1:
        raise AssertionError(f"{label}: expected 64-bit little-endian ELF (got class={elf_class}, data={elf_data})")

    e_phoff, = struct.unpack_from("<Q", elf_bytes, 32)
    e_phentsize, e_phnum = struct.unpack_from("<HH", elf_bytes, 54)
    if e_phnum == 0:
        raise AssertionError(f"{label}: zero ELF program headers")

    alignments: list[int] = []
    for idx in range(e_phnum):
        off = e_phoff + idx * e_phentsize
        p_type, = struct.unpack_from("<I", elf_bytes, off)
        if p_type == 1:  # PT_LOAD
            p_align, = struct.unpack_from("<Q", elf_bytes, off + 48)
            alignments.append(p_align)
            if p_align < PAGE_SIZE_16K or (p_align % PAGE_SIZE_16K) != 0:
                raise AssertionError(
                    f"{label}: PT_LOAD[{idx}] p_align={p_align} is not 16 KB aligned"
                )
    if not alignments:
        raise AssertionError(f"{label}: no PT_LOAD segments found")
    return alignments


def zip_data_offset(zf: zipfile.ZipFile, info: zipfile.ZipInfo) -> int:
    """Compute exact byte offset of entry payload inside the APK zip file."""
    with open(zf.filename, "rb") as f:
        f.seek(info.header_offset)
        lfh = f.read(30)
        sig, _, _, _, _, _, _, _, _, fname_len, extra_len = struct.unpack("<IHHHHHIIIHH", lfh)
        if sig != 0x04034B50:
            raise AssertionError(f"Unexpected local file header signature 0x{sig:08x} for {info.filename}")
        return info.header_offset + 30 + fname_len + extra_len


def verify_app_apk(apk_path: Path) -> None:
    if not apk_path.is_file():
        raise FileNotFoundError(f"Missing APK: {apk_path}")

    with zipfile.ZipFile(apk_path, "r") as zf:
        names = set(zf.namelist())
        if "classes.dex" not in names and not any(n.startswith("classes") and n.endswith(".dex") for n in names):
            raise AssertionError(f"{apk_path}: missing classes*.dex")

        for abi in EXPECTED_ABIS:
            prefix = f"lib/{abi}/"
            abi_libs = sorted(n for n in names if n.startswith(prefix) and n.endswith(".so"))
            for lib in EXPECTED_LIBS:
                entry = f"{prefix}{lib}"
                if entry not in abi_libs:
                    raise AssertionError(f"{apk_path}: missing required native library {entry}")
            for entry in abi_libs:
                info = zf.getinfo(entry)
                if info.compress_type != zipfile.ZIP_STORED:
                    raise AssertionError(
                        f"{apk_path}: {entry} must be ZIP_STORED (uncompressed), got compress_type={info.compress_type}"
                    )
                data_off = zip_data_offset(zf, info)
                if data_off % PAGE_SIZE_16K != 0:
                    raise AssertionError(
                        f"{apk_path}: {entry} ZIP data offset {data_off} is not 16 KB aligned (mod 16384 = {data_off % PAGE_SIZE_16K})"
                    )
                aligns = check_elf64_16k_alignment(zf.read(entry), f"{apk_path.name}!{entry}")
                print(
                    f"[OK] {apk_path.name}: {entry} ({info.file_size:,} bytes, "
                    f"ZIP_STORED @ 0x{data_off:x} [16K aligned], PT_LOAD p_align={sorted(set(aligns))})"
                )

        required_resources = (
            "red/mabu/klarbefund/healthgraph/knowledge_data.json",
            "red/mabu/klarbefund/healthgraph/protocol_data.json",
            "red/mabu/klarbefund/healthgraph/anamnesis_data.json",
            "assets/fixtures/apple-health-weekly.json",
            "assets/fixtures/fhir/2026-03-12-labor-beispielstadt.json",
            "assets/fixtures/fhir/2026-06-10-praxis-muster.json",
            "assets/fixtures/fhir/2026-09-04-praxis-muster.json",
        )
        for res in required_resources:
            if res not in names:
                raise AssertionError(f"{apk_path}: missing required resource/asset {res}")
        if any(n.endswith(".py") for n in names if n.startswith("assets/fixtures/")):
            raise AssertionError(f"{apk_path}: Python script unexpectedly packaged under assets/fixtures/")
        print(f"[OK] {apk_path.name}: {len(required_resources)} knowledge & synthetic fixture resources verified")


def verify_test_apk(apk_path: Path) -> None:
    if not apk_path.is_file():
        raise FileNotFoundError(f"Missing instrumentation test APK: {apk_path}")
    with zipfile.ZipFile(apk_path, "r") as zf:
        names = zf.namelist()
        if not any(n.startswith("classes") and n.endswith(".dex") for n in names):
            raise AssertionError(f"{apk_path}: missing test DEX")
        print(f"[OK] {apk_path.name}: {apk_path.stat().st_size:,} bytes, {len(names)} entries")


def run_connected_tests(android_sdk: Path | None) -> int:
    adb = None
    if android_sdk:
        candidate = android_sdk / "platform-tools" / ("adb.exe" if os.name == "nt" else "adb")
        if candidate.is_file():
            adb = str(candidate)
    if not adb:
        adb = shutil.which("adb")
    if not adb:
        print("ERROR: adb not found. Set ANDROID_HOME or add platform-tools to PATH.", file=sys.stderr)
        return 2

    out = subprocess.check_output([adb, "devices"], text=True)
    devices = [line.split("\t")[0] for line in out.splitlines()[1:] if line.strip().endswith("\tdevice")]
    if not devices:
        print("ERROR: No online Android device/emulator detected via 'adb devices'.", file=sys.stderr)
        return 3

    print(f"Found device(s): {devices}")
    gradlew = ANDROID_ROOT / ("gradlew.bat" if os.name == "nt" else "gradlew")
    cmd = [str(gradlew), ":app:connectedDebugAndroidTest", "--no-daemon", "--console=plain"]
    return subprocess.call(cmd, cwd=str(ANDROID_ROOT))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--run-connected",
        action="store_true",
        help="Run :app:connectedDebugAndroidTest against an attached Android device or running emulator",
    )
    parser.add_argument(
        "--release",
        action="store_true",
        help="Also verify app-release.apk or app-release-unsigned.apk",
    )
    args = parser.parse_args()

    verify_app_apk(APP_APK)
    verify_test_apk(TEST_APK)
    if args.release:
        rel_apk = RELEASE_SIGNED_APK if RELEASE_SIGNED_APK.is_file() else RELEASE_UNSIGNED_APK
        verify_app_apk(rel_apk)

    if args.run_connected:
        sdk_env = os.environ.get("ANDROID_HOME") or os.environ.get("ANDROID_SDK_ROOT")
        return run_connected_tests(Path(sdk_env) if sdk_env else None)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
