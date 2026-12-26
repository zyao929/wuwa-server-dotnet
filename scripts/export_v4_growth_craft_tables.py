#!/usr/bin/env python3
"""
Reproducible exporter for official 4.0 LIVE Plan 3 tables:
1) data/candidate_4_0/role_stats_skills_4_0.json:
   - Role base properties & level/breach growth (db_property.db, db_role.db)
   - Weapon base/sub properties & growth curves (db_weapon.db, db_property.db)
   - Phantom growth, main prop items, and Sonata fetter 2pc/5pc bonuses (db_phantom.db)
   - Skill definitions, official per-level consume materials, SkillTree nodes/stat bonuses/costs,
     exact RoleBreach unlock conditions, and official ResonantChain Waveband costs
     (db_skill.db, db_skillTree.db, db_resonate_chain.db, db_condition.db)
2) data/candidate_4_0/craft_4_0.json:
   - Synthesis formulas, proficiency levels, MaterialReplace groups & exchange params (db_compose.db)
   - Weapon Forge formulas (db_forge.db)
   - Cooking formulas, proficiency levels, processed foods, and character specialty dishes (db_cook.db)

Executor: Gemini Neon
"""
import argparse, json, os, re, sqlite3, struct, sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from export_v4_gameplay_tables import FB, sha256_file


def read_subtable_prop_float(fb, voff, tpos=None):
    """Reads a FlatBuffers single subtable {Id@4: int32, Value@6: float32, IsRatio@8: bool}."""
    p = fb._field_pos(fb.root if tpos is None else tpos, voff)
    if not p:
        return None
    tp = p + struct.unpack_from("<I", fb.buf, p)[0]
    vt_rel = struct.unpack_from("<i", fb.buf, tp)[0]
    vt = tp - vt_rel
    vtl = struct.unpack_from("<H", fb.buf, vt)[0]

    def fpos(vo):
        if vo >= vtl:
            return 0
        fo = struct.unpack_from("<H", fb.buf, vt + vo)[0]
        return tp + fo if fo else 0

    p4, p6, p8 = fpos(4), fpos(6), fpos(8)
    pid = struct.unpack_from("<i", fb.buf, p4)[0] if p4 else 0
    val = struct.unpack_from("<f", fb.buf, p6)[0] if p6 else 0.0
    is_ratio = (fb.buf[p8] != 0) if p8 else False
    if pid == 0 and val == 0.0:
        return None
    return [pid, round(float(val), 6), 1 if is_ratio else 0]


def read_vec_subtable_prop_float(fb, voff, tpos=None):
    """Reads a FlatBuffers vector of {Id@4: int32, Value@6: float32, IsRatio@8: bool} tables."""
    p = fb._field_pos(fb.root if tpos is None else tpos, voff)
    if not p:
        return []
    vp = p + struct.unpack_from("<I", fb.buf, p)[0]
    n = struct.unpack_from("<I", fb.buf, vp)[0]
    out = []
    for i in range(n):
        ep = vp + 4 + i * 4
        tp = ep + struct.unpack_from("<I", fb.buf, ep)[0]
        vt_rel = struct.unpack_from("<i", fb.buf, tp)[0]
        vt = tp - vt_rel
        vtl = struct.unpack_from("<H", fb.buf, vt)[0]

        def fpos(vo):
            if vo >= vtl:
                return 0
            fo = struct.unpack_from("<H", fb.buf, vt + vo)[0]
            return tp + fo if fo else 0

        p4, p6, p8 = fpos(4), fpos(6), fpos(8)
        pid = struct.unpack_from("<i", fb.buf, p4)[0] if p4 else 0
        val = struct.unpack_from("<f", fb.buf, p6)[0] if p6 else 0.0
        is_ratio = (fb.buf[p8] != 0) if p8 else False
        if pid != 0:
            out.append([pid, round(float(val), 6), 1 if is_ratio else 0])
    return out


def read_single_subtable_i32_map(fb, voff):
    p = fb._field_pos(fb.root, voff)
    if not p:
        return {}
    tp = p + struct.unpack_from("<I", fb.buf, p)[0]
    vt_rel = struct.unpack_from("<i", fb.buf, tp)[0]
    vt = tp - vt_rel
    vtl = struct.unpack_from("<H", fb.buf, vt)[0]
    res = {}
    for vo in range(4, vtl, 2):
        fo = struct.unpack_from("<H", fb.buf, vt + vo)[0]
        if fo and tp + fo + 4 <= len(fb.buf):
            res[vo] = struct.unpack_from("<i", fb.buf, tp + fo)[0]
    return res


