#!/usr/bin/env python3
"""
Reproducible exporter for official 4.0 LIVE Daily Loop tables:
- Energy / Waveplate constants (db_common_param.db)
- Daily Liveness tiers & tasks (db_daily_activity.db)
- Gift Packages & Item-to-Gift mappings (db_giftpackage.db + db_item.db)
- Item Exchange official formulas (db_item_exchange.db)
- ExchangeReward & Dungeon-to-ExchangeReward mappings (db_exchangereward.db + db_instance_dungeon.db)

Executor: Gemini Neon
"""
import argparse, hashlib, json, os, sqlite3, struct, sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from export_v4_gameplay_tables import FB, sha256_file, read_common_i32


def read_common_str(db_path, key):
    con = sqlite3.connect(db_path)
    cols = [r[1] for r in con.execute("PRAGMA table_info(commonparam)").fetchall()]
    row = con.execute(f"SELECT [{cols[1]}] FROM commonparam WHERE [{cols[0]}] = ?", (key,)).fetchone()
    con.close()
    if not row or not isinstance(row[0], (bytes, bytearray)) or len(row[0]) < 4:
        return None
    n = struct.unpack_from("<i", row[0], 0)[0]
    if n < 0 or 4 + n > len(row[0]):
        return None
    return row[0][4 : 4 + n].decode("utf-8", "replace")


def read_common_i32_list(db_path, key):
    con = sqlite3.connect(db_path)
    cols = [r[1] for r in con.execute("PRAGMA table_info(commonparam)").fetchall()]
    row = con.execute(f"SELECT [{cols[1]}] FROM commonparam WHERE [{cols[0]}] = ?", (key,)).fetchone()
    con.close()
    if not row or not isinstance(row[0], (bytes, bytearray)) or len(row[0]) < 4:
        return []
    n = struct.unpack_from("<i", row[0], 0)[0]
    if n <= 0 or 4 + 4 * n > len(row[0]):
        return []
    return list(struct.unpack_from(f"<{n}i", row[0], 4))


def vec_str(fb, voff):
    p = fb._field_pos(fb.root, voff)
    if not p:
        return []
    vp = p + struct.unpack_from("<I", fb.buf, p)[0]
    n = struct.unpack_from("<I", fb.buf, vp)[0]
    out = []
    for i in range(n):
        ep = vp + 4 + i * 4
        sp = ep + struct.unpack_from("<I", fb.buf, ep)[0]
        sl = struct.unpack_from("<I", fb.buf, sp)[0]
        out.append(fb.buf[sp + 4 : sp + 4 + sl].decode("utf-8", "replace"))
    return out


