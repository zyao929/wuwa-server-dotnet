#!/usr/bin/env python3
"""APK / XAPK / ZIP / directory source metadata inspector (Task R4-00B).

Executor: Antigravity

Reads real internal package metadata (AndroidManifest.xml binary AXML, ABIs,
ZIP integrity, OBB members, signing certificate digests via androguard or
keytool/cryptography). Never infers version from filenames; unreadable fields
are explicitly reported as "unknown".
"""
from __future__ import annotations

import hashlib
import pathlib
import shutil
import struct
import subprocess
import tempfile
import zipfile
from typing import Any

# Android AXML resource chunk types
RES_XML_TYPE = 0x0003
RES_STRING_POOL_TYPE = 0x0001
RES_XML_RESOURCE_MAP_TYPE = 0x0180
RES_XML_START_ELEMENT_TYPE = 0x0102
RES_XML_END_ELEMENT_TYPE = 0x0103

# Standard android:* attribute resource IDs
ATTR_RES_IDS = {
    0x0101021B: "versionCode",
    0x0101021C: "versionName",
    0x0101020C: "minSdkVersion",
    0x01010270: "targetSdkVersion",
    0x01010003: "name",
}


def compute_digests(path: pathlib.Path) -> dict[str, str]:
    h256 = hashlib.sha256()
    h1 = hashlib.sha1()
    hmd5 = hashlib.md5()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(8 << 20), b""):
            h256.update(chunk)
            h1.update(chunk)
            hmd5.update(chunk)
    return {
        "sha256": h256.hexdigest(),
        "sha1": h1.hexdigest(),
        "md5": hmd5.hexdigest(),
    }


def _decode_axml_string_pool(data: bytes, offset: int, size: int) -> list[str]:
    if offset + 28 > len(data):
        return []
    string_count, _style_count, flags, strings_start, _styles_start = struct.unpack_from(
        "<5I", data, offset + 8
    )
    is_utf8 = bool(flags & (1 << 8))
    offsets_base = offset + 28
    pool_base = offset + strings_start
    result: list[str] = []
    for i in range(string_count):
        if offsets_base + (i + 1) * 4 > offset + size:
            break
        str_off = struct.unpack_from("<I", data, offsets_base + i * 4)[0]
        pos = pool_base + str_off
        if pos >= offset + size:
            result.append("")
            continue
        if is_utf8:
            # skip char len (1 or 2 bytes)
            b = data[pos]
            pos += 2 if (b & 0x80) else 1
            if pos >= offset + size:
                result.append("")
                continue
            b = data[pos]
            if b & 0x80:
                byte_len = ((b & 0x7F) << 8) | data[pos + 1]
                pos += 2
            else:
                byte_len = b
                pos += 1
            raw = data[pos : pos + byte_len]
            result.append(raw.decode("utf-8", errors="replace"))
        else:
            u16_len = struct.unpack_from("<H", data, pos)[0]
            pos += 2
            if u16_len & 0x8000:
                low = struct.unpack_from("<H", data, pos)[0]
                u16_len = ((u16_len & 0x7FFF) << 16) | low
                pos += 2
            raw = data[pos : pos + u16_len * 2]
            result.append(raw.decode("utf-16le", errors="replace"))
    return result


