#!/usr/bin/env python3
"""
Reproducible exporter for official 4.0 LIVE gameplay tables (Mecha/Motor, Weapon,
Phantom, Shop, Gacha, RoleBreach consume, Dungeon) into data/candidate_4_0/.

Executor: Gemini Neon
Reads official 4.0 SQLite ConfigDBs (FlatBuffers BinData) using exact vtable
offsets verified against 4.0 Aki.Generated.dll.
"""
import argparse, hashlib, json, os, sqlite3, struct

def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()

class FB:
    def __init__(self, buf):
        self.buf = buf
        self.root = struct.unpack_from("<I", buf, 0)[0]

    def _field_pos(self, table_pos, voff):
        vt_rel = struct.unpack_from("<i", self.buf, table_pos)[0]
        vt = table_pos - vt_rel
        vt_len = struct.unpack_from("<H", self.buf, vt)[0]
        if voff >= vt_len:
            return 0
        foff = struct.unpack_from("<H", self.buf, vt + voff)[0]
        return table_pos + foff if foff else 0

    def i32(self, voff, default=0, tpos=None):
        p = self._field_pos(self.root if tpos is None else tpos, voff)
        return struct.unpack_from("<i", self.buf, p)[0] if p else default

    def bool(self, voff, default=False, tpos=None):
        p = self._field_pos(self.root if tpos is None else tpos, voff)
        return bool(self.buf[p]) if p else default

    def str(self, voff, default="", tpos=None):
        p = self._field_pos(self.root if tpos is None else tpos, voff)
        if not p:
            return default
        sp = p + struct.unpack_from("<I", self.buf, p)[0]
        n = struct.unpack_from("<I", self.buf, sp)[0]
        return self.buf[sp + 4 : sp + 4 + n].decode("utf-8", "replace")

    def vec_i32(self, voff, tpos=None):
        p = self._field_pos(self.root if tpos is None else tpos, voff)
        if not p:
            return []
        vp = p + struct.unpack_from("<I", self.buf, p)[0]
        n = struct.unpack_from("<I", self.buf, vp)[0]
        return list(struct.unpack_from(f"<{n}i", self.buf, vp + 4)) if n > 0 else []

    def vec_kv_tables(self, voff, tpos=None):
        """Reads a FlatBuffers vector of DicIntInt tables ({Key@4: int32, Value@6: int32})."""
        p = self._field_pos(self.root if tpos is None else tpos, voff)
        if not p:
            return []
        vp = p + struct.unpack_from("<I", self.buf, p)[0]
        n = struct.unpack_from("<I", self.buf, vp)[0]
        out = []
        for i in range(n):
            ep = vp + 4 + i * 4
            tp = ep + struct.unpack_from("<I", self.buf, ep)[0]
            k = self.i32(4, 0, tp)
            v = self.i32(6, 0, tp)
            if k != 0 or v != 0:
                out.append([k, v])
        return out

def read_common_i32(db_path, key):
    con = sqlite3.connect(db_path)
    cols = [r[1] for r in con.execute("PRAGMA table_info(commonparam)").fetchall()]
    row = con.execute(f"SELECT [{cols[1]}] FROM commonparam WHERE [{cols[0]}] = ?", (key,)).fetchone()
    con.close()
    return struct.unpack("<i", row[0])[0] if row and len(row[0]) == 4 else None