def export_daily_loop(pc_dir, p2_dir, p1_dir, out_path):
    cparam_db = os.path.join(p1_dir, "db_common_param.db")
    daily_db = os.path.join(pc_dir, "db_daily_activity.db")
    gift_db = os.path.join(pc_dir, "db_giftpackage.db")
    exrew_db = os.path.join(pc_dir, "db_exchangereward.db")
    item_db = os.path.join(pc_dir, "db_item.db")
    dung_db = os.path.join(pc_dir, "db_instance_dungeon.db")
    iex_db = os.path.join(p2_dir, "db_item_exchange.db")

    provenance = {}
    for label, path in [
        ("db_common_param.db", cparam_db),
        ("db_daily_activity.db", daily_db),
        ("db_giftpackage.db", gift_db),
        ("db_exchangereward.db", exrew_db),
        ("db_item.db", item_db),
        ("db_instance_dungeon.db", dung_db),
        ("db_item_exchange.db", iex_db),
    ]:
        provenance[label] = {
            "bytes": os.path.getsize(path),
            "sha256": sha256_file(path),
        }

    # 1. Energy constants from official db_common_param.db
    energy = {
        "powerItemId": read_common_i32(cparam_db, "PowerId") or 5,
        "storeEnergyItemId": 6,
        "solventItemId": 10800,
        "astriteItemId": 3,
        "solventEnergyGain": 60,
        "overPowerShopGoodsId": read_common_i32(cparam_db, "OverPowerShopItem") or 17,
        "renewLimit": read_common_i32(cparam_db, "renew_energy_limit") or 240,
        "renewTimespanSec": read_common_i32(cparam_db, "renew_energy_timespan") or 360,
        "storeLimit": read_common_i32(cparam_db, "store_energy_limit") or 480,
        "storeTimespanSec": read_common_i32(cparam_db, "store_energy_timespan") or 720,
        "chargeLimit": read_common_i32(cparam_db, "charge_energy_limit") or 2400,
        "multiExchangeCounts": read_common_i32_list(cparam_db, "MultiExchangeCount") or [1, 2],
        "doubleInstanceRewardCount": read_common_i32(cparam_db, "DoubleInstanceRewardCount") or 3,
        "energySort": read_common_str(cparam_db, "energy_sort") or "6:0,10800:0,3:0",
    }

    # 2. Liveness tiers and tasks from official db_daily_activity.db
    dcon = sqlite3.connect(daily_db)
    liveness_tiers = []
    for _, b in dcon.execute("SELECT Id, BinData FROM liveness ORDER BY Id"):
        fb = FB(b)
        liveness_tiers.append({
            "id": fb.i32(4),
            "goal": fb.i32(6),
            "dropId": fb.i32(8),
        })

    liveness_tasks = {}
    for _, b in dcon.execute("SELECT TaskId, BinData FROM livenesstask ORDER BY TaskId"):
        fb = FB(b)
        tid = fb.i32(4)
        rewards = fb.vec_kv_tables(10)
        pts = 0
        for k, v in rewards:
            if k == 9:
                pts = v
                break
        if pts <= 0 and rewards:
            pts = rewards[0][1]
        liveness_tasks[str(tid)] = {
            "id": tid,
            "updateType": fb.i32(8),
            "points": pts,
            "rewards": rewards,
            "jumpParams": vec_str(fb, 12),
            "unlockCond": fb.i32(14),
            "sortRank": fb.i32(16),
            "accessId": fb.i32(18),
        }
    dcon.close()

    liveness = {
        "livenessItemId": read_common_i32(cparam_db, "LivenessItemId") or 9,
        "taskCount": read_common_i32(cparam_db, "LivenessTaskCount") or 13,
        "tiers": liveness_tiers,
        "tasks": liveness_tasks,
    }

    # 3. GiftPackages from official db_giftpackage.db + Item->Gift mappings from db_item.db
    gcon = sqlite3.connect(gift_db)
    gift_packages = {}
    for _, b in gcon.execute("SELECT Id, BinData FROM giftpackage ORDER BY Id"):
        fb = FB(b)
        gid = fb.i32(4)
        p6 = fb._field_pos(fb.root, 6)
        gtype = b[p6] if p6 else 0
        content = fb.vec_kv_tables(8)
        weights = fb.vec_kv_tables(10) if gtype in (2, 3, 4) else []
        avail = fb.i32(12)
        show_type = fb.i32(14)
        gift_packages[str(gid)] = {
            "id": gid,
            "type": gtype,
            "availableNum": avail,
            "showType": show_type,
            "content": content,
            "weights": weights,
        }
    gcon.close()

    icon = sqlite3.connect(item_db)
    item_to_gift = {}
    item_meta = {}
    for iid, b in icon.execute("SELECT Id, BinData FROM iteminfo ORDER BY Id"):
        fb = FB(b)
        itype = fb.i32(6)
        params = fb.vec_kv_tables(52)
        show_use = fb.bool(54)
        # ItemType 11 (gift packs) or any item with ParamKey 2/4 pointing into db_giftpackage
        gift_id = 0
        for pk, pv in params:
            if pk in (2, 4) and str(pv) in gift_packages:
                gift_id = pv
                break
        if gift_id > 0:
            item_to_gift[str(iid)] = gift_id
        if iid in (2, 3, 4, 5, 6, 9, 10800) or gift_id > 0:
            item_meta[str(iid)] = {
                "itemType": itype,
                "showUseButton": show_use,
                "maxStack": fb.i32(36) if fb.i32(36) > 0 else 9999,
                "maxCap": fb.i32(34) if fb.i32(34) > 0 else 999999999,
            }
    icon.close()

    # 4. Official ItemExchange table from db_item_exchange.db
    ixcon = sqlite3.connect(iex_db)
    item_exchange = {}
    for _, _, b in ixcon.execute("SELECT ItemId, Times, BinData FROM itemexchangecontent ORDER BY ItemId, Times"):
        fb = FB(b)
        iid = fb.i32(4)
        times = fb.i32(6)
        gain = fb.i32(8)
        cost = fb.vec_kv_tables(10)
        item_exchange.setdefault(str(iid), []).append({
            "times": times,
            "gainCount": gain,
            "cost": cost,
        })
    ixcon.close()

    # 5. Official ExchangeReward + SharedLimits + Dungeon->ExchangeReward mapping
    econ = sqlite3.connect(exrew_db)
    exchange_shared = {}
    for _, b in econ.execute("SELECT Id, BinData FROM exchangeshared ORDER BY Id"):
        fb = FB(b)
        sid = fb.i32(4)
        exchange_shared[str(sid)] = {
            "id": sid,
            "maxCount": fb.i32(6),
            "refreshId": fb.i32(8),
            "type": fb.i32(10),
        }

    exchange_rewards = {}
    for _, b in econ.execute("SELECT Id, BinData FROM exchangereward ORDER BY Id"):
        fb = FB(b)
        eid = fb.i32(4)
        exchange_rewards[str(eid)] = {
            "id": eid,
            "sharedId": fb.i32(6),
            "maxCount": fb.i32(8),
            "cost": fb.vec_kv_tables(10),
            "rewardByWorldLevel": fb.vec_kv_tables(12),
        }
    econ.close()

    dung_con = sqlite3.connect(dung_db)
    dungeon_to_exchange = {}
    for iid, b in dung_con.execute("SELECT Id, BinData FROM instancedungeon ORDER BY Id"):
        fb = FB(b)
        r64 = fb.i32(64)
        r62 = fb.i32(62)
        if r64 > 0 and str(r64) in exchange_rewards:
            dungeon_to_exchange[str(iid)] = r64
        elif r62 > 0 and str(r62) in exchange_rewards:
            dungeon_to_exchange[str(iid)] = r62
    dung_con.close()

    payload = {
        "schema": "wuwa_v4_daily_loop.v1",
        "executor": "Gemini Neon",
        "provenance": provenance,
        "energy": energy,
        "liveness": liveness,
        "gifts": {
            "itemToGift": item_to_gift,
            "packages": gift_packages,
            "itemMeta": item_meta,
        },
        "itemExchange": item_exchange,
        "exchangeRewards": {
            "shared": exchange_shared,
            "rewards": exchange_rewards,
            "dungeonToExchangeReward": dungeon_to_exchange,
        },
    }

    os.makedirs(os.path.dirname(out_path), exist_ok=True)
    with open(out_path, "w", encoding="utf-8") as f:
        json.dump(payload, f, separators=(",", ":"), sort_keys=True)
    print(
        f"Exported {out_path}: "
        f"livenessTiers={len(liveness_tiers)}, livenessTasks={len(liveness_tasks)}, "
        f"giftPackages={len(gift_packages)}, itemToGift={len(item_to_gift)}, "
        f"itemExchange={len(item_exchange)}, exchangeRewards={len(exchange_rewards)}, "
        f"dungeonToExchange={len(dungeon_to_exchange)}"
    )


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--pc-dir", default="/home/antigravity/downloads_r4_03/pc40_db")
    ap.add_argument("--p2-dir", default="/home/antigravity/downloads_r4_03/unpacked/pakchunk2-Android_ASTC/Client/Content/Aki/ConfigDB")
    ap.add_argument("--p1-dir", default="/home/antigravity/downloads_r4_03/p1_db")
    ap.add_argument("--out", default="data/candidate_4_0/daily_loop_4_0.json")
    args = ap.parse_args()
    export_daily_loop(args.pc_dir, args.p2_dir, args.p1_dir, args.out)
