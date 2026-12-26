#!/usr/bin/env python3
"""Export verified 4.0 LIVE role EXP items, level curves, breakthrough caps, and EXP credit ratio.

Executor: Gemini Neon

Reads official 4.0 LIVE ConfigDB SQLite databases (FlatBuffers BinData using exact vtable offsets
verified directly from official 4.0.11 Aki.Generated.dll):
  - db_role.db          : roleexpitem (Id, BasicExp), roleinfo (Id, QualityId, RoleType, MaxLevel, LevelConsumeId, BreachId)
  - db_role_level.db    : rolelevelconsume (ConsumeGroupId, Level, ExpCount), rolebreach (BreachGroupId, BreachLevel, MaxLevel)
  - db_item.db          : iteminfo (Id, ItemType, MainTypeId, MaxStackableNum, ShowUseButton) for exp items & currency 2
  - db_common_param.db  : commonparam (ExpConversionCount)
"""
from __future__ import annotations

import argparse
import hashlib
import json
import pathlib
import sqlite3
import struct
from typing import Any


def sha256_file(path: pathlib.Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def fb_root(buf: bytes) -> int:
    return struct.unpack_from("<I", buf, 0)[0]


def fb_field_off(buf: bytes, tbl: int, voff: int) -> int:
    vtable = tbl - struct.unpack_from("<i", buf, tbl)[0]
    vlen = struct.unpack_from("<H", buf, vtable)[0]
    if voff >= vlen:
        return 0
    foff = struct.unpack_from("<H", buf, vtable + voff)[0]
    return (tbl + foff) if foff else 0


def fb_i32(buf: bytes, tbl: int, voff: int, default: int = 0) -> int:
    p = fb_field_off(buf, tbl, voff)
    return struct.unpack_from("<i", buf, p)[0] if p else default


def fb_bool(buf: bytes, tbl: int, voff: int, default: bool = False) -> bool:
    p = fb_field_off(buf, tbl, voff)
    return bool(buf[p]) if p else default


def open_ro(path: pathlib.Path) -> sqlite3.Connection:
    return sqlite3.connect(f"file:{path.as_posix()}?mode=ro&immutable=1", uri=True)


def main() -> int:
    ap = argparse.ArgumentParser(description="Export verified 4.0 LIVE role growth rules from official ConfigDB SQLite.")
    ap.add_argument("--role-db", required=True, help="Path to 4.0 db_role.db")
    ap.add_argument("--role-level-db", required=True, help="Path to 4.0 db_role_level.db")
    ap.add_argument("--item-db", required=True, help="Path to 4.0 db_item.db")
    ap.add_argument("--common-param-db", required=True, help="Path to 4.0 db_common_param.db")
    ap.add_argument("--out", required=True, help="Output JSON path (e.g. data/candidate_4_0/role_growth_4_0.json)")
    args = ap.parse_args()

    role_db = pathlib.Path(args.role_db)
    role_level_db = pathlib.Path(args.role_level_db)
    item_db = pathlib.Path(args.item_db)
    common_db = pathlib.Path(args.common_param_db)

    # 1) db_role.db :: roleexpitem + roleinfo
    role_exp_items: dict[str, dict[str, Any]] = {}
    roles: dict[str, dict[str, Any]] = {}
    with open_ro(role_db) as con:
        for row_id, blob in con.execute("SELECT Id, BinData FROM roleexpitem ORDER BY Id"):
            t = fb_root(blob)
            fid = fb_i32(blob, t, 4)
            basic_exp = fb_i32(blob, t, 6)
            if fid != row_id or basic_exp <= 0:
                raise ValueError(f"Invalid roleexpitem row_id={row_id} fb_id={fid} basic_exp={basic_exp}")
            role_exp_items[str(fid)] = {"id": fid, "basicExp": basic_exp}

        for row_id, blob in con.execute("SELECT Id, BinData FROM roleinfo ORDER BY Id"):
            t = fb_root(blob)
            fid = fb_i32(blob, t, 4)
            if fid != row_id:
                raise ValueError(f"roleinfo mismatch row_id={row_id} fb_id={fid}")
            roles[str(fid)] = {
                "qualityId": fb_i32(blob, t, 6),
                "roleType": fb_i32(blob, t, 8),
                "maxLevel": fb_i32(blob, t, 70),
                "levelConsumeId": fb_i32(blob, t, 72),
                "breachId": fb_i32(blob, t, 74),
            }

    # 2) db_item.db :: iteminfo metadata for roleExpItems & shell credit (ItemId=2)
    item_check_ids = sorted(int(k) for k in role_exp_items) + [2]
    shell_credit_max_stack = 99999999
    with open_ro(item_db) as con:
        q = f"SELECT Id, BinData FROM iteminfo WHERE Id IN ({','.join('?' for _ in item_check_ids)}) ORDER BY Id"
        for row_id, blob in con.execute(q, item_check_ids):
            t = fb_root(blob)
            fid = fb_i32(blob, t, 4)
            if fid != row_id:
                raise ValueError(f"iteminfo mismatch row_id={row_id} fb_id={fid}")
            max_cap = fb_i32(blob, t, 38, 999999999)
            max_stack = fb_i32(blob, t, 40, 99999999)
            if fid == 2:
                shell_credit_max_stack = max_stack
            elif str(fid) in role_exp_items:
                role_exp_items[str(fid)].update(
                    {
                        "itemType": fb_i32(blob, t, 6),
                        "mainTypeId": fb_i32(blob, t, 30),
                        "maxCapacity": max_cap,
                        "maxStackableNum": max_stack,
                        "showUseButton": fb_bool(blob, t, 54, False),
                    }
                )

    # 3) db_role_level.db :: rolelevelconsume + rolebreach
    level_curves: dict[str, dict[str, int]] = {}
    breach_caps: dict[str, dict[str, int]] = {}
    with open_ro(role_level_db) as con:
        for row_id, blob in con.execute("SELECT Id, BinData FROM rolelevelconsume ORDER BY Id"):
            t = fb_root(blob)
            cg = str(fb_i32(blob, t, 6))
            lv = str(fb_i32(blob, t, 8))
            exp_cnt = fb_i32(blob, t, 10)
            level_curves.setdefault(cg, {})[lv] = exp_cnt

        for row_id, blob in con.execute("SELECT Id, BinData FROM rolebreach ORDER BY Id"):
            t = fb_root(blob)
            bg = str(fb_i32(blob, t, 6))
            blv = str(fb_i32(blob, t, 8))
            mlv = fb_i32(blob, t, 10)
            breach_caps.setdefault(bg, {})[blv] = mlv

    # 4) db_common_param.db :: ExpConversionCount & bag_size
    with open_ro(common_db) as con:
        row = con.execute("SELECT BinData FROM commonparam WHERE KeyName = 'ExpConversionCount'").fetchone()
        if not row or len(row[0]) < 4:
            raise ValueError("ExpConversionCount not found in db_common_param.db")
        exp_conversion_count = struct.unpack_from("<i", row[0], 0)[0]
        row_bag = con.execute("SELECT BinData FROM commonparam WHERE KeyName = 'bag_size'").fetchone()
        if not row_bag or len(row_bag[0]) < 4:
            raise ValueError("bag_size not found in db_common_param.db")
        bag_slot_capacity = struct.unpack_from("<i", row_bag[0], 0)[0]

    out_obj = {
        "schema": "wuwa_4.0.role_growth.v1",
        "executor": "Gemini Neon",
        "sources": {
            "db_role.db": {
                "origin": "official PC 4.0.0 pakchunk44-WindowsNoEditor.pak",
                "sha256": sha256_file(role_db),
                "bytes": role_db.stat().st_size,
                "tables": ["roleexpitem", "roleinfo"],
            },
            "db_role_level.db": {
                "origin": "official PC 4.0.0 pakchunk44-WindowsNoEditor.pak",
                "sha256": sha256_file(role_level_db),
                "bytes": role_level_db.stat().st_size,
                "tables": ["rolelevelconsume", "rolebreach"],
            },
            "db_item.db": {
                "origin": "official PC 4.0.0 pakchunk44-WindowsNoEditor.pak",
                "sha256": sha256_file(item_db),
                "bytes": item_db.stat().st_size,
                "tables": ["iteminfo(MaxCapcity,MaxStackableNum,ShowUseButton)"],
            },
            "db_common_param.db": {
                "origin": "official Android 4.0.1 APK pakchunk1-Android_ASTC.pak",
                "sha256": sha256_file(common_db),
                "bytes": common_db.stat().st_size,
                "tables": ["commonparam(ExpConversionCount,bag_size)"],
            },
            "client_il_formula_evidence": {
                "assembly": "Aki.Game.dll (Android 4.0.11 pakchunk18-Android_ASTC_P.pak, sha256=2e91779af58e3d2a1a62c038cb86c1ec0e7582d2c76b7c5e7411eabfe63ef5a2)",
                "role_level_up_rpc": "RoleController::SendPbUpLevelRoleRequest -> 22518 PbUpLevelRoleRequest / 23120 PbUpLevelRoleResponse + 20088 PbRoleExpNotify",
                "shell_credit_formula": "RoleModel::GetMoneyToLevelUp: ceil(effectiveExp * ExpConversionCount / 1000.0)",
                "overflow_refund_formula": "RoleModel::CalculateExpBackItem (IL 0000..0066): greedy descending floor(overExp/BasicExp) & overExp%BasicExp; sub-unit remainder < minBasicExp (1000) cannot form any RoleExpItem and is explicitly discarded (cf. Lv1->20 total 33,300 mod 1000 = 300)",
            },
        },
        "shellCreditItemId": 2,
        "shellCreditMaxStack": shell_credit_max_stack,
        "bagSlotCapacity": bag_slot_capacity,
        "expConversionCount": exp_conversion_count,
        "expConversionDivisor": 1000,
        "roleExpItems": role_exp_items,
        "roles": roles,
        "levelCurves": level_curves,
        "breachCaps": breach_caps,
    }

    out_path = pathlib.Path(args.out)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_text(json.dumps(out_obj, ensure_ascii=False, indent=2, sort_keys=True) + "\n", encoding="utf-8", newline="\n")
    print(
        f"Exported {out_path}: expItems={len(role_exp_items)} roles={len(roles)} "
        f"curves={len(level_curves)} breachGroups={len(breach_caps)} "
        f"expConversionCount={exp_conversion_count} sha256={sha256_file(out_path)}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