def export_role_stats_skills(pc_dir, p2_dir, out_path):
    prop_db = os.path.join(p2_dir, "db_property.db")
    stree_db = os.path.join(p2_dir, "db_skillTree.db")
    role_db = os.path.join(pc_dir, "db_role.db")
    wep_db = os.path.join(pc_dir, "db_weapon.db")
    ph_db = os.path.join(pc_dir, "db_phantom.db")
    sk_db = os.path.join(pc_dir, "db_skill.db")
    rc_db = os.path.join(pc_dir, "db_resonate_chain.db")
    cond_db = os.path.join(pc_dir, "db_condition.db")

    provenance = {}
    for label, path in [
        ("db_property.db", prop_db),
        ("db_skillTree.db", stree_db),
        ("db_role.db", role_db),
        ("db_weapon.db", wep_db),
        ("db_phantom.db", ph_db),
        ("db_skill.db", sk_db),
        ("db_resonate_chain.db", rc_db),
        ("db_condition.db", cond_db),
    ]:
        provenance[label] = {"bytes": os.path.getsize(path), "sha256": sha256_file(path)}

    # 1. Role links from db_role.db :: roleinfo
    rcon = sqlite3.connect(role_db)
    role_links = {}
    needed_prop_ids = set()
    for rid, b in rcon.execute("SELECT Id, BinData FROM roleinfo ORDER BY Id"):
        fb = FB(b)
        prop_id = fb.i32(74)
        if prop_id > 0:
            needed_prop_ids.add(prop_id)
        role_links[str(rid)] = {
            "maxLevel": fb.i32(70) or 90,
            "levelConsumeId": fb.i32(72),
            "propertyId": prop_id,
            "skillGroupId": fb.i32(76),
            "skillTreeGroupId": fb.i32(78),
            "breachId": fb.i32(80),
            "resonantChainGroupId": fb.i32(82),
        }
    rcon.close()

    # 2. Base properties & growth curves from db_property.db
    pcon = sqlite3.connect(prop_db)
    base_props = {}
    # Key combat attribute columns verified from baseproperty vtable (voff = 4 + PropertyId * 2):
    # 2=LifeMax@8, 7=Atk@18, 8=Crit@20, 9=CritDamage@22, 10=Def@24, 11=EnergyEfficiency@26,
    # 12..35 damage/resistance/heal stats
    tracked_prop_ids = [2, 7, 8, 9, 10, 11, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35]
    for pid, b in pcon.execute("SELECT Id, BinData FROM baseproperty ORDER BY Id"):
        if pid not in needed_prop_ids:
            continue
        fb = FB(b)
        entry = {}
        for attr_id in tracked_prop_ids:
            val = fb.i32(4 + attr_id * 2)
            if val != 0:
                entry[str(attr_id)] = val
        base_props[str(pid)] = entry

    role_growth = {}
    for _, lv, br, b in pcon.execute("SELECT Id, Level, BreachLevel, BinData FROM rolepropertygrowth ORDER BY Level, BreachLevel"):
        fb = FB(b)
        role_growth[f"{lv}:{br}"] = [fb.i32(10), fb.i32(12), fb.i32(14)]

    weapon_growth = {}
    for _, cid, lv, br, b in pcon.execute("SELECT Id, CurveId, Level, BreachLevel, BinData FROM weaponpropertygrowth ORDER BY CurveId, Level, BreachLevel"):
        fb = FB(b)
        weapon_growth[f"{cid}:{lv}:{br}"] = fb.i32(12)
    pcon.close()

    # 3. Weapon stats from db_weapon.db :: weaponconf
    wcon = sqlite3.connect(wep_db)
    weapon_stats = {}
    for wid, b in wcon.execute("SELECT ItemId, BinData FROM weaponconf ORDER BY ItemId"):
        fb = FB(b)
        p1 = read_subtable_prop_float(fb, 24)
        c1 = fb.i32(26)
        p2 = read_subtable_prop_float(fb, 28)
        c2 = fb.i32(30)
        weapon_stats[str(wid)] = {
            "firstProp": p1,
            "firstCurve": c1,
            "secondProp": p2,
            "secondCurve": c2,
        }
    wcon.close()

    # 4. Phantom growth, main prop items, and Sonata fetters from db_phantom.db
    phcon = sqlite3.connect(ph_db)
    phantom_growth = {}
    for _, gid, lv, b in phcon.execute("SELECT Id, GrowthId, Level, BinData FROM phantomgrowth ORDER BY GrowthId, Level"):
        fb = FB(b)
        phantom_growth[f"{gid}:{lv}"] = fb.i32(10)

    phantom_main_items = {}
    for mid, b in phcon.execute("SELECT Id, BinData FROM phantommainpropitem ORDER BY Id"):
        fb = FB(b)
        phantom_main_items[str(mid)] = {
            "propId": fb.i32(6),
            "addType": fb.i32(8),
            "value": fb.i32(10),
            "growthId": fb.i32(12),
        }

    phantom_fetters = {}
    for fid, b in phcon.execute("SELECT Id, BinData FROM phantomfetter ORDER BY Id"):
        fb = FB(b)
        props = read_vec_subtable_prop_float(fb, 10)
        if props:
            phantom_fetters[str(fid)] = props

    phantom_fetter_groups = {}
    for fgid, b in phcon.execute("SELECT Id, BinData FROM phantomfettergroup ORDER BY Id"):
        fb = FB(b)
        pairs = fb.vec_kv_tables(6)
        if pairs:
            phantom_fetter_groups[str(fgid)] = pairs
    phcon.close()

    # 5. Exact RoleBreach condition thresholds from db_condition.db
    ccon = sqlite3.connect(cond_db)
    breach_conds = {}
    for cid, b in ccon.execute("SELECT Id, BinData FROM condition WHERE Id BETWEEN 500001 AND 500020 ORDER BY Id"):
        txt = b.decode("ascii", "ignore")
        if "RoleBreach" in txt:
            # Extract ASCII tokens right before 'Breach'
            toks = [t for t in txt.split("\x00") if t and any(ch.isalnum() for ch in t)]
            for i, t in enumerate(toks):
                if t == "Breach" and i > 0 and toks[i - 1].isdigit():
                    breach_conds[str(cid)] = int(toks[i - 1])
                    break
    ccon.close()

    # 6. Official Skill & SkillLevel consume tables from db_skill.db
    skcon = sqlite3.connect(sk_db)
    skills = {}
    for sid, sgrp, b in skcon.execute("SELECT Id, SkillGroupId, BinData FROM skill ORDER BY Id"):
        fb = FB(b)
        skills[str(sid)] = {
            "groupId": sgrp,
            "skillType": fb.i32(8),
            "levelGroupId": fb.i32(16),
            "maxLevel": fb.i32(20) or 10,
        }

    skill_levels = {}
    for _, lgrp, slv, b in skcon.execute("SELECT Id, SkillLevelGroupId, SkillId, BinData FROM skilllevel ORDER BY SkillLevelGroupId, SkillId"):
        fb = FB(b)
        cons = fb.vec_kv_tables(12)
        cond = fb.i32(14)
        if cons or cond > 0:
            skill_levels.setdefault(str(lgrp), {})[str(slv)] = {
                "condId": cond,
                "consume": cons,
            }
    skcon.close()

    # 7. Official SkillTree nodes (skill nodes + stat bonus nodes) from db_skillTree.db
    stcon = sqlite3.connect(stree_db)
    skill_trees = {}
    for nid, nidx, ngrp, b in stcon.execute("SELECT Id, NodeIndex, NodeGroup, BinData FROM skilltree ORDER BY NodeGroup, NodeIndex"):
        fb = FB(b)
        ntype = fb.i32(12)
        props = read_vec_subtable_prop_float(fb, 32) if ntype == 4 else []
        cons = fb.vec_kv_tables(34)
        unlock = fb.i32(36) if ntype == 4 else fb.i32(32)
        # Note: for non-NodeType-4 nodes, check whether voff 36 holds unlock condition too
        if unlock == 0 and fb.i32(36) > 0:
            unlock = fb.i32(36)
        skill_trees[str(nid)] = {
            "id": nid,
            "nodeIndex": nidx,
            "nodeGroup": ngrp,
            "nodeType": ntype,
            "parents": fb.vec_i32(10),
            "skillId": fb.i32(18),
            "props": props,
            "consume": cons,
            "unlockCond": unlock,
        }
    stcon.close()

    # 8. Official ResonantChain consume tables from db_resonate_chain.db
    rccon = sqlite3.connect(rc_db)
    res_chains = {}
    for cid, gid, gidx, b in rccon.execute("SELECT Id, GroupId, GroupIndex, BinData FROM resonantchain ORDER BY GroupId, GroupIndex"):
        fb = FB(b)
        cons = fb.vec_kv_tables(24)
        res_chains.setdefault(str(gid), {})[str(gidx)] = {
            "id": cid,
            "consume": cons,
        }
    rccon.close()

    payload = {
        "schema": "wuwa_v4_role_stats_skills.v1",
        "executor": "Gemini Neon",
        "provenance": provenance,
        "roleLinks": role_links,
        "baseProperties": base_props,
        "roleGrowth": role_growth,
        "weaponStats": weapon_stats,
        "weaponGrowth": weapon_growth,
        "phantomGrowth": phantom_growth,
        "phantomMainPropItems": phantom_main_items,
        "phantomFetters": phantom_fetters,
        "phantomFetterGroups": phantom_fetter_groups,
        "skillBreachConds": breach_conds,
        "skills": skills,
        "skillLevels": skill_levels,
        "skillTrees": skill_trees,
        "resonantChains": res_chains,
    }
    os.makedirs(os.path.dirname(out_path), exist_ok=True)
    with open(out_path, "w", encoding="utf-8") as f:
        json.dump(payload, f, separators=(",", ":"), sort_keys=True)
    print(
        f"Exported {out_path}: roles={len(role_links)}, baseProps={len(base_props)}, "
        f"weapons={len(weapon_stats)}, fetters={len(phantom_fetters)}, skills={len(skills)}, "
        f"skillLevelGroups={len(skill_levels)}, skillTreeNodes={len(skill_trees)}, "
        f"resonantChainGroups={len(res_chains)}, breachConds={breach_conds}"
    )


