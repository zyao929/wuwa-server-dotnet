#!/usr/bin/env python3
"""Extract official drop package item lists from db_drop.db (droppackage flatbuffer blobs) into data/drop_rewards.json.

Usage: python3 scripts/export_drop_rewards.py /path/to/ConfigDB44/db_drop.db [out.json]
Schema (observed in 3.8): root table field0=Id, field3=DropPlan, field4=vector<table{itemId,count}>>;
some packages (mainly the dropgroup chain) have no field4 vector and are emitted as empty lists.
"""
import json, sqlite3, struct, sys, os, pathlib

def tab(b, pos):
    if pos < 0 or pos + 4 > len(b): return None
    soff = struct.unpack_from('<i', b, pos)[0]; vt = pos - soff
    if vt < 0 or vt + 4 > len(b): return None
    vs, ts = struct.unpack_from('<HH', b, vt)
    if vs < 4 or vt + vs > len(b) or ts < 4: return None
    out = {}
    for i in range((vs - 4) // 2):
        fo = struct.unpack_from('<H', b, vt + 4 + i * 2)[0]
        if fo and pos + fo + 4 <= len(b): out[i] = pos + fo
    return out

def extract(dbp):
    con = sqlite3.connect(f"file:{dbp}?mode=ro", uri=True)
    res = {}
    for pid, b in con.execute('select Id,BinData from droppackage'):
        items = []
        try:
            root = struct.unpack_from('<I', b, 0)[0]
            rt = tab(b, root)
            if rt and 4 in rt:
                a = rt[4]; uoff = struct.unpack_from('<I', b, a)[0]; vpos = a + uoff
                if uoff and vpos + 4 <= len(b):
                    n = struct.unpack_from('<I', b, vpos)[0]
                    if n <= 60:
                        for k in range(n):
                            epos = vpos + 4 + k * 4
                            etab = epos + struct.unpack_from('<I', b, epos)[0]
                            et = tab(b, etab)
                            if not et or 0 not in et: items = []; break
                            item = struct.unpack_from('<i', b, et[0])[0]
                            cnt = struct.unpack_from('<i', b, et[1])[0] if 1 in et else 1
                            items.append([item, cnt if cnt > 0 else 1])
        except Exception: items = []
        res[str(pid)] = items
    con.close()
    return res

def main():
    if len(sys.argv) < 2:
        print(__doc__); return 2
    res = extract(sys.argv[1])
    out = sys.argv[2] if len(sys.argv) > 2 else str(pathlib.Path(__file__).resolve().parent.parent / "data" / "drop_rewards.json")
    with open(out, 'w', encoding='utf-8') as f: json.dump(res, f, separators=(',', ':'))
    print(f"wrote {out}: {len(res)} packages, {sum(1 for v in res.values() if v)} with items, {os.path.getsize(out)} bytes")
    return 0
if __name__ == '__main__': sys.exit(main())
