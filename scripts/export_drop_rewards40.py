#!/usr/bin/env python3
"""Audit-grade exporter for official Mystic/Wuwa 3.8 db_drop.db reward tables.

Schema evidence (official client 3.8 Core/Define/Config JS, generated FlatBuffers readers):
  DropPackage.js : Id(int32@4), ShowBg(bool@6), Title(string@8), DropPlan(int32@10),
                   DropPreview(vector<DicIntInt{key@4, value@6}>@12).  DicIntInt.value() returns 0 when absent.
  DropPlan.js    : Id(int32@4)  -- the table has NO other fields in 3.8 binary.
  DropGroup.js   : UnitId(int32@4), GroupId(int32@6), MinNum(int32@8), MaxNum(int32@10),
                   Interval(int32@12), DropShowPlan(int32@14, default 1).
  DropShowPlan.js: Id(int32@4), Force[], Angle[], VerticalAngle[], ShowBg(@12), ShowTime(@14),
                   ShowCout(@16), Adsorption(@18).
  dropunit       : raw 16-byte struct {itemId, minNum, maxNum, flag} with Id primary key (no FlatBuffer table).
                   Evidence: export_dropunit.py + old server combat.js + raw bytes; not in client Config classes.

Reference relations actually observed in 3.8 (no guessed fields):
  - Every DropPackage.DropPlan resolves to a DropPlan.Id (1..5) -> no further fields exist on DropPlan.
  - DropPackage.DropPreview is the only reachable explicit item map from DropPackage.
  - No schema field in DropPlan/DropPackage points to DropGroup or dropunit.
  - DropGroup.GroupId == DropPackage.Id for 346 groups (111 of the 1319 empty-preview packages).
  - DropGroup.UnitId -> dropunit.Id matches only 29 of 13348 members (0.22%), so it is not a reliable FK.
  - DropGroup.UnitId -> DropPackage.Id matches 73 of 434 members for the 111 same-id empty groups
    (candidate nested package references). All candidate chains are reported separately as UNCONFIRMED;
    no candidate is promoted into fixed grant items.

Output format (data/drop_rewards.json):
  {"schema":..., "generatedFrom":..., "summary":..., "diagnostics":...,
   "packages": {"<id>": {"id":..,"dropPlan":..,"showBg":..,"title":..,
      "preview":[[itemId,valueOrZero],...], "previewHasAbsentValue":[itemIds...],
      "items":[[itemId,count],...],          # direct DropPreview only, official default 0 if absent
      "source":"drop_preview"|"group_candidate"|"empty",
      "status":"fixed_preview"|"group_candidate_resolved"|"group_candidate_partial"
               |"group_candidate_unresolved"|"empty_no_group"|"parse_error",
      "group":{...optional candidate group detail...}}}}

Run: python3 scripts/export_drop_rewards.py [db_drop.db] [out.json]
"""
import sqlite3, struct, json, sys, os, pathlib, collections

LOG = lambda msg: print(msg)

