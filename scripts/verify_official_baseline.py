#!/usr/bin/env python3
"""Verify data/official_baseline_3_8.json against the repository resource tree.

Checks (exit 0 = all checked invariants pass):
  * baseline schema/target 3.8 LIVE and evidence levels A-E;
  * every rule has required fields, trace hashes and request/response pairs;
  * all traced resource hashes and the complete Tables manifest (2353 CSV, hashes/rows);
  * protocol 3919 IDs and the frozen 3.8 ID set hash; netdef/handler_plan 1324 pairs;
  * official launcher index raw/plain hash and JSON shape (openssl when available);
  * no stale/missing tables, conflicts/issue count self-consistency.
Does NOT connect to a live game server and does NOT prove runtime behavior.
"""
import csv, hashlib, json, os, pathlib, subprocess, sys, collections
ROOT = pathlib.Path(__file__).resolve().parent.parent
csv.field_size_limit(10**9)
BASELINE = ROOT / 'data' / 'official_baseline_3_8.json'
def sha_bytes(b): return hashlib.sha256(b).hexdigest()
def sha_file(p):
    h = hashlib.sha256()
    with open(p, 'rb') as f:
        for chunk in iter(lambda: f.read(1 << 20), b''): h.update(chunk)
    return h.hexdigest()
def resolve_trace(p):
    if p.startswith('external:'): p = p[9:]
    if os.path.isabs(p): return pathlib.Path(p)
    return (ROOT / p).resolve()
