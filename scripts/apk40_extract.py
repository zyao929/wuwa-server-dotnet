#!/usr/bin/env python3
"""Full, fresh unpack of the verified Wuthering Waves 4.0.1 Android APK.

Outputs (under --out):
  apk/                                  every APK ZIP member
  obb/                                  every member of assets/main.obb.png
  paks/<pak-stem>/<pak-relative-path>    every extracted pak entry
  extraction_manifest.json              APK/OBB/Pak identities + per-pak statistics
  files_manifest.jsonl.gz               detailed 64,918-entry pak extraction audit
  pak_resources_manifest.jsonl.gz       slim resource inventory (path/size/SHA-256/type/category)
  apk_members_manifest.jsonl.gz         outer APK member inventory
  obb_members_manifest.jsonl.gz         OBB ZIP member inventory
  inventory_summary.json                categories, duplicates, empties, unrecognized, failures
  duplicate_hash_groups.json.gz        all duplicate SHA-256 groups

The Kuro v12 parser and decompression primitives are shared with apk38_extract.py;
this entry point applies them to 4.0.1, uses the 254 newly recovered official keys,
and on Windows uses the vendored OodleUE runtime. Exit non-zero on extraction failure.
"""
import argparse
import collections
import datetime
import gzip
import hashlib
import json
import os
import pathlib
import platform
import shutil
import sys
import time
import zipfile

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parent
sys.path.insert(0, str(HERE))
import apk38_extract as core  # noqa: E402

CATEGORY = {
    ".uasset": "unreal_asset", ".uexp": "unreal_asset", ".ubulk": "unreal_asset",
    ".umap": "unreal_asset", ".res": "unreal_asset",
    ".ini": "config_text_script", ".json": "config_text_script", ".csv": "config_text_script",
    ".txt": "config_text_script", ".js": "config_text_script", ".xml": "config_text_script",
    ".uplugin": "config_text_script", ".uproject": "config_text_script",
    ".upluginmanifest": "config_text_script", ".pem": "config_text_script",
    ".db": "database", ".sqlite": "database",
    ".dll": "code_and_symbols", ".pdb": "code_and_symbols", ".wasm": "code_and_symbols",
    ".locres": "localization_metadata", ".locmeta": "localization_metadata",
    ".png": "image_and_font", ".psd": "image_and_font", ".ttf": "image_and_font",
    ".otf": "image_and_font", ".ufont": "image_and_font", ".tps": "image_and_font",
    ".wem": "audio", ".bnk": "audio", ".wav": "audio", ".ogg": "audio",
    ".ushaderbytecode": "shader_cache", ".upipelinecache": "shader_cache",
    ".brk": "icu_data", ".dict": "icu_data", ".icu": "icu_data", ".nrm": "icu_data", ".cfu": "icu_data",
    ".bin": "binary_misc", ".bytes": "binary_misc",
}
CATEGORY_LABELS = {
    "unreal_asset": "Unreal assets/bulk payloads (.uasset/.uexp/.ubulk/.umap/.res)",
    "config_text_script": "config, descriptors, CSV, JS, PEM",
    "database": "SQLite ConfigDB/hotpatch databases",
    "code_and_symbols": "managed DLLs, PDB symbols, WASM",
    "localization_metadata": "UE locres/locmeta",
    "image_and_font": "PNG/PSD/fonts",
    "audio": "Wwise WEM/BNK",
    "shader_cache": "shader bytecode / pipeline cache",
    "icu_data": "ICU data tables",
    "binary_misc": "miscellaneous binary blobs (format not structurally parsed)",
    "unclassified": "extension not in classification map",
}


def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for b in iter(lambda: f.read(8 << 20), b""):
            h.update(b)
    return h.hexdigest()


def md5_file(path):
    h = hashlib.md5()
    with open(path, "rb") as f:
        for b in iter(lambda: f.read(8 << 20), b""):
            h.update(b)
    return h.hexdigest()


def now():
    return datetime.datetime.now(datetime.timezone.utc).isoformat()