def _vt(b, pos):
    if pos < 0 or pos + 4 > len(b): return None
    soff = struct.unpack_from('<i', b, pos)[0]; vt = pos - soff
    if vt < 0 or vt + 4 > len(b): return None
    vs, ts = struct.unpack_from('<HH', b, vt)
    if vs < 4 or vt + vs > len(b) or ts < 4: return None
    return {i: pos + struct.unpack_from('<H', b, vt + 4 + i * 2)[0]
            for i in range((vs - 4) // 2)
            if struct.unpack_from('<H', b, vt + 4 + i * 2)[0] and pos + struct.unpack_from('<H', b, vt + 4 + i * 2)[0] + 4 <= len(b)}

def _i32(b, rt, idx, default=0):
    if rt is None or idx not in rt: return default
    return struct.unpack_from('<i', b, rt[idx])[0]

def _u8(b, rt, idx, default=0):
    if rt is None or idx not in rt: return default
    return struct.unpack_from('<b', b, rt[idx])[0]

def _str(b, rt, idx):
    if rt is None or idx not in rt: return ''
    p = rt[idx]; off = struct.unpack_from('<I', b, p)[0]; s = p + off
    if s + 4 > len(b): return ''
    n = struct.unpack_from('<I', b, s)[0]
    return b[s + 4:s + 4 + n].decode('utf-8', 'replace')

def _vector_tables(b, rt, idx):
    """Return list of table field dicts for a vector of tables at vtable slot idx."""
    out = []
    if rt is None or idx not in rt: return out
    p = rt[idx]; off = struct.unpack_from('<I', b, p)[0]; vp = p + off
    if vp + 4 > len(b): return out
    n = struct.unpack_from('<I', b, vp)[0]
    if n > 10000: return out
    for k in range(n):
        ep = vp + 4 + k * 4
        if ep + 4 > len(b): break
        et = ep + struct.unpack_from('<I', b, ep)[0]
        t = _vt(b, et)
        out.append((t, et))
    return out

def parse_packages(con):
    pkgs = {}; errors = []
    for key, b in con.execute('select Id,BinData from droppackage'):
        try:
            if not b: raise ValueError('empty BinData')
            root = struct.unpack_from('<I', b, 0)[0]; rt = _vt(b, root)
            if rt is None: raise ValueError('bad root/vtable')
            pid = _i32(b, rt, 0)
            if pid != key: errors.append({'packageId': key, 'error': f'Id mismatch {pid}'})
            d = {'id': pid, 'showBg': bool(_u8(b, rt, 1)), 'title': _str(b, rt, 2),
                 'dropPlan': _i32(b, rt, 3), 'preview': [], 'previewHasAbsentValue': []}
            for et, pos in _vector_tables(b, rt, 4):
                if et is None: raise ValueError('bad preview entry table')
                keyv = _i32(b, et, 0)
                if 1 in et:
                    val = _i32(b, et, 1)
                else:
                    val = 0
                    d['previewHasAbsentValue'].append(keyv)
                d['preview'].append([keyv, val])
            pkgs[pid] = d
        except Exception as e:
            pkgs[key] = {'id': key, 'showBg': False, 'title': '', 'dropPlan': 0, 'preview': [], 'previewHasAbsentValue': [], 'parseError': str(e)}
            errors.append({'packageId': key, 'error': str(e)})
    return pkgs, errors

def parse_plans(con):
    plans = {}
    for key, b in con.execute('select Id,BinData from dropplan'):
        root = struct.unpack_from('<I', b, 0)[0]; rt = _vt(b, root)
        fields = sorted(rt.keys()) if rt else []
        plans[key] = {'id': _i32(b, rt, 0), 'fieldCount': len(fields), 'fields': fields}
    return plans

def parse_showplans(con):
    out = {}
    for key, b in con.execute('select Id,BinData from dropshowplan'):
        root = struct.unpack_from('<I', b, 0)[0]; rt = _vt(b, root)
        out[key] = {'id': _i32(b, rt, 0), 'showBg': _i32(b, rt, 4), 'showTime': _i32(b, rt, 5),
                    'showCout': _i32(b, rt, 6), 'adsorption': _i32(b, rt, 7), 'fieldCount': len(rt or {})}
    return out

def parse_groups(con):
    rows = []; errors = []
    for key, b in con.execute('select UnitId,BinData from dropgroup'):
        try:
            root = struct.unpack_from('<I', b, 0)[0]; rt = _vt(b, root)
            if rt is None: raise ValueError('bad root/vtable')
            uid = _i32(b, rt, 0)
            if uid != key: errors.append({'unitId': key, 'error': f'UnitId mismatch {uid}'})
            d = {'unitId': uid, 'groupId': _i32(b, rt, 1), 'minNum': _i32(b, rt, 2),
                 'maxNum': _i32(b, rt, 3), 'interval': _i32(b, rt, 4),
                 'dropShowPlan': _i32(b, rt, 5, 1), 'fieldCount': len(rt)}
            rows.append(d)
        except Exception as e:
            errors.append({'unitId': key, 'error': str(e)})
    return rows, errors

def parse_units(con):
    rows = []; errors = []
    for key, b in con.execute('select Id,BinData from dropunit'):
        try:
            if not b or len(b) < 16: raise ValueError(f'BinData length {0 if not b else len(b)}')
            itemId, minN, maxN, flag = struct.unpack_from('<4i', b, 0)
            d = {'id': key, 'itemId': itemId, 'minNum': minN, 'maxNum': maxN, 'flag': flag, 'binLength': len(b)}
            rows.append(d)
            if len(b) != 16: errors.append({'unitId': key, 'error': f'unexpected BinData length {len(b)}'})
        except Exception as e:
            errors.append({'unitId': key, 'error': str(e)})
    return rows, errors

def build_candidate(pkg_id, pkgs, groups_by_id, dropunits, group_diag, stack=None):
    """Candidate only: DropPackage.Id -> DropGroup.GroupId == id -> members.
    Member UnitId resolved first as dropunit.Id, then recursively as DropPackage.Id.
    Cycle-safe; reports every unresolved member and path. NEVER promoted to fixed preview."""
    stack = stack or []
    group = groups_by_id.get(pkg_id)
    if not group:
        return None
    result = {'groupId': pkg_id, 'members': [], 'unresolvedMembers': [], 'cycles': [],
              'resolvedItems': [], 'status': 'group_candidate_unresolved'}
    if pkg_id in stack:
        result['cycles'].append({'path': stack + [pkg_id], 'type': 'package-group-cycle'})
        return result
    stack2 = stack + [pkg_id]
    resolved_any = False; all_resolved = True
    for m in group:
        uid = m['unitId']; entry = {'unitId': uid, 'minNum': m['minNum'], 'maxNum': m['maxNum'],
                                     'interval': m['interval'], 'dropShowPlan': m['dropShowPlan'],
                                     'resolution': 'unresolved'}
        if uid in dropunits:
            u = dropunits[uid]; entry.update({'resolution': 'dropunit', 'itemId': u['itemId'],
                'unitMin': u['minNum'], 'unitMax': u['maxNum']})
            entry['expanded'] = [{'itemId': u['itemId'], 'minCount': m['minNum'] * max(1, u['minNum']),
                                  'maxCount': m['maxNum'] * max(1, u['maxNum']), 'source': 'dropunit'}]
            resolved_any = True
            result['resolvedItems'].append({'itemId': u['itemId'], 'minCount': entry['expanded'][0]['minCount'],
                                            'maxCount': entry['expanded'][0]['maxCount'], 'path': [pkg_id, uid]})
        elif uid in pkgs:
            sub = pkgs[uid]
            if uid == pkg_id or uid in stack2:
                entry['resolution'] = 'cycle'; entry['expanded'] = []
                result['cycles'].append({'path': stack2 + [uid], 'type': 'unitId-package-self-or-cycle'})
                all_resolved = False
            elif sub['preview']:
                entry['resolution'] = 'nested_package_preview'
                exp = []
                for iid, cnt in sub['preview']:
                    c = cnt if cnt > 0 else 0
                    exp.append({'itemId': iid, 'minCount': m['minNum'] * c, 'maxCount': m['maxNum'] * c,
                                'source': 'nested_drop_preview'})
                entry['expanded'] = exp; resolved_any = True
                for e in exp: result['resolvedItems'].append({**e, 'path': [pkg_id, uid]})
            else:
                # nested empty package with its own candidate group
                sub_res = build_candidate(uid, pkgs, groups_by_id, dropunits, group_diag, stack2)
                if sub_res and sub_res['resolvedItems']:
                    entry['resolution'] = 'nested_group_candidate'
                    entry['nestedGroup'] = sub_res
                    exp = []
                    for it in sub_res['resolvedItems']:
                        exp.append({'itemId': it['itemId'], 'minCount': m['minNum'] * max(1, it['minCount']),
                                    'maxCount': m['maxNum'] * max(1, it['maxCount']), 'source': 'nested_group'})
                    entry['expanded'] = exp; resolved_any = True
                    for e in exp: result['resolvedItems'].append({**e, 'path': [pkg_id, uid]})
                else:
                    entry['resolution'] = 'nested_package_unresolved'
                    entry['nestedGroup'] = sub_res
                    all_resolved = False
        else:
            all_resolved = False
            result['unresolvedMembers'].append(uid)
            if uid in dropunits:
                pass
        result['members'].append(entry)
    if all_resolved and resolved_any:
        result['status'] = 'group_candidate_resolved'
    elif resolved_any:
        result['status'] = 'group_candidate_partial'
    else:
        result['status'] = 'group_candidate_unresolved'
    return result

def audit_quests(pkgs, repo_root):
    """Cross-check every questdata RewardId; counts by quest Type (main/branch/role/daily/guide/...)."""
    qfile = pathlib.Path(repo_root) / 'Tables' / 'db_QuestData' / 'questdata.csv'
    if not qfile.exists():
        return None
    import csv as _csv
    rows = [json.loads(r['Data']) for r in _csv.DictReader(qfile.open(encoding='utf-8-sig'))]
    withrw = [q for q in rows if q.get('RewardId')]
    by_type = {}
    missing = []; empty_quests = []; empty_pkg = {}
    for q in rows:
        rid = q.get('RewardId') or 0
        if rid and rid not in pkgs: missing.append([rid, q.get('Id')])
    for q in withrw:
        t = int(q.get('Type') or 0); rid = int(q['RewardId'])
        st = by_type.setdefault(str(t), {'quests': 0, 'fixed_preview': 0, 'preview_empty': 0, 'distinct_empty_packages': []})
        st['quests'] += 1
        if pkgs[rid]['preview']:
            st['fixed_preview'] += 1
        else:
            st['preview_empty'] += 1
            if rid not in st['distinct_empty_packages']: st['distinct_empty_packages'].append(rid)
            if rid not in empty_pkg: empty_pkg[rid] = pkgs[rid]['status']
            empty_quests.append([int(q['Id']), t, rid])
    for t, st in by_type.items(): st['distinct_empty_packages'].sort()
    return {'questsTotal': len(rows), 'questsWithRewardId': len(withrw),
            'distinctRewardIds': len({int(q['RewardId']) for q in withrw}),
            'missingRewardPackages': missing,
            'emptyPreviewQuestCount': len(empty_quests), 'emptyPreviewPackageCount': len(empty_pkg),
            'emptyPreviewPackages': {str(k): {'status': v, 'questCount': sum(1 for x in empty_quests if x[2] == k)} for k, v in sorted(empty_pkg.items())},
            'byQuestType': dict(sorted(by_type.items(), key=lambda kv: int(kv[0]))),
            'emptyPreviewQuests': empty_quests}

def export(dbp, out_path):
    con = sqlite3.connect(f'file:{dbp}?mode=ro', uri=True)
    pkgs, pkg_errors = parse_packages(con)
    plans = parse_plans(con)
    showplans = parse_showplans(con)
    group_rows, group_errors = parse_groups(con)
    unit_rows, unit_errors = parse_units(con)
    con.close()

    groups_by_id = collections.defaultdict(list)
    for g in group_rows: groups_by_id[g['groupId']].append(g)
    dropunits = {u['id']: u for u in unit_rows}

    diagnostics = {
        'parse_failures': pkg_errors + group_errors + unit_errors,
        'cycles': [],
        'missingReferences': collections.Counter(),
        'invalidQuantities': [],
        'duplicatePreviewKeys': [],
        'relationEvidence': {},
        'groupDiagnostics': {},
        'notes': [
            'DropPlan table contains only Id (client DropPlan.js fields: Id only); DropPackage.DropPlan -> DropPlan.Id has no outgoing reference fields.',
            'DropPreview value field absent means official DicIntInt.value() == 0 (not 1). 6192 packages have non-empty raw vector; 1319 have empty vector.',
            '1319 empty-preview packages: 111 have a DropGroup with same GroupId, 1208 have none. Group->item relation is NOT confirmed by schema (DropGroup.UnitId matches dropunit.Id only 29/13348).',
            'DropGroup.GroupId == DropPackage.Id is only a candidate join; verify by server implementation before treating group items as official grants.',
            'DropGroup has no weight/probability field; MinNum/MaxNum are per-member quantity ranges; selection semantics (all vs random count) is not encoded in the table and is recorded as unconfirmed.',
        ],
    }
    # Global DropGroup / dropunit cross-reference diagnostics (all 4781 groups, not just candidates)
    all_pids = set(pkgs); all_uids = set(dropunits)
    diagnostics['missingReferences']['DropGroup.UnitId->dropunit.Id (if treated as FK)'] = sum(1 for g in group_rows if g['unitId'] not in all_uids)
    diagnostics['missingReferences']['DropGroup.UnitId->DropPackage.Id (if treated as FK)'] = sum(1 for g in group_rows if g['unitId'] not in all_pids)
    gd = {'groupsTotal': len(groups_by_id), 'membersTotal': len(group_rows),
          'membersResolveAsDropUnitId': sum(1 for g in group_rows if g['unitId'] in all_uids),
          'membersResolveAsPackageId': sum(1 for g in group_rows if g['unitId'] in all_pids),
          'membersUnresolved': sum(1 for g in group_rows if g['unitId'] not in all_uids and g['unitId'] not in all_pids),
          'groupsAllMembersUnresolved': sum(1 for rs in groups_by_id.values() if all(r['unitId'] not in all_uids and r['unitId'] not in all_pids for r in rs)),
          'groupsAnyMemberResolved': sum(1 for rs in groups_by_id.values() if any(r['unitId'] in all_uids or r['unitId'] in all_pids for r in rs)),
          'probabilityWeightField': False,
          'quantityRangeRule': 'each member carries MinNum..MaxNum; whether all members or a random subset are rolled is not encoded in DropGroup'}
    diagnostics['groupDiagnostics'] = gd
    # quantity / duplicate diagnostics
    for pid, d in pkgs.items():
        seen = set()
        for iid, val in d['preview']:
            if iid in seen: diagnostics['duplicatePreviewKeys'].append({'packageId': pid, 'itemId': iid})
            seen.add(iid)
            if val < 0: diagnostics['invalidQuantities'].append({'packageId': pid, 'itemId': iid, 'count': val})
    for g in group_rows:
        if g['minNum'] <= 0 or g['maxNum'] < g['minNum']:
            diagnostics['invalidQuantities'].append({'unitId': g['unitId'], 'groupId': g['groupId'], 'min': g['minNum'], 'max': g['maxNum']})
        if g['dropShowPlan'] not in showplans:
            diagnostics['missingReferences'][f'dropshowplan:{g["dropShowPlan"]}'] += 1
    for u in unit_rows:
        if u['minNum'] <= 0 or u['maxNum'] < u['minNum']:
            diagnostics['invalidQuantities'].append({'unitId': u['id'], 'min': u['minNum'], 'max': u['maxNum']})

    packed = {}; counts = collections.Counter()
    same_id_groups = 0; group_units_total = 0; group_unit_hit_dropunit = 0; group_unit_hit_pkg = 0
    for pid, d in sorted(pkgs.items()):
        entry = {'id': pid, 'dropPlan': d['dropPlan'], 'showBg': d['showBg'], 'title': d['title'],
                 'preview': d['preview'], 'previewHasAbsentValue': d['previewHasAbsentValue']}
        if d.get('parseError'):
            entry.update({'items': [], 'source': 'parse_error', 'status': 'parse_error'}); counts['parse_error'] += 1
            packed[pid] = entry; continue
        if d['preview']:
            entry.update({'items': d['preview'], 'source': 'drop_preview', 'status': 'fixed_preview'})
            counts['fixed_preview'] += 1
        else:
            if d['dropPlan'] not in plans:
                diagnostics['missingReferences'][f'dropplan:{d["dropPlan"]}'] += 1
            cand = build_candidate(pid, pkgs, groups_by_id, dropunits, diagnostics)
            if cand is None:
                entry.update({'items': [], 'source': 'empty', 'status': 'empty_no_group'})
                counts['empty_no_group'] += 1
            else:
                entry.update({'items': [], 'source': 'group_candidate', 'status': cand['status'], 'group': cand})
                counts[cand['status']] += 1
                same_id_groups += 1
                group_units_total += len(cand['members'])
                group_unit_hit_dropunit += sum(1 for x in cand['members'] if x['resolution'] == 'dropunit')
                group_unit_hit_pkg += sum(1 for x in cand['members'] if x['resolution'] in ('nested_package_preview', 'nested_group_candidate'))
                for c in cand['cycles']: diagnostics['cycles'].append({'packageId': pid, **c})
        packed[pid] = entry

    # candidate unresolved members across all empty-preview candidate groups
    cand_unres = sum(len(v['group']['unresolvedMembers']) for v in packed.values() if v.get('group'))
    diagnostics['missingReferences']['candidateGroup.UnitId unresolved (dropunit+DropPackage)'] = cand_unres
    # relation evidence counters
    gid_set = set(groups_by_id)
    pids = set(pkgs); uids = set(dropunits)
    diagnostics['relationEvidence'] = {
        'packagesTotal': len(pkgs), 'dropPlanRows': sorted(plans), 'dropPlanRowsWithOnlyId': all(v['fields'] == [0] for v in plans.values()),
        'dropGroupRows': len(group_rows), 'dropGroupDistinctGroups': len(gid_set),
        'dropGroupRowsGroupIdEqualsPackageId': sum(1 for g in group_rows if g['groupId'] in pids),
        'dropGroupDistinctGroupsMatchingPackageId': len(gid_set & pids),
        'emptyPreviewPackages': sum(1 for d in pkgs.values() if not d['preview']),
        'emptyPreviewWithSameIdGroup': same_id_groups,
        'emptyPreviewWithoutSameIdGroup': sum(1 for pid, d in pkgs.items() if not d['preview'] and pid not in gid_set),
        'dropUnitRows': len(unit_rows),
        'dropGroupMemberUnitIdMatchesDropUnitId': sum(1 for g in group_rows if g['unitId'] in uids),
        'dropGroupMemberUnitIdMatchesPackageId': sum(1 for g in group_rows if g['unitId'] in pids),
        'candidateGroupUnits': group_units_total,
        'candidateGroupUnitsResolvedAsDropUnit': group_unit_hit_dropunit,
        'candidateGroupUnitsResolvedAsNestedPackage': group_unit_hit_pkg,
        'candidateGroupUnitsUnresolved': group_units_total - group_unit_hit_dropunit - group_unit_hit_pkg,
        'previewPackagesWithAbsentValueField': sum(1 for d in pkgs.values() if d['previewHasAbsentValue']),
        'previewPackagesAllValuesExplicit': sum(1 for d in pkgs.values() if d['preview'] and not d['previewHasAbsentValue']),
    }
    repo_root = pathlib.Path(__file__).resolve().parent.parent
    quest_audit = audit_quests(packed, repo_root)
    out = {'schema': 'drop_rewards.audit.v2', 'generatedFrom': os.path.basename(dbp),
           'sourcePolicy': 'DropPreview values are official; absent DicIntInt.value() -> 0. Group nesting is candidate-only until server implementation is confirmed.',
           'summary': dict(counts) | {'packagesTotal': len(pkgs)}, 'diagnostics': diagnostics,
           'tables': {
               'dropPlan': {str(k): v for k, v in sorted(plans.items())},
               'dropShowPlan': {str(k): v for k, v in sorted(showplans.items())},
               'dropGroup': {str(g): [{'unitId': r['unitId'], 'minNum': r['minNum'], 'maxNum': r['maxNum'],
                                        'interval': r['interval'], 'dropShowPlan': r['dropShowPlan']} for r in rs]
                             for g, rs in sorted(groups_by_id.items())},
               'dropUnit': {str(k): {'itemId': u['itemId'], 'minNum': u['minNum'], 'maxNum': u['maxNum'], 'flag': u['flag']}
                            for k, u in sorted(dropunits.items())}},
           'questAudit': quest_audit,
           'packages': packed}
    with open(out_path, 'w', encoding='utf-8') as f: json.dump(out, f, ensure_ascii=False, separators=(',', ':'))
    LOG(json.dumps({'out': out_path, 'bytes': os.path.getsize(out_path), 'summary': out['summary'],
                    'relationEvidence': diagnostics['relationEvidence'],
                    'parseFailures': len(diagnostics['parse_failures']), 'cycles': len(diagnostics['cycles']),
                    'invalidQuantities': len(diagnostics['invalidQuantities']),
                    'missingRefCounts': diagnostics['missingReferences']}, ensure_ascii=False, indent=1))
    return out

if __name__ == '__main__':
    default_db = '/root/游戏/audit_38_server_20261218/鸣潮3.8私服_服务端_2026-11-18/4_工具脚本/out_pc/ConfigDB44/db_drop.db'
    db = sys.argv[1] if len(sys.argv) > 1 else default_db
    out = sys.argv[2] if len(sys.argv) > 2 else str(pathlib.Path(__file__).resolve().parent.parent / 'data' / 'drop_rewards.json')
    export(db, out)
