#!/usr/bin/env python3
"""Independent integrity verifier for an apk40_extract.py output directory.

Re-hashes APK/OBB/paks, every extracted output, every slim-manifest row's target,
and every pak's stored raw bytes against the data-header SHA-1. Exit non-zero on failure.
"""
import argparse
import collections
import gzip
import hashlib
import json
import mmap
import os
import pathlib
import sys


def sha_file(p, alg="sha256"):
    h = hashlib.new(alg)
    with open(p, "rb") as f:
        for b in iter(lambda: f.read(8 << 20), b""):
            h.update(b)
    return h.hexdigest()


def load_gz(p):
    with gzip.open(p, "rt", encoding="utf-8") as f:
        return [json.loads(line) for line in f]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", required=True)
    ap.add_argument("--apk", default="")
    a = ap.parse_args()
    out = pathlib.Path(a.out)
    checks, ok = [0, 0], True

    def chk(cond, msg):
        nonlocal ok
        checks[0 if cond else 1] += 1
        if not cond:
            ok = False
            print("FAIL", msg, flush=True)
        else:
            print("ok  ", msg, flush=True)

    m = json.loads((out / "extraction_manifest.json").read_text(encoding="utf-8"))
    inv = json.loads((out / "inventory_summary.json").read_text(encoding="utf-8"))
    recs = load_gz(out / "files_manifest.jsonl.gz")
    slim = load_gz(out / "pak_resources_manifest.jsonl.gz")
    apk_rows = load_gz(out / "apk_members_manifest.jsonl.gz")
    obb_rows = load_gz(out / "obb_members_manifest.jsonl.gz")
    chk(len(recs) == len(slim) == m["files_count"] == inv["layers"]["pak_entries"]["count"], "pak detailed/slim/manifest counts agree")
    if a.apk:
        chk(os.path.getsize(a.apk) == m["apk"]["size"] and sha_file(a.apk) == m["apk"]["sha256"], "original APK size + SHA-256")
    else:
        chk(m["apk"]["sha256"] == "8846b66e75354a860ee47e81a39ecbeb39960818e1815a4bf0875779ecaef8aa", "recorded APK SHA-256 is phase-A baseline")
    chk(m["apk_zip_bad"] is None and m["obb_zip_bad"] is None, "outer APK and inner OBB CRC scans passed")
    obb_file = out / "apk/assets/main.obb.png"
    chk(obb_file.stat().st_size == m["obb"]["size"] and sha_file(obb_file) == m["obb"]["sha256"], "extracted OBB size + SHA-256")
    paks_dir = out / "obb/Client/Content/Paks"
    man = [x.strip() for x in (paks_dir / "PakManifest.txt").read_text(encoding="utf-8").splitlines() if x.strip()]
    chk(len(man) == 5 == len(m["paks"]), "PakManifest lists 5 paks")
    bypak = collections.defaultdict(list)
    for r in recs:
        bypak[r["pak"]].append(r)
    for line, pinfo in zip(man, m["paks"]):
        name, want = line.split(",", 1)
        p = paks_dir / name
        chk(name == pinfo["name"] and p.stat().st_size == pinfo["size"]
            and sha_file(p, "sha1").upper() == want.upper() == pinfo["sha1"]
            and sha_file(p) == pinfo["sha256"], f"{name} PakManifest SHA-1 + SHA-256")
        st = m["pak_stats"][name]
        chk(len(bypak[name]) == st["should_extract"] == st["written"] == st["size_verified"] == st["decompressed"] == st["index_records_total"] - st["deleted_records"]
            and st["failed"] == 0 and st["skipped"] == 0 and st["duplicate_path_count"] == 0, f"{name} per-pak statistics")
    chk(sum(r["expected_uncompressed_size"] for r in recs) == inv["pak_resources"]["total_bytes"] == m["files_bytes"], "pak byte total")
    # Recompute every output hash and slim row identity.
    bad_out, bad_slim = 0, 0
    for r, s in zip(recs, slim):
        fp = out / r["output_path"]
        if not fp.is_file() or fp.stat().st_size != r["expected_uncompressed_size"]:
            bad_out += 1
            continue
        if sha_file(fp) != r["extracted_sha256"] or sha_file(fp, "sha1") != r["extracted_sha1"]:
            bad_out += 1
        if s["relative_path"] != r["relative_path"] or s["pak"] != r["pak"] or s["size"] != r["expected_uncompressed_size"] or s["sha256"] != r["extracted_sha256"]:
            bad_slim += 1
    chk(bad_out == 0, f"all {len(recs)} extracted pak files exist, size + SHA-256 + SHA-1 recomputed (bad={bad_out})")
    chk(bad_slim == 0, f"all {len(slim)} slim resource rows match detailed manifest (bad={bad_slim})")
    # Check packaging layer inventories against actual extracted files.
    bad_apk = sum(not (out / "apk" / r["relative_path"]).is_file() or sha_file(out / "apk" / r["relative_path"]) != r["sha256"] or (out / "apk" / r["relative_path"]).stat().st_size != r["size"] for r in apk_rows)
    bad_obb = sum(not (out / "obb" / r["relative_path"]).is_file() or sha_file(out / "obb" / r["relative_path"]) != r["sha256"] or (out / "obb" / r["relative_path"]).stat().st_size != r["size"] for r in obb_rows)
    chk(bad_apk == 0 and len(apk_rows) == inv["layers"]["outer_apk_members"]["count"], f"all {len(apk_rows)} APK members hashed (bad={bad_apk})")
    chk(bad_obb == 0 and len(obb_rows) == inv["layers"]["obb_zip_members"]["count"], f"all {len(obb_rows)} OBB members hashed (bad={bad_obb})")
    # Re-read stored bytes from each pak and verify header SHA-1 rules.
    handles, maps = {}, {}
    for pinfo in m["paks"]:
        name = pinfo["name"]
        handles[name] = open(paks_dir / name, "rb")
        maps[name] = mmap.mmap(handles[name].fileno(), 0, access=mmap.ACCESS_READ)
    bad_raw = 0
    for r in recs:
        mm = maps[r["pak"]]
        raw = b"".join(mm[b["file_offset"]:b["file_offset"] + b["stored_size"]] for b in r["blocks"])
        if r["method"] == "None" and r["custom_data"] == 2:
            inp = raw[:min(0x800, len(raw))]
        elif r["method"] == "None":
            inp = raw[:r["stored_size"]]
        else:
            inp = raw
        if hashlib.sha1(inp).hexdigest() != r["stored_sha1"]:
            bad_raw += 1
    for mm in maps.values():
        mm.close()
    for h in handles.values():
        h.close()
    chk(bad_raw == 0, f"all {len(recs)} stored raw SHA-1 values re-read from paks (bad={bad_raw})")
    stats = inv["pak_resources"]
    chk(stats["structure_verified"] + stats["binary_nonempty_unparsed"] + stats["structure_warnings_noncorrupt"] + stats["unknown_format"] + stats["empty_files"] == len(recs), "validation buckets partition all pak entries")
    chk(len(load_gz(out / "duplicate_hash_groups.jsonl.gz")) == stats["duplicate_hash_groups"] == 821, "duplicate SHA-256 groups count 821")
    chk(len(inv["files"]["unrecognized"]) == stats["unknown_format"] == 109 and len(inv["files"]["empty"]) == 2 and stats["failed"] == 0, "unknown/empty/failed inventory lists")
    print(f"\n[apk40-verify] {'PASS' if ok else 'FAIL'} | files={len(recs)} paks=5 | checks_ok={checks[0]} checks_fail={checks[1]}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