def export_mecha_motor(pc_dir, p2_dir, p1_dir, out_path):
    mecha_db = os.path.join(pc_dir, "db_Mecha.db")
    sync_db = os.path.join(pc_dir, "db_MechaSync.db")
    mskin_db = os.path.join(p2_dir, "db_MotorSkin.db")
    cparam_db = os.path.join(p1_dir, "db_common_param.db")

    con = sqlite3.connect(mecha_db)
    models = {}
    for _, b in con.execute("SELECT 1, BinData FROM mechamodel"):
        fb = FB(b)
        mid = fb.i32(4)
        models[str(mid)] = {
            "id": mid,
            "nameKey": fb.str(6),
            "defaultParts": fb.vec_i32(30),
            "qualityId": fb.i32(40),
        }

    levels = {}
    for _, b in con.execute("SELECT 1, BinData FROM mechalevel"):
        fb = FB(b)
        mid = fb.i32(6)
        lv = fb.i32(8)
        levels.setdefault(str(mid), {})[str(lv)] = {
            "id": fb.i32(4),
            "level": lv,
            "exp": fb.i32(10),
            "rewardId": fb.i32(12),
            "growthProp": fb.vec_kv_tables(14),
            "levelCap": fb.i32(34),
        }

    parts = {}
    for _, b in con.execute("SELECT 1, BinData FROM mechapart"):
        fb = FB(b)
        pid = fb.i32(4)
        parts[str(pid)] = {
            "id": pid,
            "partTypeId": fb.i32(6),
            "defaultFlag": fb.bool(14),
            "supportDyeColor": fb.bool(22),
            "supportChroma": fb.bool(24),
            "defaultDyeColors": fb.vec_i32(28),
            "defaultChroma": fb.i32(30),
        }

    dye_colors = {}
    for _, b in con.execute("SELECT 1, BinData FROM mechadyecolor"):
        fb = FB(b)
        cid = fb.i32(4)
        dye_colors[str(cid)] = {
            "id": cid,
            "partTypeId": fb.i32(6),
            "zoneId": fb.i32(8),
            "qualityId": fb.i32(16),
        }

    chromas = {}
    for _, b in con.execute("SELECT 1, BinData FROM mechachroma"):
        fb = FB(b)
        cid = fb.i32(4)
        chromas[str(cid)] = {"id": cid, "qualityId": fb.i32(12)}

    presets = {}
    for _, b in con.execute("SELECT 1, BinData FROM mechapreset"):
        fb = FB(b)
        pid = fb.i32(4)
        presets[str(pid)] = {"id": pid, "modelId": fb.i32(6), "nameKey": fb.str(10)}

    stunts = {}
    for _, b in con.execute("SELECT 1, BinData FROM mechadynamicstunt"):
        fb = FB(b)
        sid = fb.i32(4)
        stunts[str(sid)] = {"id": sid, "type": fb.i32(6), "skillId": fb.i32(8)}

    scenes = []
    for _, b in con.execute("SELECT 1, BinData FROM mechascene"):
        fb = FB(b)
        scenes.append({"id": fb.i32(4), "sceneId": fb.i32(6)})
    con.close()

    con = sqlite3.connect(sync_db)
    sync_levels = {}
    for _, b in con.execute("SELECT 1, BinData FROM mechasynclevels"):
        fb = FB(b)
        lid = fb.i32(4)
        sync_levels[str(lid)] = {
            "id": lid, "activityId": fb.i32(6), "instId": fb.i32(8), "targetScore": fb.i32(12)
        }
    sync_tasks = {}
    for _, b in con.execute("SELECT 1, BinData FROM mechasynctask"):
        fb = FB(b)
        tid = fb.i32(4)
        sync_tasks[str(tid)] = {"id": tid, "activityId": fb.i32(6), "dropId": fb.i32(8)}
    con.close()

    con = sqlite3.connect(mskin_db)
    motor_skins = {}
    for _, b in con.execute("SELECT 1, BinData FROM motorskinshow"):
        fb = FB(b)
        sid = fb.i32(4)
        motor_skins[str(sid)] = {"id": sid, "qualityId": fb.i32(6), "freeItem": fb.i32(8)}
    con.close()

    doc = {
        "schema": "wuwa_v4_mecha_motor.v1",
        "executor": "Gemini Neon",
        "sources": {
            "db_Mecha.db": sha256_file(mecha_db),
            "db_MechaSync.db": sha256_file(sync_db),
            "db_MotorSkin.db": sha256_file(mskin_db),
            "db_common_param.db": sha256_file(cparam_db),
        },
        "params": {
            "mechaExpItemId": read_common_i32(cparam_db, "MechaExpItemId"),
            "mechaSkillPointItemId": read_common_i32(cparam_db, "MechaSkillPointItemId"),
            "mechaExpItemDailyLimit": read_common_i32(cparam_db, "MechaExpItemDailyLimit"),
            "motorExpItemId": read_common_i32(cparam_db, "MotorExpItemId"),
            "motorcycleMaxSingleStrengthItemCount": read_common_i32(cparam_db, "MotorcycleMaxSingleStrengthItemCount"),
        },
        "mecha": {
            "models": models,
            "levels": levels,
            "parts": parts,
            "dyeColors": dye_colors,
            "chromas": chromas,
            "officialPresets": presets,
            "dynamicStunts": stunts,
            "scenes": scenes,
            "syncLevels": sync_levels,
            "syncTasks": sync_tasks,
        },
        "motor": {
            "skins": motor_skins,
        },
    }
    with open(out_path, "w", encoding="utf-8") as f:
        json.dump(doc, f, ensure_ascii=False, indent=1, sort_keys=True)
    print(f"wrote {out_path} ({os.path.getsize(out_path)} B, sha={sha256_file(out_path)[:12]})")

