#!/usr/bin/env python3
"""Collect reproducible identity evidence for the supplied 4.0.1 Android client.

Requires: androguard, asn1crypto (see docs/audit/4.0-live-client-baseline.md).
This script only reads the supplied APK; it does not download anything.
"""
import argparse
import datetime
import hashlib
import json
import pathlib
import zipfile

from loguru import logger

logger.remove()  # androguard emits very verbose AXML debug logs
from androguard.core.apk import APK  # noqa: E402


def digest_file(path, algorithm):
    h = hashlib.new(algorithm)
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(8 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--apk", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--source-label", default="user-supplied official-channel (官渠) APK")
    ap.add_argument("--observed-at", default="")
    a = ap.parse_args()
    path = pathlib.Path(a.apk).resolve()
    stat = path.stat()
    with zipfile.ZipFile(path) as z:
        bad_member = z.testzip()
        infos = z.infolist()
        namelist = [i.filename for i in infos]
        signature_files = sorted(n for n in namelist if n.startswith("META-INF/") and n.upper().endswith((".RSA", ".DSA", ".EC", ".SF")))
    obb_member = next((n for n in namelist if n.startswith("assets/") and "main.obb" in n), None)

    # Suppress androguard's direct prints; only the manifest/certificate are needed here.
    apk = APK(str(path))
    certs = apk.get_certificates()
    certs_out = []
    for c in certs:
        certs_out.append({
            "subject": {k: (v if isinstance(v, str) else str(v)) for k, v in c.subject.native.items()},
            "issuer": {k: (v if isinstance(v, str) else str(v)) for k, v in c.issuer.native.items()},
            "serial_number": str(c.serial_number),
            "sha1": c.sha1.hex(),
            "sha256": c.sha256.hex(),
            "not_valid_before": str(c["tbs_certificate"]["validity"]["not_before"].native),
            "not_valid_after": str(c["tbs_certificate"]["validity"]["not_after"].native),
            "signature_algorithm": c.signature_algo,
        })

    obb_info = None
    if obb_member:
        h = hashlib.sha256()
        with zipfile.ZipFile(path).open(obb_member) as src:
            for chunk in iter(lambda: src.read(8 << 20), b""):
                h.update(chunk)
        obb_info = {"path": obb_member, "size_bytes": zipfile.ZipFile(path).getinfo(obb_member).file_size, "sha256": h.hexdigest()}
    result = {
        "schema": "wuwa_apk_baseline.v1",
        "observed_at_utc": a.observed_at or datetime.datetime.now(datetime.timezone.utc).isoformat(),
        "source": {"kind": "local_file_provided_by_user", "label": a.source_label, "original_path": str(path)},
        "apk": {
            "filename": path.name,
            "size_bytes": stat.st_size,
            "mtime_utc": datetime.datetime.fromtimestamp(stat.st_mtime, datetime.timezone.utc).isoformat(),
            "sha256": digest_file(path, "sha256"),
            "md5": digest_file(path, "md5"),
            "zip_entries": len(infos),
            "zip_test_bad_member": bad_member,
            "signature_related_members": signature_files,
        },
        "android_manifest": {
            "package": apk.get_package(),
            "version_name": apk.get_androidversion_name(),
            "version_code": apk.get_androidversion_code(),
            "min_sdk": apk.get_min_sdk_version(),
            "target_sdk": apk.get_target_sdk_version(),
            "effective_target_sdk": apk.get_effective_target_sdk_version(),
            "main_activity": apk.get_main_activity(),
            "certificate_count": len(certs_out),
        },
        "signing_certificates": certs_out,
        "obb_member": obb_info,
    }
    out = pathlib.Path(a.out)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(result, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