def export_craft(pc_dir, out_path):
    comp_db = os.path.join(pc_dir, "db_compose.db")
    forge_db = os.path.join(pc_dir, "db_forge.db")
    cook_db = os.path.join(pc_dir, "db_cook.db")

    provenance = {}
    for label, path in [
        ("db_compose.db", comp_db),
        ("db_forge.db", forge_db),
        ("db_cook.db", cook_db),
    ]:
        provenance[label] = {"bytes": os.path.getsize(path), "sha256": sha256_file(path)}

    # 1. Synthesis + MaterialReplace (db_compose.db)
    ccon = sqlite3.connect(comp_db)
    synth_formulas = {}
    for fid, fitem, item_id, ftype, igroup, b in ccon.execute(
        "SELECT Id, FormulaItemId, ItemId, FormulaType, ItemGroup, BinData FROM synthesisformula ORDER BY Id"
    ):
        fb = FB(b)
        p30 = fb._field_pos(fb.root, 30)
        # Default unlocked when FormulaItemId == 0 or Unlock byte == 1
        unlock_byte = (b[p30] != 0) if p30 else True
        default_unlock = unlock_byte if fitem > 0 else True
        synth_formulas[str(fid)] = {
            "id": fid,
            "formulaItemId": fitem,
            "itemId": item_id,
            "formulaType": ftype,
            "itemGroup": igroup,
            "proficiency": fb.i32(22),
            "maxProficiencyCount": fb.i32(24),
            "typeId": fb.i32(26),
            "unlock": default_unlock,
            "limitCount": fb.i32(32),
            "permanentLimit": fb.i32(34),
            "consume": fb.vec_kv_tables(16),
        }

    synth_levels = []
    for lid, b in ccon.execute("SELECT Id, BinData FROM synthesislevel ORDER BY Id"):
        fb = FB(b)
        synth_levels.append({
            "id": lid,
            "completeness": fb.i32(8),
            "dropId": fb.i32(14),
        })

    mat_replace = {}
    for iid, gid, b in ccon.execute("SELECT ItemId, GroupId, BinData FROM materialreplace ORDER BY ItemId"):
        fb = FB(b)
        ex_param = fb.i32(12) or 1
        mat_replace[str(iid)] = {
            "itemId": iid,
            "groupId": gid,
            "showGroupId": fb.i32(8),
            "exchangeParamId": ex_param,
        }

    ex_params = {}
    for pid, b in ccon.execute("SELECT Id, BinData FROM exchangeparam ORDER BY Id"):
        fb = FB(b)
        p8 = fb._field_pos(fb.root, 8)
        sub = read_single_subtable_i32_map(fb, 10)
        ex_params[str(pid)] = {
            "id": pid,
            "exchangeType": fb.i32(6),
            "isSingleDirection": bool(b[p8]) if p8 else False,
            "targetItemId": sub.get(4, 0),
            "consumeRatio": sub.get(6, 2),
        }
    ccon.close()

    # 2. Forge (db_forge.db)
    fcon = sqlite3.connect(forge_db)
    forge_formulas = {}
    for fid, fitem, item_id, tid, unlock_col, b in fcon.execute(
        "SELECT Id, FormulaItemId, ItemId, TypeId, Unlock, BinData FROM forgeformula ORDER BY Id"
    ):
        fb = FB(b)
        forge_formulas[str(fid)] = {
            "id": fid,
            "formulaItemId": fitem,
            "itemId": item_id,
            "typeId": tid,
            "unlock": bool(unlock_col) or fitem == 0,
            "consume": fb.vec_kv_tables(18),
        }
    fcon.close()

    # 3. Cook (db_cook.db)
    kcon = sqlite3.connect(cook_db)
    cook_formulas = {}
    for fid, fitem, food_id, tid, unlock_col, b in kcon.execute(
        "SELECT Id, FormulaItemId, FoodItemId, TypeId, Unlock, BinData FROM cookformula ORDER BY Id"
    ):
        fb = FB(b)
        cook_formulas[str(fid)] = {
            "id": fid,
            "formulaItemId": fitem,
            "foodItemId": food_id,
            "typeId": tid,
            "unlock": bool(unlock_col) or fitem == 0,
            "proficiency": fb.i32(18),
            "maxProficiencyCount": fb.i32(20),
            "consume": fb.vec_kv_tables(16),
        }

    cook_levels = []
    for lid, b in kcon.execute("SELECT Id, BinData FROM cooklevel ORDER BY Id"):
        fb = FB(b)
        cook_levels.append({
            "id": lid,
            "completeness": fb.i32(8),
            "dropId": fb.i32(14),
        })

    cook_processed = {}
    for pid, final_id, unlock_col, b in kcon.execute(
        "SELECT Id, FinalItemId, Unlock, BinData FROM cookprocessed ORDER BY Id"
    ):
        fb = FB(b)
        cook_processed[str(pid)] = {
            "id": pid,
            "finalItemId": final_id,
            "unlock": bool(unlock_col),
            "consume": fb.vec_kv_tables(12),
        }

    special_cook = {}
    for sid, b in kcon.execute("SELECT Id, BinData FROM specialcook ORDER BY Id"):
        fb = FB(b)
        rid = fb.i32(6)
        fid = fb.i32(8)
        special_cook[f"{rid}:{fid}"] = {
            "id": sid,
            "roleId": rid,
            "formulaId": fid,
            "probability": fb.i32(10),
            "itemId": fb.i32(12),
        }
    kcon.close()

    payload = {
        "schema": "wuwa_v4_craft.v1",
        "executor": "Gemini Neon",
        "provenance": provenance,
        "synthesis": {
            "formulas": synth_formulas,
            "levels": synth_levels,
            "materialReplace": mat_replace,
            "exchangeParams": ex_params,
        },
        "forge": {
            "formulas": forge_formulas,
        },
        "cook": {
            "formulas": cook_formulas,
            "levels": cook_levels,
            "processed": cook_processed,
            "specialCook": special_cook,
        },
    }
    os.makedirs(os.path.dirname(out_path), exist_ok=True)
    with open(out_path, "w", encoding="utf-8") as f:
        json.dump(payload, f, separators=(",", ":"), sort_keys=True)
    print(
        f"Exported {out_path}: synthFormulas={len(synth_formulas)}, matReplace={len(mat_replace)}, "
        f"forgeFormulas={len(forge_formulas)}, cookFormulas={len(cook_formulas)}, "
        f"cookProcessed={len(cook_processed)}, specialCook={len(special_cook)}"
    )


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--pc-dir", default="/home/antigravity/downloads_r4_03/pc40_db")
    ap.add_argument("--p2-dir", default="/home/antigravity/downloads_r4_03/unpacked/pakchunk2-Android_ASTC/Client/Content/Aki/ConfigDB")
    ap.add_argument("--out-stats", default="data/candidate_4_0/role_stats_skills_4_0.json")
    ap.add_argument("--out-craft", default="data/candidate_4_0/craft_4_0.json")
    args = ap.parse_args()
    export_role_stats_skills(args.pc_dir, args.p2_dir, args.out_stats)
    export_craft(args.pc_dir, args.out_craft)