def main():
    ok = True
    def check(cond, msg):
        nonlocal ok
        if cond: print('  ok   ' + msg)
        else: ok = False; print('  FAIL ' + msg)
    try: doc = json.load(open(BASELINE, encoding='utf-8'))
    except Exception as e:
        print('FAIL cannot read baseline:', e); return 1
    check(doc.get('schema') == 'official_baseline_3_8.v1', 'schema official_baseline_3_8.v1')
    check(doc.get('target', {}).get('version') == '3.8 LIVE', 'target version == 3.8 LIVE')
    check(set(doc.get('evidenceLevels', {})) == set('ABCDE'), 'evidence levels A/B/C/D/E defined')
    # rules
    req_fields = ['system','feature','reqId','rspId','rule','resourceSource','resourceVersion','fileHash','evidenceLevel','confirmed','unconfirmed','furtherVerification','currentImplementationLocation','differenceFromBaseline','trace']
    netdef = json.load(open(ROOT / 'data' / 'netdef.json', encoding='utf-8'))
    r2r = dict(zip(netdef['requestIds'], netdef['responseIds']))
    rules = doc.get('rules') or []
    res_ids = {r.get('id') for r in doc.get('resources', [])}
    check(len(rules) > 0, f'rules present ({len(rules)})')
    grades = collections.Counter(); trace_checked = 0
    for r in rules:
        missing = [k for k in req_fields if k not in r]
        check(not missing, f"{r.get('id','?')} required fields" + (f' missing={missing}' if missing else ''))
        check(r.get('evidenceLevel') in 'ABCDE', f"{r.get('id','?')} evidenceLevel valid")
        check(all(x in res_ids for x in (r.get('resourceSource') or [])), f"{r.get('id','?')} resourceSource ids exist")
        grades[r.get('evidenceLevel')] += 1
        check(r.get('status') in ('confirmed','pending'), f"{r.get('id','?')} status valid")
        if r.get('reqId') is not None:
            check(r['reqId'] in r2r, f"{r.get('id','?')} reqId {r['reqId']} in netdef")
            if r.get('rspId') is not None:
                check(r2r.get(r['reqId']) == r['rspId'], f"{r.get('id','?')} rspId matches netdef")
        if r.get('fileHash'):
            check(len(r['fileHash']) == 64, f"{r.get('id','?')} fileHash is sha256")
        for t in r.get('trace', []):
            p = resolve_trace(t['path'])
            if p.exists():
                check(sha_file(p) == t['sha256'], f"trace hash {t['path']}")
                trace_checked += 1
            else:
                check(False, f"trace exists {t['path']}")
    check(dict(grades) == doc['summary'].get('ruleGrades'), f'rule grade summary matches {dict(grades)}')
    check([r['id'] for r in rules if r['status']=='confirmed'] == doc['summary'].get('confirmedRuleIds'), 'confirmed rule id list matches')
    check([r['id'] for r in rules if r['status']=='pending'] == doc['summary'].get('pendingRuleIds'), 'pending rule id list matches')
    # resources
    res_ok = 0
    for r in doc.get('resources', []):
        p = None
        if r.get('sha256'):
            if r.get('path'):
                cand = resolve_trace(r['path'])
                if cand.is_file(): p = cand
            if p is None and r.get('originalPath'):
                cand = pathlib.Path(r['originalPath'])
                if cand.is_file(): p = cand
            if p is not None:
                check(sha_file(p) == r['sha256'], f"resource hash {r['id']}")
                res_ok += 1
            else:
                print(f"  warn resource file unavailable for hash check: {r['id']} ({r.get('path')})")
    # tables manifest
    tm = doc['tablesManifest']; tdir = ROOT / 'Tables'
    actual = []
    for dp, dn, fn in os.walk(tdir):
        for f in fn:
            if f.endswith('.csv'): actual.append(pathlib.Path(dp) / f)
    rels = sorted(str(p.relative_to(tdir)) for p in actual)
    check(len(actual) == tm['csvCount'] == 2353, f'Tables CSV count {len(actual)} == 2353')
    check(len({p.parent for p in actual}) == tm['dirs'] == 603, f'Tables directory count {len({p.parent for p in actual})} == 603')
    rel_sha = sha_bytes(('\n'.join(rels) + '\n').encode())
    check(rel_sha == tm['relativePathSetSha256'], 'Tables relative path set sha256')
    check(tm.get('baselineMatches') is True, 'Tables set matches embedded 3.8 baseline flag')
    man = {x['relativePath']: x for x in tm['files']}
    total_rows = 0; bad = 0
    for p in actual:
        rel = str(p.relative_to(tdir)); m = man.get(rel)
        if not m: bad += 1; continue
        if sha_file(p) != m['sha256'] or p.stat().st_size != m['size']: bad += 1
        # parse row count (same method as generation)
        try:
            with open(p, encoding='utf-8-sig', newline='') as fh: rows = list(csv.reader(fh))
            rc = max(0, len(rows) - 1) if rows else 0
        except Exception: rc = -1
        if rc != m['rows']: bad += 1
        total_rows += max(0, rc)
    check(bad == 0, f'Tables manifest hashes/sizes/row counts verified ({len(actual)} files, bad={bad})')
    check(set(man) == set(rels), 'Tables manifest path set equals filesystem')
    check(total_rows == tm['totalRows'] == 1681316, f'Tables total rows {total_rows} == 1681316')
    # non-csv
    noncsv = []
    for dp, dn, fn in os.walk(tdir):
        for f in fn:
            if not f.endswith('.csv'): noncsv.append(str((pathlib.Path(dp)/f).relative_to(tdir)))
    check(len(noncsv) == tm['nonCsvCount'], f'non-CSV file count {len(noncsv)} == manifest {tm["nonCsvCount"]}')
    check(sum(1 for x in noncsv if '.bak' in x) == tm['backupCount'] == 197, 'backup file count 197')
    check(tm['headerOnlyCount'] == 65, 'header-only table count 65')
    check(tm.get('baselineMatches') is True, 'Tables baseline match flag true')
    # protocol
    pids = []
    with open(ROOT/'ProtocolData/protocol_final.tsv', encoding='utf-8-sig') as fh:
        for r in csv.DictReader(fh, delimiter='\t'):
            if r.get('MsgID'): pids.append(int(r['MsgID']))
    pids = sorted(set(pids))
    pidsha = sha_bytes(('\n'.join(map(str, pids)) + '\n').encode())
    pb = doc['protocolBaseline']
    check(len(pids) == pb['msgIdCount'] == 3919, f'protocol MsgID count {len(pids)} == 3919')
    check(pidsha == pb['baselineMsgIdSetSha256'] and pb.get('baselineMatches') is True, 'protocol MsgID set matches 3.8 baseline hash')
    schema = json.load(open(ROOT/'ProtocolData/protocol_schema.json', encoding='utf-8'))
    check(len(schema.get('messages', {})) == pb['schemaMessages'] == 3919, 'protocol_schema messages 3919')
    check(len(schema.get('types', {})) == pb['schemaTypes'] == 5265, 'protocol_schema types 5265')
    pairs = list(zip(netdef['requestIds'], netdef['responseIds']))
    check(len(pairs) == 1324 and len(netdef['responseIds']) == 1324, 'netdef request/response 1324 pairs')
    hp = json.load(open(ROOT/'data/handler_plan.json', encoding='utf-8'))
    hpset = {(x['reqId'], x['rspId']) for x in hp}
    check(len(hp) == pb['handlerPlanCount'] == 1324 and hpset == set(pairs), 'handler_plan 1324 pairs match netdef')
    # official index raw + plaintext
    idx = ROOT/'data/cdn_cache/index_official.b64'
    m = next((r for r in doc['resources'] if r['id']=='index_official.b64'), {})
    check(sha_file(idx) == m.get('sha256'), 'official index raw sha256')
    raw = __import__('base64').b64decode(''.join(idx.read_text().split()))
    openssl = __import__('shutil').which('openssl')
    if openssl:
        p = subprocess.run([openssl,'enc','-d','-aes-256-cbc',
            '-K','b7e004bb9486769cf4eada26a276a32cc6aef402609b24ef561cfd56d19fd7ed',
            '-iv','7e9adce65056003401eed8a6d11d89c5'], input=raw, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        if p.returncode == 0:
            check(sha_bytes(p.stdout) == m.get('plaintextSha256') and len(p.stdout) == m.get('plaintextBytes'), 'official index plaintext 6134 bytes/sha256')
            try:
                j = json.loads(p.stdout.decode('utf-8'))
                check(j.get('ModifyTime') == m.get('modifyTime') and set(j.keys()) == set(m.get('topKeys', [])), 'official index ModifyTime/top keys')
            except Exception as e: check(False, f'official index JSON parse: {e}')
        else: check(False, 'openssl decrypt official index: ' + p.stderr.decode()[:80])
    else:
        print('  warn openssl unavailable; skipped plaintext decrypt check')
    # conflicts/issues
    check(len(doc.get('dataIssues', [])) == doc['summary'].get('dataIssueCount') == 15, 'dataIssues count 15')
    check(tm['collisions'] and len(tm['collisions']) == tm['collisionCount'] == 296, 'table collision count 296')
    check(tm['samePriorityDbCollisionCount'] == 128 and tm['differentContentCollisionCount'] == 218 and tm['crossOriginCollisionCount'] == 257, 'collision breakdown 128/218/257')
    check(dict(tm['originCounts']) == {'ConfigDB44':1082,'ConfigDB':1092,'ConfigDB/lang_*':171,'ConfigDB44/lang_*':8}, 'table origin counts match')
    print(f"\n[baseline-verify] {'PASS' if ok else 'FAIL'} | rules={len(rules)} grades={dict(grades)} confirmed={doc['summary']['confirmedRuleIds'].__len__()} pending={doc['summary']['pendingRuleIds'].__len__()} | resources_hashed={res_ok} traces={trace_checked} | tables={len(actual)} rows={total_rows} | issues={len(doc.get('dataIssues',[]))}")
    return 0 if ok else 1
if __name__ == '__main__': sys.exit(main())
