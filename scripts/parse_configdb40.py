#!/usr/bin/env python3
"""Parallel integrity/schema inventory for extracted 4.0 LIVE SQLite ConfigDB files.

Read-only: each process opens its own SQLite connections. Parent sorts and writes
one deterministic manifest. No 3.8 tables are read by this script.
"""
import argparse, concurrent.futures, hashlib, json, pathlib, sqlite3, sys, time


def inspect_one(item):
    root, path = item
    p = pathlib.Path(path)
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for b in iter(lambda: f.read(1 << 20), b""): h.update(b)
    rel = str(p.relative_to(root)).replace("\\", "/")
    rec = {"path": rel, "bytes": p.stat().st_size, "sha256": h.hexdigest()}
    try:
        con = sqlite3.connect("file:" + p.as_posix() + "?mode=ro&immutable=1", uri=True)
        integrity = [r[0] for r in con.execute("PRAGMA quick_check")]
        rec["integrity"] = "ok" if integrity == ["ok"] else "; ".join(integrity)
        tables = []
        for (name,) in con.execute("SELECT name FROM sqlite_master WHERE type='table' ORDER BY name"):
            n = con.execute('SELECT COUNT(*) FROM "' + name.replace('"', '""') + '"').fetchone()[0]
            tables.append({"name": name, "rows": n})
        rec["tables"] = tables
        rec["table_count"] = len(tables)
        rec["row_sum"] = sum(t["rows"] for t in tables)
        con.close()
    except Exception as e:
        rec["integrity"] = "error"; rec["error"] = str(e); rec["tables"] = []; rec["table_count"] = 0; rec["row_sum"] = 0
    return rec


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", required=True); ap.add_argument("--out", required=True); ap.add_argument("--workers", type=int, default=6)
    a = ap.parse_args(); root = pathlib.Path(a.root); out = pathlib.Path(a.out); out.parent.mkdir(parents=True, exist_ok=True)
    files = sorted(root.rglob("*.db"), key=lambda p: str(p.relative_to(root)).replace("\\", "/"))
    t0 = time.time(); recs = []
    with concurrent.futures.ProcessPoolExecutor(max_workers=a.workers) as ex:
        for i, rec in enumerate(ex.map(inspect_one, [(root, str(p)) for p in files], chunksize=4), 1):
            recs.append(rec)
            if i % 200 == 0: print(f"inspected {i}/{len(files)}", flush=True)
    recs.sort(key=lambda r: r["path"])
    priority = {}
    for base in ["db_drop.db", "db_item.db", "db_role.db", "db_weapon.db", "db_phantom.db", "db_quest.db", "db_common_param.db", "db_role_level.db"]:
        hits = [r for r in recs if r["path"].endswith("/" + base)]
        priority[base] = [{"path": r["path"], "bytes": r["bytes"], "sha256": r["sha256"], "table_count": r["table_count"], "row_sum": r["row_sum"],
                           "tables": {t["name"]: t["rows"] for t in r["tables"] if r["tables"]}} for r in hits]
    summary = {"schema": "wuwa_configdb40_manifest.v1", "source_root": "official PC 4.0.0 common resources: pakchunk2 + pakchunk44",
               "generated_at_utc": __import__("datetime").datetime.now(__import__("datetime").timezone.utc).isoformat(),
               "parser": "scripts/parse_configdb40.py", "workers": a.workers, "elapsed_seconds": round(time.time() - t0, 2),
               "totals": {"db_files": len(recs), "bytes": sum(r["bytes"] for r in recs), "integrity_ok": sum(r["integrity"] == "ok" for r in recs),
                          "failures": sum(r["integrity"] != "ok" for r in recs), "tables": sum(r["table_count"] for r in recs), "rows": sum(r["row_sum"] for r in recs)},
               "priority_databases": priority, "databases": recs}
    out.write_text(json.dumps(summary, ensure_ascii=False, indent=1, sort_keys=True) + "\n", encoding="utf-8", newline="\n")
    print("DONE", json.dumps(summary["totals"], ensure_ascii=False), "seconds", summary["elapsed_seconds"])


if __name__ == "__main__":
    main()
