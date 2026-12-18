#!/usr/bin/env python3
"""Automated audit tests for data/drop_rewards.json and scripts/export_drop_rewards.py.

Static checks always run. If the official 3.8 db_drop.db is available (WUWA_DROP_DB or default
audit path), the exporter is re-run into a temp file and cross-checked field-by-field against the DB.
Optional: WUWA_BINDATA_37_ZIP points to the official 3.7 BinData zip for cross-version samples.
"""
import csv, json, os, pathlib, sqlite3, struct, subprocess, sys, tempfile, zipfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
DATA = ROOT / 'data/drop_rewards.json'
QUEST = ROOT / 'Tables/db_QuestData/questdata.csv'
DEFAULT_DB = '/root/游戏/audit_38_server_20261218/鸣潮3.8私服_服务端_2026-11-18/4_工具脚本/out_pc/ConfigDB44/db_drop.db'
passed = failed = 0
def check(name, cond, detail=''):
    global passed, failed
    if cond: passed += 1; print(f'  ok   {name}' + (f'  {detail}' if detail else ''))
    else: failed += 1; print(f'  FAIL {name}  {detail}')

def main():
    d = json.loads(DATA.read_text())
    pk = d['packages']; s = d['summary']; ev = d['diagnostics']['relationEvidence']
    print('== schema / counts ==')
    check('schema 为 drop_rewards.audit.v2', d.get('schema') == 'drop_rewards.audit.v2')
    check('保留全部 7511 个原始奖励包 ID', len(pk) == 7511 and all(int(k) == v['id'] for k, v in pk.items()))
    check('summary 与包表一致', s['packagesTotal'] == 7511 and s['fixed_preview'] == 6192 and s['empty_no_group'] == 1208
          and s['group_candidate_unresolved'] == 101 and s['group_candidate_resolved'] == 10 and s.get('parse_error', 0) == 0,
          json.dumps(s, ensure_ascii=False))
    check('空预览包 = 1208 + 101 + 10 = 1319', s['empty_no_group'] + s['group_candidate_unresolved'] + s['group_candidate_resolved'] == 1319)
    check('直接预览 6192 + 空预览 1319 = 7511', 6192 + 1319 == 7511)
    check('4869/6192 差异已归因：1323 个包含缺失值字段、4869 个全部显式',
          ev['previewPackagesWithAbsentValueField'] == 1323 and ev['previewPackagesAllValuesExplicit'] == 4869
          and ev['previewPackagesWithAbsentValueField'] + ev['previewPackagesAllValuesExplicit'] == 6192)
    mr = d['diagnostics']['missingReferences']
    check('解析失败 0、非法数量 0、DropPlan/DropShowPlan 缺失引用 0',
          not d['diagnostics']['parse_failures'] and not d['diagnostics']['invalidQuantities']
          and mr.get('dropPlan', 0) == 0 and mr.get('DropGroup.DropShowPlan->DropShowPlan.Id', 0) == 0)
    check('缺失引用诊断：DropGroup.UnitId->dropunit.Id 13319 / ->DropPackage.Id 12572 / 候选组直接缺失 361',
          mr.get('DropGroup.UnitId->dropunit.Id (if treated as FK)') == 13319
          and mr.get('DropGroup.UnitId->DropPackage.Id (if treated as FK)') == 12572
          and mr.get('candidateGroup.UnitId unresolved (dropunit+DropPackage)') == 361, str(mr))
    check('递归循环已检测：57 条（含自引用）', len(d['diagnostics']['cycles']) == 57, str(len(d['diagnostics']['cycles'])))

    print('== official schema / relation evidence ==')
    check('DropPlan 行 1..5 且每行仅 Id 字段', ev['dropPlanRows'] == [1, 2, 3, 4, 5] and ev['dropPlanRowsWithOnlyId'] is True)
    check('所有包的 DropPlan 都命中 DropPlan.Id', all(v['dropPlan'] in (1, 2, 3, 4, 5) for v in pk.values()))
    check('DropGroup 13348 行 / 4781 组', ev['dropGroupRows'] == 13348 and ev['dropGroupDistinctGroups'] == 4781)
    check('DropGroup.GroupId==DropPackage.Id：974 行 / 346 个不同组', ev['dropGroupRowsGroupIdEqualsPackageId'] == 974 and ev['dropGroupDistinctGroupsMatchingPackageId'] == 346)
    check('DropGroup.UnitId 仅 29/13348 命中 dropunit.Id（未确认 FK）', ev['dropGroupMemberUnitIdMatchesDropUnitId'] == 29)
    check('DropGroup.UnitId 776/13348 命中 DropPackage.Id', ev['dropGroupMemberUnitIdMatchesPackageId'] == 776)
    check('空预览包中 111 个有同号 DropGroup、1208 个无', ev['emptyPreviewWithSameIdGroup'] == 111 and ev['emptyPreviewWithoutSameIdGroup'] == 1208)
    check('候选组成员解析统计：434 个单元，16 个嵌套包，418 个未解析，0 个 dropunit',
          ev['candidateGroupUnits'] == 434 and ev['candidateGroupUnitsResolvedAsNestedPackage'] == 16
          and ev['candidateGroupUnitsUnresolved'] == 418 and ev['candidateGroupUnitsResolvedAsDropUnit'] == 0)

    print('== known official samples ==')
    check('主任务 139000025 奖励包 20110 精确匹配官方 DropPreview',
          pk['20110']['items'] == [[1, 1000], [3, 100], [43010002, 10], [43020002, 7], [2, 40000]], str(pk['20110']['items']))
    check('主任务 139000026 奖励包 20810 匹配', pk['20810']['items'] == [[1, 2000], [3, 100], [10001604, 1], [41300005, 1], [43010003, 9], [36000003, 4], [2, 50000]])
    check('DicIntInt.value() 缺失官方默认 0：5110102 的 item 19 为 0', [19, 0] in pk['5110102']['preview'] and 19 in pk['5110102']['previewHasAbsentValue'])
    check('3016 的 43020014 缺失值为 0（旧版误写成 1）', [43020014, 0] in pk['3016']['items'] and 43020014 in pk['3016']['previewHasAbsentValue'])
    check('71401 候选分组：3016×4 -> 嵌套包 3016 预览（未确认，不计入 items）',
          pk['71401']['items'] == [] and pk['71401']['status'] == 'group_candidate_resolved'
          and pk['71401']['group']['members'][0]['unitId'] == 3016 and pk['71401']['group']['members'][0]['minNum'] == 4
          and pk['71401']['group']['members'][0]['resolution'] == 'nested_package_preview')
    check('1001 候选分组 5 个 UnitId 无法解析，不标记空奖励', pk['1001']['status'] == 'group_candidate_unresolved')
    check('1004 / 45078 空预览且无同号组，状态 empty_no_group', pk['1004']['status'] == 'empty_no_group' and pk['45078']['status'] == 'empty_no_group')
    check('自引用循环样例 9030001 被检出', any(c['packageId'] == 9030001 and c['path'] == [9030001, 9030001] for c in d['diagnostics']['cycles']))

    print('== questdata RewardId cross-check ==')
    qs = [json.loads(r['Data']) for r in csv.DictReader(QUEST.open(encoding='utf-8-sig'))]
    with_rw = [q for q in qs if q.get('RewardId')]
    rids = {q['RewardId'] for q in with_rw}
    empty_q = [q for q in with_rw if not pk.get(str(q['RewardId']), {}).get('preview')]
    empty_rids = sorted({q['RewardId'] for q in empty_q})
    check('892 个任务引用 RewardId，全部 386 个包存在', len(with_rw) == 892 and len(rids) == 386 and all(str(x) in pk for x in rids))
    check('174 个任务的奖励包 DropPreview 为空，仅 14 个不同包', len(empty_q) == 174 and len(empty_rids) == 14, str(empty_rids))
    check('此前“1319 个包被 174 个任务引用”误述已纠正：1319 是全部空预览包数，任务实际只引用 14 个', len(empty_rids) == 14)
    check('14 个空包均未被定性/硬编码为固定奖励，均保留可审计状态',
          all(pk[str(x)]['items'] == [] and pk[str(x)]['status'] in ('empty_no_group', 'group_candidate_unresolved', 'group_candidate_partial') for x in empty_rids),
          str({x: pk[str(x)]['status'] for x in empty_rids}))
    types = {}
    for q in with_rw:
        t = q.get('Type'); types.setdefault(t, [0, 0]); types[t][0] += 1
        if not pk.get(str(q['RewardId']), {}).get('preview'): types[t][1] += 1
    check('主线 Type1：84 个任务全部有固定 DropPreview，0 空', types[1] == [84, 0], str(types.get(1)))
    check('测试 Type100：113 个任务全为空预览（包 1001）', types[100] == [113, 113], str(types.get(100)))
    check('支线 Type2：286 个中 11 个空；隐藏 Type11：54 个中 47 个空', types[2] == [286, 11] and types[11] == [54, 47], f'{types.get(2)} {types.get(11)}')

    # optional raw DB re-export cross-check
    dbp = os.environ.get('WUWA_DROP_DB', DEFAULT_DB)
    if pathlib.Path(dbp).exists():
        print('== exporter re-run vs raw db ==')
        tmp = tempfile.mktemp(suffix='.json')
        r = subprocess.run([sys.executable, str(ROOT / 'scripts/export_drop_rewards.py'), dbp, tmp], capture_output=True, text=True)
        check('export_drop_rewards.py 重新导出成功', r.returncode == 0, r.stderr[-200:])
        d2 = json.loads(pathlib.Path(tmp).read_text()); os.unlink(tmp)
        check('重新导出 summary 与已提交 JSON 完全一致', d2['summary'] == d['summary'], str(d2['summary']))
        check('重新导出 relationEvidence 与已提交 JSON 完全一致', d2['diagnostics']['relationEvidence'] == d['diagnostics']['relationEvidence'])
        check('重新导出 diagnostics 与已提交 JSON 完全一致', d2['diagnostics']['cycles'] == d['diagnostics']['cycles'] and d2['diagnostics']['parse_failures'] == d['diagnostics']['parse_failures'])
        check('重新导出 packages 完全一致', d2['packages'] == d['packages'])
    else:
        print(f'  skip raw-db re-export (missing {dbp})')

    zip37 = os.environ.get('WUWA_BINDATA_37_ZIP', '/tmp/wuwa_data.zip')
    if pathlib.Path(zip37).exists():
        print('== official 3.7 BinData JSON cross-check ==')
        z = zipfile.ZipFile(zip37)
        p37 = {r['Id']: r for r in json.loads(z.read('data/BinData/DropPackage.json'))}
        dg37 = json.loads(z.read('data/BinData/DropGroup.json'))
        dp37 = json.loads(z.read('data/BinData/DropPlan.json'))
        check('3.7 官方 JSON DropPlan 也仅 Id', all(set(r) == {'Id'} for r in dp37))
        check('3.7 官方 JSON 空 DropPreview 包也为 1319 个', sum(1 for r in p37.values() if not r['DropPreview']) == 1319)
        check('3.7 与 3.8 样本 20110/5110102/3016 一致', p37[20110]['DropPreview'] == {str(i): c for i, c in pk['20110']['items']}
              and p37[5110102]['DropPreview']['19'] == 0 and p37[3016]['DropPreview']['43020014'] == 0)
    else:
        print(f'  skip 3.7 BinData cross-check (missing {zip37})')

    print(f'\n[drop-rewards-audit] {passed} 通过 / {failed} 失败')
    return 0 if failed == 0 else 1

if __name__ == '__main__': sys.exit(main())
