#!/usr/bin/env python3
"""Strict verifier for the 3.8 LIVE official baseline library (schema v2).

Usage:
  python3 scripts/verify_official_baseline.py [--repo-root DIR] [--baseline FILE]
      [--client-root DIR] [--original-package-root DIR] [--baseline38-root DIR]
      [--require-external]

Exit code 0 only if every checked invariant passes. Repository-local resources are
mandatory. External sibling roots (client38, original backup package, baseline38) are
optional by default so a clean clone + `scripts/bootstrap.sh` can be verified; pass
--require-external to make their hashes mandatory too.

This script verifies resource/schema provenance; it does NOT connect to a 3.8 LIVE
game server and does not treat client config facts as proof of official runtime rules.
"""
import argparse, collections, csv, hashlib, json, os, pathlib, re, shutil, subprocess, sys, tarfile
csv.field_size_limit(10 ** 9)

def sha_bytes(b): return hashlib.sha256(b).hexdigest()
def sha_file(p):
    h = hashlib.sha256()
    with open(p, 'rb') as f:
        for c in iter(lambda: f.read(1 << 20), b''): h.update(c)
    return h.hexdigest()

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--repo-root', default=str(pathlib.Path(__file__).resolve().parent.parent))
    ap.add_argument('--baseline', default=None)
    ap.add_argument('--client-root', default=None)
    ap.add_argument('--original-package-root', default=None)
    ap.add_argument('--baseline38-root', default=None)
    ap.add_argument('--require-external', action='store_true')
    args = ap.parse_args()
    root = pathlib.Path(args.repo_root).resolve()
    baseline_path = pathlib.Path(args.baseline).resolve() if args.baseline else root / 'data/official_baseline_3_8.json'
    ok = True
    passed = failed = 0
    def check(cond, msg):
        nonlocal ok, passed, failed
        if cond: passed += 1; print('  ok   ' + msg)
        else: ok = False; failed += 1; print('  FAIL ' + msg)
    def rel(p):
        p = pathlib.Path(p)
        return str(p.relative_to(root)) if p.is_absolute() and str(p).startswith(str(root)) else str(p)
    try: doc = json.load(open(baseline_path, encoding='utf-8'))
    except Exception as e:
        print('FAIL read baseline:', e); return 1

    # ---------- schema / target / evidence levels ----------
    check(doc.get('schema') == 'official_baseline_3_8.v2', 'schema == official_baseline_3_8.v2')
    check(doc.get('target', {}).get('version') == '3.8 LIVE', 'target.version == 3.8 LIVE')
    check(set(doc.get('evidenceLevels', {})) == set('ABCDE'), 'evidenceLevels defines A/B/C/D/E')
    check(isinstance(doc.get('provenance'), dict), 'provenance object present')
    prov = doc.get('provenance', {})
    for k in ('externalRoots', 'resourceIndex', 'clientOriginal', 'runtimeEnvironment', 'toolchain', 'zigrikaLts', 'extractionLogs', 'absolutePathPolicy'):
        check(k in prov, f'provenance.{k} present')
    ci = prov.get('clientOriginal', {})
    for k in ('originalArchive', 'extractedTree', 'versionIdentifier', 'platform', 'channel', 'extractionTool', 'extractionCommand', 'originalExtractionLog', 'thisRoundLog', 'keyFilesSha256'):
        check(k in ci, f'clientOriginal.{k} present')
    check(isinstance(prov.get('toolchain'), list) and len(prov.get('toolchain', [])) > 0, 'toolchain list present')
    check(all(('commit' in t and 'sha256' in t and 'version' in t) for t in prov.get('toolchain', [])), 'toolchain entries carry version/sha256/commit (null allowed with note)')
    check(isinstance(prov.get('zigrikaLts', {}).get('commit'), str) and len(prov['zigrikaLts']['commit']) == 40, 'Zigrika lts commit recorded')
    # no absolute paths in JSON string values (URLs allowed)
    abs_paths = []
    def walk_abs(x, path=''):
        if isinstance(x, str):
            if '/root/' in x or x.startswith('/root'):
                abs_paths.append((path, x))
        elif isinstance(x, list):
            for i, v in enumerate(x): walk_abs(v, f'{path}[{i}]')
        elif isinstance(x, dict):
            for k, v in x.items(): walk_abs(v, f'{path}.{k}')
    walk_abs({k: v for k, v in doc.items() if k != 'tablesManifest'})
    check(not abs_paths, f'no absolute path strings in baseline JSON top-level data (bad={abs_paths[:3]})')

    # ---------- resources ----------
    resources = doc.get('resources') or []
    res_by_id = {r.get('id'): r for r in resources}
    check(len(res_by_id) == len(resources), 'resource ids unique')
    res_required = ['id','path','kind','source','version','channel','evidenceLevel','extractionTool','extractionCommit','extractionCommand','extractionLog','resourceIndex','versionIdentifier','platform','originalFileSha256']
    for r in resources:
        miss = [k for k in res_required if k not in r]
        check(not miss, f"resource {r.get('id','?')} required provenance fields" + (f' missing={miss}' if miss else ''))
        check(r.get('evidenceLevel') in 'ABCDE', f"resource {r.get('id','?')} evidenceLevel valid")
        for pth in [r.get('path'), r.get('localCopyPath')]:
            if isinstance(pth, str) and pth.startswith('/'):
                check(False, f"resource {r.get('id','?')} path absolute: {pth}")
    # resolve & verify in-repo resource files
    res_hash_checked = 0
    for r in resources:
        rid = r['id']; p = r.get('path'); h = r.get('sha256')
        targets = []
        if isinstance(p, str) and p:
            fp = root / p
            if fp.is_file(): targets.append(fp)
        if r.get('localCopyPath'):
            lp = root / r['localCopyPath']
            if lp.is_file(): targets.append(lp)
        if h:
            if targets:
                good = all(sha_file(t) == h for t in targets)
                check(good, f"resource hash {rid} ({len(targets)} local file(s))")
                res_hash_checked += 1
            else:
                check(False, f"resource file missing for {rid}: path={p} localCopyPath={r.get('localCopyPath')}")
        else:
            # aggregate/optional resource; path may be synthetic or absent by design
            if p and (root / p).exists():
                print(f"  note resource {rid} has no single-file sha (aggregate/optional): {p}")

    # external roots / optional external hash verification
    ext_roots = prov.get('externalRoots', {})
    def ext_root(key, cli_value):
        if cli_value: return pathlib.Path(cli_value).resolve()
        val = ext_roots.get(key)
        return (root / val).resolve() if val else None
    client_root = ext_root('client', args.client_root)
    original_root = ext_root('originalPackage', args.original_package_root)
    base38_root = ext_root('baseline38', args.baseline38_root)
    ext_checked = 0
    def check_external_file(path, expected_sha, label):
        nonlocal ext_checked
        if path is None: return
        if path.exists():
            check(sha_file(path) == expected_sha, f'external hash {label}')
            ext_checked += 1
        elif args.require_external:
            check(False, f'external file missing: {label} ({path})')
        else:
            print(f'  note external root/file unavailable (allowed without --require-external): {label}')
    # client38 key files (relative to client root; keyFilesSha256 keys are basenames)
    key_files = ci.get('keyFilesSha256', {})
    client_rel = {
        'Protocol.js': 'Client/Content/Aki/JavaScript/Core/Define/Net/Protocol.js',
        'NetDefine.js': 'Client/Content/Aki/JavaScript/Core/Define/Net/NetDefine.js',
        'DropPackage.js': 'Client/Content/Aki/JavaScript/Core/Define/Config/DropPackage.js',
        'Net.js': 'Client/Content/Aki/JavaScript/Core/Net/Net.js',
        'MailInstance.js': 'Client/Content/Aki/JavaScript/Game/Module/Mail/MailInstance.js',
    }
    for name, expected in key_files.items():
        local = root / 'data/baseline_provenance/client38' / client_rel.get(name, '')
        if local.is_file(): check(sha_file(local) == expected, f'client copy hash {name}')
        if client_root and name in client_rel:
            check_external_file(client_root / client_rel[name], expected, f'client38 {name}')
    # original BuildInfo / ConfigVersion copies vs external package
    for local_name, orig_sub in [('ConfigDB_BuildInfo.txt', '4_工具脚本/out_pc/ConfigDB/BuildInfo.txt'),
                                  ('ConfigDB_ConfigVersion.txt', '4_工具脚本/out_pc/ConfigDB/ConfigVersion.txt')]:
        lf = root / 'data/baseline_provenance' / local_name
        if lf.is_file() and original_root:
            check_external_file(original_root / orig_sub, sha_file(lf), f'original {orig_sub}')
    # baseline38 / community copies vs originals when available
    if base38_root:
        for name in ('msgid_3.8.txt', 'tables_3.8.txt', 'msgid_realname_3.8.tsv'):
            check_external_file(base38_root / name, sha_file(root / 'data/baseline_provenance/baseline38' / name), f'baseline38 {name}')
    if original_root:
        for local_name, orig_sub in [('field_name_mapping.tsv','2_协议数据/field_name_mapping.tsv'),
                                     ('community_pools_38.json','2_协议数据/community_pools_38.json'),
                                     ('pb.zig','2_协议数据/proto_community/pb.zig')]:
            check_external_file(original_root / orig_sub, sha_file(root / 'data/baseline_provenance/community' / local_name), f'community/original {local_name}')
    # raw DB inventories if original root exists / required
    old_dbs = new_dbs = None
    if original_root and (original_root / '4_工具脚本/out_pc').exists():
        old_dir = original_root / '4_工具脚本/out_pc/ConfigDB'
        new_dir = original_root / '4_工具脚本/out_pc/ConfigDB44'
        old_dbs = {f[:-3].lower() for f in os.listdir(old_dir) if f.endswith('.db')} if old_dir.is_dir() else set()
        new_dbs = {f[:-3].lower() for f in os.listdir(new_dir) if f.endswith('.db')} if new_dir.is_dir() else set()
    if args.require_external:
        check(old_dbs is not None and new_dbs is not None and len(old_dbs) == 439 and len(new_dbs) == 178,
              f'raw DB inventory ConfigDB={len(old_dbs or [])} ConfigDB44={len(new_dbs or [])}')
    if old_dbs is not None and new_dbs is not None:
        check(len(old_dbs) == 439 and len(new_dbs) == 178, f'raw DB counts 439/178 (actual {len(old_dbs)}/{len(new_dbs)})')

    # ---------- rules / evidence levels ----------
    req_fields = ['system','feature','reqId','rspId','rule','resourceSource','resourceVersion','fileHash','evidenceLevel','factType','status','officialRuntimeBehaviorConfirmed','confirmed','unconfirmed','furtherVerification','currentImplementationLocation','differenceFromBaseline','trace']
    rules = doc.get('rules') or []
    check(len(rules) > 0, f'rules present ({len(rules)})')
    status_for = {'A':'official_behavior_confirmed','B':'client_resource_fact_confirmed','C':'reference_only','D':'pending','E':'pending'}
    fact_for = {'A':'official_runtime_behavior','B':'client_resource_or_protocol_contract_fact','C':'community_or_upstream_reference','D':'local_repository_evidence','E':'unverified_or_derived'}
    netdef = json.load(open(root / 'data/netdef.json', encoding='utf-8'))
    r2r = dict(zip(netdef['requestIds'], netdef['responseIds']))
    rule_ids = [r.get('id') for r in rules]
    check(len(set(rule_ids)) == len(rule_ids), 'rule ids unique')
    rule_grades = collections.Counter(); rule_status = collections.Counter(); traces_ok = 0
    for r in rules:
        rid = r.get('id','?'); miss = [k for k in req_fields if k not in r]
        check(not miss, f'{rid} required fields' + (f' missing={miss}' if miss else ''))
        g = r.get('evidenceLevel'); rule_grades[g] += 1; rule_status[r.get('status')] += 1
        check(g in 'ABCDE', f'{rid} evidenceLevel valid')
        check(r.get('status') == status_for.get(g), f'{rid} status matches evidence level ({status_for.get(g)})')
        check(r.get('factType') == fact_for.get(g), f'{rid} factType matches evidence level')
        check(r.get('officialRuntimeBehaviorConfirmed') is (g == 'A'), f'{rid} officialRuntimeBehaviorConfirmed only true for A')
        check(isinstance(r.get('resourceSource'), list) and all(x in res_by_id for x in r['resourceSource']), f'{rid} resourceSource ids exist')
        check(isinstance(r.get('confirmed'), list) and isinstance(r.get('unconfirmed'), list), f'{rid} confirmed/unconfirmed lists')
        check(isinstance(r.get('trace'), list) and len(r['trace']) > 0, f'{rid} trace nonempty')
        check(isinstance(r.get('fileHash'), str) and len(r['fileHash']) == 64, f'{rid} fileHash sha256')
        if r.get('reqId') is not None:
            check(r['reqId'] in r2r, f'{rid} reqId in netdef')
            if r.get('rspId') is not None: check(r2r.get(r['reqId']) == r['rspId'], f'{rid} rspId matches netdef')
        trace_hashes = set()
        for t in r.get('trace', []):
            tp = t.get('path'); fp = root / str(tp)
            if fp.is_file():
                hh = sha_file(fp); trace_hashes.add(hh)
                check(hh == t.get('sha256'), f'{rid} trace hash {tp}')
                traces_ok += 1
            else:
                check(False, f'{rid} trace file missing {tp}')
        if r.get('fileHash'): check(r['fileHash'] in trace_hashes, f'{rid} primary fileHash is one of trace hashes')

    # ---------- protocol dynamic: 3 distinct layers ----------
    # (1) Original historical 3919 baseline, preserved in historical snapshot files.
    pb = doc.get('protocolBaseline', {})
    hist = doc.get('historicalProtocolBaseline', {})
    def read_ids(rel):
        out=[]
        with open(root / rel, encoding='utf-8-sig') as fh:
            for row in csv.DictReader(fh, delimiter='\t'):
                if row.get('MsgID'): out.append(int(row['MsgID']))
        return sorted(set(out))
    old_tsv_rel = 'data/proto_3_8_1/baseline_old_protocol/protocol_final.tsv'
    old_ids = read_ids(old_tsv_rel); old_sha = sha_bytes(('\n'.join(map(str, old_ids)) + '\n').encode())
    check(len(old_ids) == pb.get('msgIdCount') == 3919, f'historical protocol MsgID count {len(old_ids)} == original baseline 3919')
    check(old_sha == pb.get('baselineMsgIdSetSha256'), 'historical protocol MsgID set hash matches original 3919 baseline')
    check(sha_file(root / old_tsv_rel) == pb.get('msgIdTsvSha256'), 'historical TSV file hash matches original baseline')
    old_schema = json.load(open(root / 'data/proto_3_8_1/baseline_old_protocol/protocol_schema.json', encoding='utf-8'))
    check(len(old_schema.get('messages', {})) == pb.get('schemaMessages') == 3919, f'historical schema messages {len(old_schema.get("messages", {}))} == original 3919')
    check(len(old_schema.get('types', {})) == pb.get('schemaTypes') == 5265, f'historical schema types {len(old_schema.get("types", {}))} == original 5265')
    check(hist.get('protocolFileHashes', {}).get('tsv') == pb.get('msgIdTsvSha256'), 'historical snapshot provenance links original TSV hash')
    check(sha_file(root / hist.get('snapshotOfficialBaseline','')) == hist.get('snapshotOfficialBaselineSha256'), 'original official baseline JSON snapshot hash')
    # (2) Real 3.8.1 client source hashes / counts, independent of generated protocol files.
    rc = doc.get('realClientProtocolSource', {})
    client_manifest_path = root / rc.get('clientManifest','data/proto_3_8_1/client_protocol_3_8_1.json')
    check(client_manifest_path.is_file() and rc.get('messageDefineCount') == 3951, 'real client source manifest exists and messageDefine=3951')
    if client_manifest_path.is_file():
        cm = json.load(open(client_manifest_path, encoding='utf-8'))
        check(sha_file(client_manifest_path) == rc.get('clientManifestSha256'), 'real client manifest hash matches provenance')
        check(cm.get('counts',{}).get('messageDefine') == 3951 and cm.get('counts',{}).get('messageTypes') == 5595, 'real client manifest counts 3951/5595')
        check(rc.get('protocolJs',{}).get('sha256') == cm.get('sources',{}).get('protocolJs',{}).get('sha256') == '3356189638b3c531a2ff3b249dc2b07f1fbc0943f4b2ca9674d5bcb0790eed31', 'real client Protocol.js hash matches 3.8.1 source')
        check(rc.get('netDefineJs',{}).get('sha256') == cm.get('sources',{}).get('netDefineJs',{}).get('sha256') == '41b6e24268a9917bca8bfae43dea453a4ce3112278024b456a004009f49d15b8', 'real client NetDefine.js hash matches 3.8.1 source')
    # (3) Current generated 3951 target; only self-consistency here, Gate is the independent client validation.
    cg = doc.get('currentGeneratedProtocol', {})
    pids = read_ids('ProtocolData/protocol_final.tsv'); pidsha = sha_bytes(('\n'.join(map(str, pids)) + '\n').encode())
    check(len(pids) == cg.get('msgIdCount') == 3951, f'current generated protocol MsgID count {len(pids)} == 3951')
    check(pidsha == cg.get('msgIdSetSha256'), 'current generated MsgID set hash matches currentGeneratedProtocol')
    schema = json.load(open(root / 'ProtocolData/protocol_schema.json', encoding='utf-8'))
    check(len(schema.get('messages', {})) == cg.get('schemaMessages') == 3951, f'current schema messages {len(schema.get("messages", {}))} == 3951')
    check(len(schema.get('types', {})) == cg.get('schemaTypes') == 5595, f'current schema types {len(schema.get("types", {}))} == 5595')
    check(sha_file(root / 'ProtocolData/protocol_final.tsv') == cg.get('hashes',{}).get('tsv'), 'current TSV hash matches currentGeneratedProtocol (self-consistency)')
    check(sha_file(root / 'ProtocolData/protocol_final.proto') == cg.get('hashes',{}).get('proto'), 'current proto hash matches currentGeneratedProtocol (self-consistency)')
    check(sha_file(root / 'ProtocolData/protocol_schema.json') == cg.get('hashes',{}).get('schema'), 'current schema hash matches currentGeneratedProtocol (self-consistency)')
    pairs = list(zip(netdef['requestIds'], netdef['responseIds']))
    check(len(netdef['requestIds']) == len(netdef['responseIds']) == pb.get('netdefRequestCount'), 'netdef req/rsp counts match original baseline')
    hp = json.load(open(root / 'data/handler_plan.json', encoding='utf-8'))
    hpset = {(x.get('reqId'), x.get('rspId')) for x in hp}
    check(len(hp) == pb.get('handlerPlanCount') and hpset == set(pairs), 'handler_plan count/pairs match netdef')

    # ---------- tables dynamic ----------
    tm = doc.get('tablesManifest', {}); tdir = root / 'Tables'
    check(tdir.is_dir(), 'Tables directory exists')
    csv_files = sorted(tdir.rglob('*.csv'))
    rels = sorted(str(p.relative_to(tdir)) for p in csv_files)
    dirs = sorted({str(p.parent.relative_to(tdir)) for p in csv_files})
    total_rows = 0; header_only = []; empty_files = []; dup_headers = []; bad_cols = []; parse_errors = []
    for p in csv_files:
        rel = str(p.relative_to(tdir))
        try:
            with open(p, encoding='utf-8-sig', newline='') as fh: rr = list(csv.reader(fh))
            if not rr:
                empty_files.append(rel); continue
            hdr = rr[0]; rows = len(rr) - 1; total_rows += rows
            if len(rr) == 1: header_only.append(rel)
            if len(set(hdr)) != len(hdr): dup_headers.append(rel)
            if any(len(x) != len(hdr) for x in rr[1:]): bad_cols.append(rel)
        except Exception as e: parse_errors.append((rel, str(e)))
    check(len(csv_files) == tm.get('csvCount') == doc['summary'].get('tableCsvCount'), f'CSV count {len(csv_files)} == manifest/summary')
    check(len(dirs) == tm.get('dirs') == doc['summary'].get('tableDirCount'), f'Table dirs {len(dirs)} == manifest/summary')
    check(sha_bytes(('\n'.join(rels) + '\n').encode()) == tm.get('relativePathSetSha256'), 'Tables path-set sha256')
    check(tm.get('baselineMatches') is True, 'Tables baselineMatches flag true')
    check(total_rows == tm.get('totalRows') == doc['summary'].get('tableRows'), f'Table total rows {total_rows} == manifest/summary')
    check(len(header_only) == tm.get('headerOnlyCount'), f'header-only count {len(header_only)} == manifest')
    check(empty_files == tm.get('emptyFiles') == [] and not parse_errors and not bad_cols and not dup_headers, 'Tables parse/empty/column/dup-header checks')
    man = {x['relativePath']: x for x in tm.get('files', [])}
    check(set(man) == set(rels) and len(man) == len(rels), f'manifest path set equals filesystem ({len(man)})')
    bad = 0; origin_counts = collections.Counter(); origin_dir_errors = []
    for p in csv_files:
        rel = str(p.relative_to(tdir)); m = man.get(rel, {})
        if sha_file(p) != m.get('sha256') or p.stat().st_size != m.get('size'): bad += 1
        # row/col recompute for this file (stored in manifest)
        try:
            with open(p, encoding='utf-8-sig', newline='') as fh: rr = list(csv.reader(fh))
            rc = max(0, len(rr) - 1) if rr else 0; cc = len(rr[0]) if rr else 0
        except Exception: rc = -1; cc = -1
        if rc != m.get('rows') or cc != m.get('columns'): bad += 1
        origin_counts[m.get('origin')] += 1
        # origin directory vs external raw DB sets when available
        dbdir = rel.split('/', 1)[0].lower()
        if old_dbs is not None and new_dbs is not None:
            expected = m.get('origin')
            if expected == 'ConfigDB' and dbdir not in old_dbs: origin_dir_errors.append(rel)
            elif expected == 'ConfigDB44' and dbdir not in new_dbs: origin_dir_errors.append(rel)
            elif expected == 'ConfigDB/lang_*' and dbdir not in old_dbs: origin_dir_errors.append(rel)
            elif expected == 'ConfigDB44/lang_*' and dbdir not in new_dbs: origin_dir_errors.append(rel)
    check(bad == 0, f'all CSV hashes/sizes/rows/columns match manifest (bad={bad})')
    check(dict(origin_counts) == tm.get('originCounts') == doc['summary'].get('originCounts'), f'origin counts match manifest/summary {dict(origin_counts)}')
    if old_dbs is not None and new_dbs is not None:
        check(not origin_dir_errors, f'manifest origin directories belong to the declared ConfigDB/ConfigDB44 set (bad={origin_dir_errors[:3]})')
    # non-csv & metadata
    noncsv = sorted(str(p.relative_to(tdir)) for p in tdir.rglob('*') if p.is_file() and p.suffix != '.csv')
    check(len(noncsv) == tm.get('nonCsvCount'), f'non-CSV count {len(noncsv)} == manifest')
    check(len([x for x in noncsv if '.bak' in x]) == tm.get('backupCount'), 'backup file count matches manifest')
    if (tdir / '_schema_miss.tsv').is_file():
        sm = sum(1 for _ in open(tdir / '_schema_miss.tsv', encoding='utf-8-sig').read().splitlines() if _.strip()) - 1
        check(sm == tm.get('schemaMissCount'), f'_schema_miss entries {sm} == manifest')
    else: check(False, '_schema_miss.tsv missing')
    # collision dynamic recomputation & JSON processing completeness
    groups = collections.defaultdict(list)
    for p in csv_files: groups[p.name[:-4].lower()].append(str(p.relative_to(tdir)))
    def priority(table, path):
        d = path.split('/')[0]
        if table == 'activitysign' and d == 'db_activity': return 0
        return 100 if d.startswith('lang_') else 10
    expected_coll = {}
    for table, paths in groups.items():
        if len(paths) > 1:
            chosen = sorted(paths, key=lambda x: (priority(table, x), x.split('/')[0]))[0]
            expected_coll[table] = (chosen, paths)
    json_coll = {c['table']: c for c in tm.get('collisions', [])}
    check(len(json_coll) == len(tm.get('collisions', [])) == tm.get('collisionCount') == doc['summary'].get('collisionCount') == len(expected_coll),
          f'collision count JSON == dynamic ({len(expected_coll)})')
    check(set(json_coll) == set(expected_coll), 'collision table names equal dynamic duplicate set')
    coll_bad = 0; ambiguous = 0
    for table, (chosen, paths) in expected_coll.items():
        c = json_coll.get(table)
        if not c: coll_bad += 1; continue
        if c.get('status') != 'ambiguous' or c.get('officialChoiceConfirmed') is not False: coll_bad += 1
        else: ambiguous += 1
        if c.get('chosen') != chosen or c.get('chosenPath') != chosen: coll_bad += 1
        if c.get('chosenPriority') != priority(table, chosen): coll_bad += 1
        ent = man[chosen]
        if c.get('chosenHash') != ent['sha256'] or c.get('chosenRows') != ent['rows'] or c.get('chosenSize') != ent['size']: coll_bad += 1
        for k in ('selectionRule','selectionBasis','requiredEvidence'):
            if not c.get(k): coll_bad += 1
        alts = c.get('alternatives', [])
        if {a.get('path') for a in alts} != set(paths) - {chosen}: coll_bad += 1
        for a in alts:
            ae = man.get(a.get('path'), {})
            if a.get('hash') != ae.get('sha256') or a.get('rows') != ae.get('rows') or a.get('priority') != priority(table, a.get('path')): coll_bad += 1
            if 'sourceOrigin' not in a or 'size' not in a: coll_bad += 1
    check(coll_bad == 0, f'every collision has chosen/source/hash/rows/priority/selection basis and status=ambiguous (bad={coll_bad}, ambiguous={ambiguous})')
    check(ambiguous == tm.get('ambiguousCollisionCount') == doc['summary'].get('ambiguousCollisionCount'), f'ambiguous collision count {ambiguous} == manifest/summary')
    # vendor/tables.tar.gz restore contents
    vtab = root / 'vendor/tables.tar.gz'
    check(vtab.is_file(), 'vendor/tables.tar.gz exists')
    if vtab.is_file():
        sums = {}
        vsum = root / 'vendor/SHA256SUMS'
        if vsum.is_file():
            for line in vsum.read_text(encoding='utf-8').splitlines():
                parts = line.split()
                if len(parts) == 2: sums[parts[1].lstrip('*')] = parts[0]
        check(sums.get('tables.tar.gz') == sha_file(vtab), 'vendor/SHA256SUMS tables.tar.gz hash')
        try:
            tar_bad = 0; tar_seen = set()
            with tarfile.open(vtab, 'r:gz') as tf:
                for m in tf:
                    if not m.isfile(): continue
                    name = m.name
                    if name.startswith('./'): name = name[2:]
                    if name.startswith('Tables/'): r = name[len('Tables/'):]
                    else: r = name
                    tar_seen.add(r)
                    dat = tf.extractfile(m).read()
                    if r in man:
                        if sha_bytes(dat) != man[r]['sha256'] or len(dat) != man[r]['size']: tar_bad += 1
                    elif r not in noncsv: tar_bad += 1
            check(tar_seen == set(man) | set(noncsv) and tar_bad == 0, f'vendor/tables.tar.gz restores all {len(man)} CSV + {len(noncsv)} non-CSV files with matching hashes (bad={tar_bad})')
        except Exception as e:
            check(False, f'vendor/tables.tar.gz readable: {e}')

    # ---------- launcher index ----------
    raw_p = root / 'data/cdn_cache/index_official.b64'; plain_p = root / 'data/cdn_cache/index_official.plain.json'
    check(raw_p.is_file() and plain_p.is_file(), 'official index raw + plaintext copies exist')
    if raw_p.is_file() and plain_p.is_file():
        check(sha_file(raw_p) == next((r.get('sha256') for r in resources if r['id']=='index_official.b64'), None), 'official index raw hash')
        check(sha_file(plain_p) == next((r.get('sha256') for r in resources if r['id']=='index_official.plain.json'), None), 'official index plaintext copy hash')
        openssl = shutil.which('openssl')
        if openssl:
            import base64
            raw = base64.b64decode(''.join(raw_p.read_text().split()))
            p = subprocess.run([openssl,'enc','-d','-aes-256-cbc','-K','b7e004bb9486769cf4eada26a276a32cc6aef402609b24ef561cfd56d19fd7ed','-iv','7e9adce65056003401eed8a6d11d89c5'], input=raw, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
            check(p.returncode == 0 and p.stdout == plain_p.read_bytes(), 'official index decrypts to committed plaintext copy (openssl)')
            if p.returncode == 0:
                try:
                    j = json.loads(p.stdout.decode('utf-8'))
                    check(j.get('ModifyTime') == 1794212845 and set(j.keys()) == {'default','p1','ModifyTime'}, 'official index ModifyTime/top keys')
                except Exception as e: check(False, f'official index JSON parse: {e}')
        else:
            check(False, 'openssl unavailable for official index decrypt verification')

    # ---------- data issues / summary consistency ----------
    issues = doc.get('dataIssues') or []
    check(len({x.get('id') for x in issues}) == len(issues), 'dataIssue ids unique')
    for x in issues:
        check(all(k in x for k in ('id','severity','type','detail','neededEvidence')), f"dataIssue {x.get('id','?')} fields")
    check(len(issues) == doc['summary'].get('dataIssueCount'), f'dataIssue count {len(issues)} == summary')
    check(dict(rule_grades) == doc['summary'].get('ruleGrades'), f'ruleGrades summary matches dynamic {dict(rule_grades)}')
    check(dict(rule_status) == doc['summary'].get('statusCounts'), f'statusCounts summary matches dynamic {dict(rule_status)}')
    check(doc['summary'].get('officialRuntimeBehaviorConfirmedCount') == rule_status.get('official_behavior_confirmed', 0), 'official runtime confirmed count dynamic')
    check(doc['summary'].get('clientResourceFactConfirmedCount') == rule_status.get('client_resource_fact_confirmed', 0), 'client resource fact confirmed count dynamic')
    check(doc['summary'].get('officialRuntimeBehaviorConfirmedRuleIds', []) == [r['id'] for r in rules if r['status']=='official_behavior_confirmed'], 'official behavior rule id list matches')
    check(doc['summary'].get('clientResourceFactConfirmedRuleIds', []) == [r['id'] for r in rules if r['status']=='client_resource_fact_confirmed'], 'client fact rule id list matches')
    check(doc['summary'].get('pendingRuleIds', []) == [r['id'] for r in rules if r['status']=='pending'], 'pending rule id list matches')
    check(doc['summary'].get('referenceOnlyRuleIds', []) == [r['id'] for r in rules if r['status']=='reference_only'], 'reference-only rule id list matches')
    check(len(issues) == len([x for x in issues if x.get('type')]) and len(issues) > 0, 'dataIssues present')

    print('\n[baseline-verify] %s | rules=%d grades=%s status=%s | resources=%d hashed=%d | traces=%d external_checked=%d | tables=%d dirs=%d rows=%d collisions=%d ambiguous=%d issues=%d | checks pass=%d fail=%d' %
          ('PASS' if ok else 'FAIL', len(rules), dict(rule_grades), dict(rule_status), len(resources), res_hash_checked, traces_ok, ext_checked, len(csv_files), len(dirs), total_rows, len(expected_coll), ambiguous, len(issues), passed, failed))
    return 0 if ok else 1
if __name__ == '__main__': sys.exit(main())