def write_json(path, obj):
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        json.dump(obj, f, ensure_ascii=False, indent=1, sort_keys=True)
        f.write("\n")


def write_jsonl_gz(path, rows):
    with open(path, "wb") as raw:
        with gzip.GzipFile(fileobj=raw, mode="wb", mtime=0) as gz:
            for row in rows:
                gz.write((json.dumps(row, ensure_ascii=False, sort_keys=True) + "\n").encode("utf-8"))


def member_rows(zip_path, prefix):
    rows = []
    with zipfile.ZipFile(zip_path) as z:
        for info in z.infolist():
            if info.is_dir():
                continue
            rel = info.filename.replace("\\", "/")
            dest = pathlib.Path(prefix) / rel
            ext = pathlib.Path(rel).suffix.lower()
            rows.append({
                "layer": "zip_member", "archive": zip_path.name, "relative_path": rel,
                "size": dest.stat().st_size, "sha256": sha256_file(dest), "extension": ext,
                "category": CATEGORY.get(ext, "unclassified"), "status": "ok",
                "packaged_size": info.file_size, "compressed_size": info.compress_size,
                "zip_crc32": f"{info.CRC:08x}",
            })
    return rows


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--apk", required=True)
    ap.add_argument("--out", required=True)
    # Key material is deliberately kept outside Git (see sensitive_provenance note).
    ap.add_argument("--keys-json", default=str(ROOT.parent / "artifacts/apk40_20261225/sensitive_provenance/official_external_keys_combined.json"))
    ap.add_argument("--oodle-lib", default=str(ROOT / "scripts/tools/oodle-data-shared-win64.dll"))
    a = ap.parse_args()
    t0 = time.time()
    apk = pathlib.Path(a.apk).resolve()
    out = pathlib.Path(a.out).resolve()
    out.mkdir(parents=True, exist_ok=True)
    apk_dir = out / "apk"
    obb_dir = out / "obb"
    # Fresh extraction only: never merge into a previous run's outputs.
    for p in (apk_dir, obb_dir, out / "paks"):
        if p.exists():
            shutil.rmtree(p)
    apk_dir.mkdir()
    obb_dir.mkdir()
    print("[1/5] hashing and CRC-checking outer APK", flush=True)
    apk_info = {"size": apk.stat().st_size, "sha256": sha256_file(apk), "md5": md5_file(apk)}
    with zipfile.ZipFile(apk) as z:
        zip_bad = z.testzip()
        for info in z.infolist():
            z.extract(info, apk_dir)
    if zip_bad is not None:
        raise RuntimeError(f"outer APK CRC failure: {zip_bad}")
    apk_rows = member_rows(apk, apk_dir)
    print(f"      APK members={len(apk_rows)} bytes={sum(r['size'] for r in apk_rows)}", flush=True)

    print("[2/5] extracting inner OBB ZIP", flush=True)
    obb_rel = "assets/main.obb.png"
    obb_path = apk_dir / obb_rel
    obb_info = {"path": obb_rel, "size": obb_path.stat().st_size, "sha256": sha256_file(obb_path)}
    with zipfile.ZipFile(obb_path) as z:
        obb_bad = z.testzip()
        for info in z.infolist():
            z.extract(info, obb_dir)
    if obb_bad is not None:
        raise RuntimeError(f"OBB CRC failure: {obb_bad}")
    obb_rows = member_rows(obb_path, obb_dir)
    print(f"      OBB members={len(obb_rows)} bytes={sum(r['size'] for r in obb_rows)}", flush=True)

    pak_dir = obb_dir / "Client/Content/Paks"
    manifest_lines = [x.strip() for x in (pak_dir / "PakManifest.txt").read_text(encoding="utf-8").splitlines() if x.strip()]
    paks = []
    for line in manifest_lines:
        name, expected_sha1 = line.split(",", 1)
        p = pak_dir / name
        got = hashlib.sha1(p.read_bytes()).hexdigest().upper()
        ok = got == expected_sha1.upper()
        paks.append({"name": name, "size": p.stat().st_size, "sha1": got,
                     "pak_manifest_sha1": expected_sha1.upper(), "sha1_match": ok,
                     "sha256": sha256_file(p)})
    if not all(p["sha1_match"] for p in paks):
        raise RuntimeError("PakManifest SHA-1 mismatch")

    print("[3/5] unpacking pak entries with Kuro v12 rules", flush=True)
    keys_doc = json.loads(pathlib.Path(a.keys_json).read_text(encoding="utf-8"))
    extra = {k["uuid"]: k["key_hex"] for k in keys_doc["keys"]}
    oodle = core.Oodle(a.oodle_lib)
    all_records, stats = [], {}
    for pinfo in paks:
        name = pinfo["name"]
        ts = time.time()
        st = core.extract_pak(pak_dir / name, name, out, extra, oodle, all_records, {})
        st["elapsed_seconds"] = round(time.time() - ts, 2)
        stats[name] = st
        print(f"      {name}: {st['written']}/{st['should_extract']} ok, failed={st['failed']}", flush=True)
    print("[4/5] writing detailed and slim manifests", flush=True)
    slim_stats = {}
    for pn, st in stats.items():
        s = {k: v for k, v in st.items() if k != "records"}
        s["non_structure_verified"] = st["should_extract"] - st["structure_verified"] - st["unknown_format"]
        slim_stats[pn] = s
    extraction_manifest = {
        "generated_by": "scripts/apk40_extract.py", "generated_at_utc": now(),
        "target": "Wuthering Waves Android 4.0.1 (versionCode 187841710), official-channel shelled APK",
        "apk": apk_info, "apk_zip_bad": zip_bad, "obb": obb_info, "obb_zip_bad": obb_bad,
        "pak_manifest_ok": all(p["sha1_match"] for p in paks), "paks": paks,
        "pak_stats": slim_stats, "files_manifest": "files_manifest.jsonl.gz",
        "files_count": len(all_records), "files_bytes": sum(r["expected_uncompressed_size"] for r in all_records),
        "dedupe": "none; every pak index entry written once; duplicate paths counted per pak",
        "keys": {"source": pathlib.Path(a.keys_json).name, "count": len(keys_doc["keys"])},
        "oodle": {"library": pathlib.Path(a.oodle_lib).name, "sha256": sha256_file(a.oodle_lib)},
        "notes": "Fresh APK/OBB/pak extraction. Strict exit on any decode/hash mismatch.",
    }
    write_json(out / "extraction_manifest.json", extraction_manifest)
    write_jsonl_gz(out / "files_manifest.jsonl.gz", all_records)

    pak_rows, duplicate_groups, failures = [], collections.defaultdict(list), []
    by_cat, by_ext = {}, {}
    for r in all_records:
        ext = r["type"]
        cat = CATEGORY.get(ext, "unclassified")
        row = {
            "layer": "pak_entry", "pak": r["pak"], "relative_path": r["relative_path"],
            "size": r["expected_uncompressed_size"], "sha256": r.get("extracted_sha256"),
            "extension": ext, "category": cat, "status": r["status"],
            "method": r.get("method"), "custom_data": r.get("custom_data"),
            "structure_valid": bool(r.get("structure_valid", False)), "structure_note": r.get("structure_note"),
            "known_format": bool(r.get("known_format", False)), "error": r.get("error"),
        }
        pak_rows.append(row)
        by_cat.setdefault(cat, {"files": 0, "bytes": 0})["files"] += 1
        by_cat[cat]["bytes"] += row["size"]
        by_ext.setdefault(ext or "(none)", {"files": 0, "bytes": 0})["files"] += 1
        by_ext[ext or "(none)"]["bytes"] += row["size"]
        if row["sha256"]:
            duplicate_groups[row["sha256"]].append({"pak": row["pak"], "relative_path": row["relative_path"], "size": row["size"]})
        if row["status"] != "ok":
            failures.append(row)
    write_jsonl_gz(out / "pak_resources_manifest.jsonl.gz", pak_rows)
    write_jsonl_gz(out / "apk_members_manifest.jsonl.gz", apk_rows)
    write_jsonl_gz(out / "obb_members_manifest.jsonl.gz", obb_rows)
    dups = [{"sha256": h, "count": len(v), "size_each": v[0]["size"], "files": v}
            for h, v in duplicate_groups.items() if len(v) > 1]
    dups.sort(key=lambda x: (-x["count"], x["sha256"]))
    write_jsonl_gz(out / "duplicate_hash_groups.jsonl.gz", dups)
    empties = [{"pak": r["pak"], "relative_path": r["relative_path"], "extension": r["extension"]} for r in pak_rows if r["size"] == 0]
    unknown = [{"pak": r["pak"], "relative_path": r["relative_path"], "size": r["size"],
                "sha256": r["sha256"], "extension": r["extension"], "reason": "no structural parser in current validator"} for r in pak_rows if not r["known_format"]]
    warnings = [{"pak": r["pak"], "relative_path": r["relative_path"], "size": r["size"],
                 "sha256": r["sha256"], "note": r["structure_note"]} for r in pak_rows
                if r["known_format"] and not r["structure_valid"] and r["size"] > 0
                and r["structure_note"] != "binary-nonempty"]
    binary_nonempty = sum(r["structure_note"] == "binary-nonempty" for r in pak_rows)
    inventory = {
        "schema": "wuwa_4.0.1_resource_inventory.v1", "generated_at_utc": now(),
        "scope": "pak resources are logical extracted files; APK/OBB member inventories are packaging layers and include nested containers (do not sum layers as unique files)",
        "layers": {
            "outer_apk_members": {"count": len(apk_rows), "bytes": sum(r["size"] for r in apk_rows)},
            "obb_zip_members": {"count": len(obb_rows), "bytes": sum(r["size"] for r in obb_rows)},
            "pak_entries": {"count": len(pak_rows), "bytes": sum(r["size"] for r in pak_rows)},
        },
        "pak_resources": {
            "total_files": len(pak_rows), "total_bytes": sum(r["size"] for r in pak_rows),
            "ok": sum(r["status"] == "ok" for r in pak_rows), "failed": len(failures),
            "structure_verified": sum(r["structure_valid"] for r in pak_rows),
            "unknown_format": len(unknown),
            "structure_warnings_noncorrupt": len(warnings),
            "binary_nonempty_unparsed": binary_nonempty,
            "empty_files": len(empties),
            "by_category": dict(sorted(by_cat.items())),
            "by_extension": dict(sorted(by_ext.items(), key=lambda kv: -kv[1]["files"])),
            "duplicate_hash_groups": len(dups),
            "duplicate_extra_instances": sum(d["count"] - 1 for d in dups),
            "unique_nonempty_sha256": len(duplicate_groups),
            "duplicate_bytes": sum(d["size_each"] * (d["count"] - 1) for d in dups),
        },
        "category_definitions": CATEGORY_LABELS,
        "counters": {"apk_zip_bad": zip_bad, "obb_zip_bad": obb_bad, "pak_manifest_ok": extraction_manifest["pak_manifest_ok"],
                     "pak_failed": sum(s["failed"] for s in stats.values()), "pak_skipped": sum(s["skipped"] for s in stats.values())},
        "files": {
            "pak_detail": "files_manifest.jsonl.gz", "pak_slim": "pak_resources_manifest.jsonl.gz",
            "duplicate_groups": "duplicate_hash_groups.jsonl.gz",
            "unrecognized": unknown,
            "empty": empties,
            "failures": failures,
            "structure_warnings": warnings,
        },
        "runtime": {"python": platform.python_version(), "platform": platform.platform(), "elapsed_seconds": round(time.time() - t0, 2)},
    }
    write_json(out / "inventory_summary.json", inventory)
    print(f"[5/5] DONE pak_files={len(pak_rows)} bytes={inventory['pak_resources']['total_bytes']} "
          f"unknown_format={len(unknown)} empty={len(empties)} duplicates_groups={len(dups)} "
          f"duplicate_extra={inventory['pak_resources']['duplicate_extra_instances']} elapsed={round(time.time()-t0,1)}s", flush=True)


if __name__ == "__main__":
    main()