def export_gameplay(pc_dir, p2_dir, out_path):
    rlevel_db = os.path.join(pc_dir, "db_role_level.db")
    weapon_db = os.path.join(pc_dir, "db_weapon.db")
    phantom_db = os.path.join(pc_dir, "db_phantom.db")
    gacha_db = os.path.join(pc_dir, "db_gacha.db")
    dungeon_db = os.path.join(pc_dir, "db_instance_dungeon.db")
    shop_db = os.path.join(p2_dir, "db_shop.db")

    # 1) Role breach consume tables
    con = sqlite3.connect(rlevel_db)
    role_breach = {}
    for _, b in con.execute("SELECT 1, BinData FROM rolebreach"):
        fb = FB(b)
        gid = str(fb.i32(6))
        blv = str(fb.i32(8))
        role_breach.setdefault(gid, {})[blv] = {
            "maxLevel": fb.i32(10),
            "consume": fb.vec_kv_tables(12),
        }
    con.close()

    # 2) Weapon tables
    con = sqlite3.connect(weapon_db)
    weapons = {}
    for _, b in con.execute("SELECT 1, BinData FROM weaponconf"):
        fb = FB(b)
        wid = fb.i32(4)
        weapons[str(wid)] = {
            "id": wid, "quality": fb.i32(10), "type": fb.i32(12),
            "resonLimit": fb.i32(22), "resonId": fb.i32(32), "levelId": fb.i32(34), "breachId": fb.i32(36),
        }
    weapon_exp_items = {}
    for _, b in con.execute("SELECT 1, BinData FROM weaponexpitem"):
        fb = FB(b)
        iid = fb.i32(4)
        weapon_exp_items[str(iid)] = {"id": iid, "cost": fb.i32(6), "basicExp": fb.i32(8)}
    weapon_levels = {}
    for _, b in con.execute("SELECT 1, BinData FROM weaponlevel"):
        fb = FB(b)
        lid = str(fb.i32(6))
        lv = str(fb.i32(8))
        weapon_levels.setdefault(lid, {})[lv] = fb.i32(10)
    weapon_breach = {}
    for _, b in con.execute("SELECT 1, BinData FROM weaponbreach"):
        fb = FB(b)
        bid = str(fb.i32(6))
        lv = str(fb.i32(8))
        weapon_breach.setdefault(bid, {})[lv] = {
            "levelLimit": fb.i32(12), "consume": fb.vec_kv_tables(14), "gold": fb.i32(16)
        }
    weapon_reson = {}
    for _, b in con.execute("SELECT 1, BinData FROM weaponreson"):
        fb = FB(b)
        rid = str(fb.i32(6))
        lv = str(fb.i32(8))
        weapon_reson.setdefault(rid, {})[lv] = {"consume": fb.i32(14), "gold": fb.i32(16)}
    weapon_skins = []
    for _, b in con.execute("SELECT 1, BinData FROM weaponskin"):
        fb = FB(b)
        weapon_skins.append({"id": fb.i32(4), "type": fb.i32(8), "quality": fb.i32(14)})
    con.close()

    # 3) Phantom tables
    con = sqlite3.connect(phantom_db)
    phantom_exp_items = {}
    for _, b in con.execute("SELECT 1, BinData FROM phantomexpitem"):
        fb = FB(b)
        iid = fb.i32(4)
        phantom_exp_items[str(iid)] = {"id": iid, "exp": fb.i32(6)}
    phantom_level_exp = {}
    for _, b in con.execute("SELECT 1, BinData FROM phantomlevel"):
        fb = FB(b)
        gid = str(fb.i32(6))
        lv = str(fb.i32(8))
        phantom_level_exp.setdefault(gid, {})[lv] = fb.i32(10)
    phantom_sub_props = []
    for _, b in con.execute("SELECT 1, BinData FROM phantomsubproperty"):
        fb = FB(b)
        phantom_sub_props.append({"id": fb.i32(4), "propId": fb.i32(6), "addType": fb.i32(8), "val": fb.i32(10)})
    phantom_items = {}
    for _, b in con.execute("SELECT 1, BinData FROM phantomitem"):
        fb = FB(b)
        pid = fb.i32(4)
        phantom_items[str(pid)] = {
            "id": pid, "mainProp": fb.i32(14), "rarity": fb.i32(22), "quality": fb.i32(48),
            "fetterGroups": fb.vec_i32(70),
        }
    con.close()

    # 4) Shop tables
    con = sqlite3.connect(shop_db)
    shops = {}
    for _, b in con.execute("SELECT 1, BinData FROM shopinfo"):
        fb = FB(b)
        sid = fb.i32(4)
        shops[str(sid)] = {"id": sid, "type": fb.i32(6), "items": []}
    for _, b in con.execute("SELECT 1, BinData FROM shopfixed"):
        fb = FB(b)
        gid = fb.i32(4)
        sid = str(fb.i32(6))
        shops.setdefault(sid, {"id": int(sid), "type": 0, "items": []})["items"].append({
            "id": gid, "sort": fb.i32(8), "itemId": fb.i32(10), "itemNum": fb.i32(12),
            "limitNum": fb.i32(20), "price": fb.vec_kv_tables(24),
        })
    con.close()

    # 5) Gacha tables
    con = sqlite3.connect(gacha_db)
    gachas = {}
    for _, b in con.execute("SELECT 1, BinData FROM gacha"):
        fb = FB(b)
        gid = fb.i32(4)
        gachas[str(gid)] = {"id": gid, "ruleGroupId": fb.i32(6), "sort": fb.i32(8), "pools": []}
    for _, b in con.execute("SELECT 1, BinData FROM gachapool"):
        fb = FB(b)
        pid = fb.i32(4)
        gid = str(fb.i32(6))
        if gid in gachas:
            gachas[gid]["pools"].append(pid)
    con.close()

    # 6) Dungeon summary (non-zero reward dungeons + first 200)
    con = sqlite3.connect(dungeon_db)
    dungeons = {}
    for _, b in con.execute("SELECT 1, BinData FROM instancedungeon"):
        fb = FB(b)
        did = fb.i32(4)
        fr = fb.i32(62)
        rw = fb.i32(64)
        rr = fb.i32(66)
        er = fb.i32(68)
        if fr or rw or rr or er or did <= 200:
            dungeons[str(did)] = {
                "id": did, "mapId": fb.i32(6), "type": fb.i32(10),
                "firstReward": fr, "reward": rw, "repeatReward": rr, "exchangeReward": er,
                "canRechallenge": fb.bool(164),
            }
    con.close()

    doc = {
        "schema": "wuwa_v4_gameplay_tables.v1",
        "executor": "Gemini Neon",
        "sources": {
            "db_role_level.db": sha256_file(rlevel_db),
            "db_weapon.db": sha256_file(weapon_db),
            "db_phantom.db": sha256_file(phantom_db),
            "db_shop.db": sha256_file(shop_db),
            "db_gacha.db": sha256_file(gacha_db),
            "db_instance_dungeon.db": sha256_file(dungeon_db),
        },
        "roleBreach": role_breach,
        "weapons": weapons,
        "weaponExpItems": weapon_exp_items,
        "weaponLevels": weapon_levels,
        "weaponBreach": weapon_breach,
        "weaponReson": weapon_reson,
        "weaponSkins": weapon_skins,
        "phantomExpItems": phantom_exp_items,
        "phantomLevelExp": phantom_level_exp,
        "phantomSubProps": phantom_sub_props,
        "phantomItems": phantom_items,
        "shops": shops,
        "gachas": gachas,
        "dungeons": dungeons,
    }
    with open(out_path, "w", encoding="utf-8") as f:
        json.dump(doc, f, ensure_ascii=False, separators=(",", ":"), sort_keys=True)
    print(f"wrote {out_path} ({os.path.getsize(out_path)} B, sha={sha256_file(out_path)[:12]})")

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--pc-dir", default="/home/antigravity/downloads_r4_03/pc40_db")
    ap.add_argument("--p2-dir", default="/home/antigravity/downloads_r4_03/unpacked/pakchunk2-Android_ASTC/Client/Content/Aki/ConfigDB")
    ap.add_argument("--p1-dir", default="/home/antigravity/downloads_r4_03/p1_db")
    ap.add_argument("--out-dir", default="data/candidate_4_0")
    args = ap.parse_args()
    export_mecha_motor(args.pc_dir, args.p2_dir, args.p1_dir, os.path.join(args.out_dir, "mecha_motor_4_0.json"))
    export_gameplay(args.pc_dir, args.p2_dir, os.path.join(args.out_dir, "v4_gameplay_tables.json"))

if __name__ == "__main__":
    main()