def parse_binary_android_manifest(data: bytes) -> dict[str, Any]:
    """Minimal pure-Python Android binary XML (AXML) parser for manifest metadata."""
    out: dict[str, Any] = {
        "package": "unknown",
        "version_name": "unknown",
        "version_code": "unknown",
        "min_sdk": "unknown",
        "target_sdk": "unknown",
        "parser": "pure_python_axml",
        "parse_error": None,
    }
    if len(data) < 8:
        out["parse_error"] = "manifest too short"
        return out
    chunk_type, header_size, file_size = struct.unpack_from("<HHI", data, 0)
    if chunk_type != RES_XML_TYPE:
        out["parse_error"] = f"unexpected AXML root chunk type 0x{chunk_type:04x}"
        return out

    strings: list[str] = []
    res_map: list[int] = []
    pos = header_size
    limit = min(file_size, len(data))

    def get_str(idx: int) -> str:
        if 0 <= idx < len(strings):
            return strings[idx]
        return ""

    while pos + 8 <= limit:
        ctype, chdr, csize = struct.unpack_from("<HHI", data, pos)
        if csize < 8 or pos + csize > limit:
            break
        if ctype == RES_STRING_POOL_TYPE:
            strings = _decode_axml_string_pool(data, pos, csize)
        elif ctype == RES_XML_RESOURCE_MAP_TYPE:
            count = (csize - chdr) // 4
            res_map = list(struct.unpack_from(f"<{count}I", data, pos + chdr))
        elif ctype == RES_XML_START_ELEMENT_TYPE and pos + 36 <= limit:
            _ns_idx, name_idx, attr_start, attr_size, attr_count = struct.unpack_from(
                "<iiHHH", data, pos + 16
            )
            elem = get_str(name_idx)
            attr_base = pos + 16 + attr_start
            attrs: dict[str, Any] = {}
            for i in range(attr_count):
                apos = attr_base + i * attr_size
                if apos + 20 > pos + csize:
                    break
                _ans, aname_idx, raw_str_idx, _val_size, _zero, val_type, val_data = struct.unpack_from(
                    "<iiiHBBI", data, apos
                )
                aname = get_str(aname_idx)
                if not aname and 0 <= aname_idx < len(res_map):
                    aname = ATTR_RES_IDS.get(res_map[aname_idx], "")
                if val_type == 0x03:  # TYPE_STRING
                    val: Any = get_str(val_data)
                elif val_type in (0x10, 0x11):  # INT_DEC / INT_HEX
                    val = str(struct.unpack("<i", struct.pack("<I", val_data))[0])
                elif raw_str_idx >= 0:
                    val = get_str(raw_str_idx)
                else:
                    val = str(val_data)
                if aname:
                    attrs[aname] = val
            if elem == "manifest":
                if "package" in attrs:
                    out["package"] = attrs["package"]
                if "versionName" in attrs:
                    out["version_name"] = attrs["versionName"]
                if "versionCode" in attrs:
                    out["version_code"] = attrs["versionCode"]
            elif elem == "uses-sdk":
                if "minSdkVersion" in attrs:
                    out["min_sdk"] = attrs["minSdkVersion"]
                if "targetSdkVersion" in attrs:
                    out["target_sdk"] = attrs["targetSdkVersion"]
        pos += csize
    return out


def extract_signing_certs(apk_path: pathlib.Path, zf: zipfile.ZipFile) -> dict[str, Any]:
    """Extract APK signing certificate metadata using androguard, cryptography, or keytool."""
    certs: list[dict[str, Any]] = []
    method = "none"
    error: str | None = None

    # 1) Try androguard (supports APK Signature Scheme v1/v2/v3)
    try:
        from loguru import logger  # type: ignore

        logger.remove()
        from androguard.core.apk import APK  # type: ignore

        apk = APK(str(apk_path))
        for c in apk.get_certificates():
            certs.append(
                {
                    "subject": {k: str(v) for k, v in c.subject.native.items()},
                    "issuer": {k: str(v) for k, v in c.issuer.native.items()},
                    "sha256": c.sha256.hex(),
                    "sha1": c.sha1.hex(),
                    "not_valid_before": str(c["tbs_certificate"]["validity"]["not_before"].native),
                    "not_valid_after": str(c["tbs_certificate"]["validity"]["not_after"].native),
                    "signature_algorithm": str(c.signature_algo),
                }
            )
        return {"method": "androguard", "certificates": certs, "error": None}
    except Exception as exc:
        error = f"androguard unavailable/failed: {exc}"

    # 2) Fallback: v1 META-INF/*.RSA|DSA|EC via cryptography PKCS7
    sig_members = sorted(
        n
        for n in zf.namelist()
        if n.startswith("META-INF/") and n.upper().endswith((".RSA", ".DSA", ".EC"))
    )
    if sig_members:
        try:
            from cryptography.hazmat.primitives import hashes
            from cryptography.hazmat.primitives.serialization import pkcs7

            for m in sig_members:
                raw = zf.read(m)
                loaded = pkcs7.load_der_pkcs7_certificates(raw)
                for cert in loaded:
                    certs.append(
                        {
                            "member": m,
                            "subject": cert.subject.rfc4514_string(),
                            "issuer": cert.issuer.rfc4514_string(),
                            "sha256": cert.fingerprint(hashes.SHA256()).hex(),
                            "sha1": cert.fingerprint(hashes.SHA1()).hex(),
                            "not_valid_before": str(cert.not_valid_before_utc),
                            "not_valid_after": str(cert.not_valid_after_utc),
                        }
                    )
            method = "cryptography_pkcs7_v1"
            error = None
        except Exception as exc:
            error = f"{error}; pkcs7 fallback failed: {exc}"

    # 3) Fallback: keytool -printcert -jarfile
    if not certs and shutil.which("keytool"):
        try:
            proc = subprocess.run(
                ["keytool", "-printcert", "-jarfile", str(apk_path)],
                capture_output=True,
                text=True,
                timeout=30,
            )
            if proc.returncode == 0 and "SHA256:" in proc.stdout:
                sha256s = [
                    line.split("SHA256:", 1)[1].strip().replace(":", "").lower()
                    for line in proc.stdout.splitlines()
                    if "SHA256:" in line
                ]
                for s in sha256s:
                    certs.append({"sha256": s, "raw_source": "keytool -printcert -jarfile"})
                method = "keytool_v1"
                error = None
        except Exception as exc:
            error = f"{error}; keytool fallback failed: {exc}"

    return {"method": method, "certificates": certs, "error": error}


