#!/usr/bin/env python3
"""Export a small, verified 4.0 runtime catalog from official ConfigDB SQLite (no BinData guessing)."""
import argparse, hashlib, json, pathlib, sqlite3
ap = argparse.ArgumentParser(); ap.add_argument("--root", required=True); ap.add_argument("--out", required=True); a = ap.parse_args()
root = pathlib.Path(a.root)
def db(name): return next(root.rglob(name))
def sha(p): return hashlib.sha256(p.read_bytes()).hexdigest()
item_db, role_db, weapon_db, phantom_db = [db(n) for n in ["db_item.db", "db_role.db", "db_weapon.db", "db_phantom.db"]]
def rows(p, sql):
    con = sqlite3.connect("file:" + p.as_posix() + "?mode=ro&immutable=1", uri=True)
    try: return con.execute(sql).fetchall()
    finally: con.close()
cat = {"schema": "wuwa_4.0.runtime_catalog.v1", "source": "official PC 4.0.0 common resource ConfigDB",
       "sources": {p.name: {"sha256": sha(p), "bytes": p.stat().st_size} for p in [item_db, role_db, weapon_db, phantom_db]},
       "items": {str(i): {"type": int(t)} for i, t in rows(item_db, "SELECT Id,ItemType FROM iteminfo ORDER BY Id")},
       "roles": {str(i): {"quality": int(q), "roleType": int(t)} for i, q, t in rows(role_db, "SELECT Id,QualityId,RoleType FROM roleinfo ORDER BY Id")},
       "weapons": sorted(int(x[0]) for x in rows(weapon_db, "SELECT ItemId FROM weaponconf ORDER BY ItemId")),
       "phantoms": sorted(int(x[0]) for x in rows(phantom_db, "SELECT ItemId FROM phantomitem ORDER BY ItemId"))}
out = pathlib.Path(a.out); out.parent.mkdir(parents=True, exist_ok=True)
out.write_text(json.dumps(cat, ensure_ascii=False, indent=1, sort_keys=True) + "\n", encoding="utf-8", newline="\n")
print("items", len(cat["items"]), "roles", len(cat["roles"]), "weapons", len(cat["weapons"]), "phantoms", len(cat["phantoms"]), "sha256", hashlib.sha256(out.read_bytes()).hexdigest())