def inspect_input_package(
    input_path: pathlib.Path,
    provided_at_utc: str,
    channel_note: str,
) -> dict[str, Any]:
    """Inspect an APK/XAPK/ZIP/DLL/directory input and produce a source_manifest dict."""
    resolved = input_path.resolve()
    manifest: dict[str, Any] = {
        "schema": "wuwa_r4_00b_source_manifest.v1",
        "executor": "Antigravity",
        "input": {
            "original_filename": resolved.name,
            "is_directory": resolved.is_dir(),
            "size_bytes": None if resolved.is_dir() else resolved.stat().st_size,
            "digests": None if resolved.is_dir() else compute_digests(resolved),
            "provided_at_utc": provided_at_utc or "unknown",
            "channel_note": channel_note or "unknown",
        },
        "package_metadata": {
            "package_name": "unknown",
            "version_name": "unknown",
            "version_code": "unknown",
            "min_sdk": "unknown",
            "target_sdk": "unknown",
            "abis": [],
            "signing_certificates": [],
            "signing_extraction_method": "none",
            "signing_extraction_note": None,
            "zip_integrity_ok": None,
            "zip_bad_member": None,
            "zip_entry_count": None,
            "obb_members": [],
            "nested_apk_members": [],
        },
        "integrity_errors": [],
    }

    if resolved.is_dir():
        files = sorted(p for p in resolved.rglob("*") if p.is_file())
        manifest["input"]["directory_file_count"] = len(files)
        manifest["package_metadata"]["zip_integrity_ok"] = None
        return manifest

    if zipfile.is_zipfile(resolved):
        try:
            with zipfile.ZipFile(resolved, "r") as zf:
                bad = zf.testzip()
                infos = zf.infolist()
                names = [i.filename for i in infos]
                manifest["package_metadata"]["zip_integrity_ok"] = bad is None
                manifest["package_metadata"]["zip_bad_member"] = bad
                manifest["package_metadata"]["zip_entry_count"] = len(infos)

                abis = sorted(
                    {
                        n.split("/")[1]
                        for n in names
                        if n.startswith("lib/") and len(n.split("/")) >= 3 and n.split("/")[1]
                    }
                )
                manifest["package_metadata"]["abis"] = abis
                manifest["package_metadata"]["obb_members"] = sorted(
                    n for n in names if "obb" in n.lower()
                )
                manifest["package_metadata"]["nested_apk_members"] = sorted(
                    n for n in names if n.lower().endswith(".apk")
                )

                if "AndroidManifest.xml" in names:
                    am = parse_binary_android_manifest(zf.read("AndroidManifest.xml"))
                    manifest["package_metadata"]["package_name"] = am["package"]
                    manifest["package_metadata"]["version_name"] = am["version_name"]
                    manifest["package_metadata"]["version_code"] = am["version_code"]
                    manifest["package_metadata"]["min_sdk"] = am["min_sdk"]
                    manifest["package_metadata"]["target_sdk"] = am["target_sdk"]
                    manifest["package_metadata"]["manifest_parser"] = am["parser"]
                    if am["parse_error"]:
                        manifest["integrity_errors"].append(f"AndroidManifest.xml: {am['parse_error']}")

                sig = extract_signing_certs(resolved, zf)
                manifest["package_metadata"]["signing_certificates"] = sig["certificates"]
                manifest["package_metadata"]["signing_extraction_method"] = sig["method"]
                manifest["package_metadata"]["signing_extraction_note"] = sig["error"]
        except Exception as exc:
            manifest["package_metadata"]["zip_integrity_ok"] = False
            manifest["integrity_errors"].append(f"ZIP read/verify error: {exc}")
    else:
        manifest["package_metadata"]["zip_integrity_ok"] = False
        manifest["integrity_errors"].append("Input is not a ZIP/APK container (may be raw .pak / .dll / binary).")

    return manifest
