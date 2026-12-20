#!/usr/bin/env python3
"""3.8 LIVE proto completeness gate.

Compares the real 3.8.1 client manifest (NetDefine.js + Protocol.js extraction)
against ProtocolData/protocol_final.tsv, protocol_final.proto and protocol_schema.json.
Every failure is emitted with MsgID, message type, field number/name and reason.
"""
import argparse, csv, hashlib, json, pathlib, re, sys, datetime

ROOT = pathlib.Path(__file__).resolve().parent.parent

def sha(p): return hashlib.sha256(pathlib.Path(p).read_bytes()).hexdigest()

def sanitize_type(name): return name.replace('$', '_D').replace('.', '_N_')

def parse_proto_messages(path):
    """Return {proto_message_name: {fieldNumber: {type,repeated,map,name}}} and enum names."""
    lines = path.read_text(encoding='utf-8-sig').splitlines()
    msgs = {}; enums = set(); cur = None; depth = 0; body = []; curline = 0
    for ln, line in enumerate(lines, 1):
        s = line.strip()
        if not s or s.startswith('//'): continue
        mi = re.match(r'^message\s+(\w+)\s*\{\s*\}$', s)
        if cur is None and mi:
            msgs[mi.group(1)] = {'line': ln, 'fields': {}}; continue
        me = re.match(r'^enum\s+(\w+)\s*\{\s*$', s)
        if cur is None and me: enums.add(me.group(1)); continue
        mo = re.match(r'^message\s+(\w+)\s*\{\s*$', s)
        if cur is None and mo:
            cur = mo.group(1); curline = ln; depth = 1; body = []; continue
        if cur is not None:
            depth += s.count('{') - s.count('}')
            if depth == 0:
                fs = {}
                for l in body:
                    fm = re.match(r'^(?:(repeated)\s+)?(map<[^>]+>|[\w.]+)\s+([\w$]+)\s*=\s*(\d+)\s*(?:\[[^\]]*\])?;', l)
                    if fm:
                        rep, typ, fname, num = fm.groups()
                        fs[int(num)] = {'type': typ, 'repeated': bool(rep), 'map': typ.startswith('map<'), 'name': fname}
                msgs[cur] = {'line': curline, 'fields': fs}; cur = None; body = []
            else: body.append(s)
    return msgs, enums

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--protocol-dir', default=str(ROOT / 'ProtocolData'))
    ap.add_argument('--manifest', default=str(ROOT / 'data/proto_3_8_1/client_protocol_3_8_1.json'))
    ap.add_argument('--input-manifest', default=str(ROOT / 'data/proto_3_8_1/input_manifest.json'))
    ap.add_argument('--out', default=str(ROOT / 'data/proto_3_8_1/gate_report.json'))
    ap.add_argument('--no-hash-check', action='store_true')
    a = ap.parse_args()
    pdir = pathlib.Path(a.protocol_dir); m = json.loads(pathlib.Path(a.manifest).read_text(encoding='utf-8'))
    schema = json.loads((pdir / 'protocol_schema.json').read_text(encoding='utf-8'))
    proto_msgs, proto_enums = parse_proto_messages(pdir / 'protocol_final.proto')
    tsv_rows = {}
    with open(pdir / 'protocol_final.tsv', encoding='utf-8-sig', newline='') as f:
        for r in csv.DictReader(f, delimiter='\t'):
            try: tsv_rows[int(r['MsgID'])] = r
            except Exception: pass

    client_ids = {int(k): v for k, v in m['messageDefine'].items()}
    kinds = m.get('kinds', {})
    client_fields = m['fields']; client_enums = m.get('enums', {})
    schema_messages = {int(k): v for k, v in schema.get('messages', {}).items()}
    schema_types = schema.get('types', {})
    issues = []
    def issue(check, reason, msgId=None, messageType=None, fieldNumber=None, fieldName=None, expected=None, actual=None):
        issues.append({'check': check, 'msgId': msgId, 'messageType': messageType, 'fieldNumber': fieldNumber,
                       'fieldName': fieldName, 'expected': expected, 'actual': actual, 'reason': reason})

    # 1. coverage
    missing_ids = sorted(set(client_ids) - set(tsv_rows))
    extra_tsv = sorted(set(tsv_rows) - set(client_ids))
    missing_schema_ids = sorted(set(client_ids) - set(schema_messages))
    for mid in missing_ids:
        issue('coverage', 'MsgID missing from protocol_final.tsv', mid, client_ids[mid], expected='present in TSV', actual='missing')
    for mid in extra_tsv:
        issue('coverage', 'TSV has MsgID not in real 3.8.1 messageDefine', mid, tsv_rows[mid].get('Message'), expected='subset of 3951', actual='extra')
    for mid in missing_schema_ids:
        issue('coverage', 'MsgID missing from protocol_schema.messages', mid, client_ids[mid], expected='present in schema', actual='missing')
    coverage = {'ok': not (missing_ids or extra_tsv or missing_schema_ids), 'clientMsgIds': len(client_ids),
                'tsvMsgIds': len(tsv_rows), 'schemaMsgIds': len(schema_messages),
                'missingFromTsv': [{'msgId': i, 'clientType': client_ids[i], 'kinds': kinds.get(str(i), [])} for i in missing_ids],
                'extraTsv': extra_tsv, 'missingFromSchema': [{'msgId': i, 'clientType': client_ids[i]} for i in missing_schema_ids]}

    # 2. MsgID -> type mapping + kind
    mapping_mismatches = []; kind_mismatches = []
    for mid, ctype in sorted(client_ids.items()):
        actual_msg_type = '.Aki.Protocol.' + ctype
        sm = schema_messages.get(mid); tm = tsv_rows.get(mid, {}).get('Message')
        if sm != actual_msg_type:
            mapping_mismatches.append({'msgId': mid, 'expectedType': actual_msg_type, 'schemaType': sm, 'reason': 'schema messages mapping differs'})
            issue('msgIdTypeMapping', 'schema MsgID target differs from real client type', mid, ctype, expected=actual_msg_type, actual=sm)
        if tm != ctype:
            mapping_mismatches.append({'msgId': mid, 'expectedType': ctype, 'tsvType': tm, 'reason': 'TSV Message column differs'})
            issue('msgIdTypeMapping', 'TSV Message differs from real client type', mid, ctype, expected=ctype, actual=tm)
        # kind: normalize Request/Response/Notify/Push from NetDefine arrays, compare when TSV Kind present
        expected_kind = kinds.get(str(mid), [])
        tkind = tsv_rows.get(mid, {}).get('Kind')
        if expected_kind and tkind and tkind not in expected_kind and tkind not in '/'.join(expected_kind):
            kind_mismatches.append({'msgId': mid, 'expected': expected_kind, 'tsvKind': tkind})
            issue('msgIdTypeMapping', 'TSV Kind differs from real NetDefine array membership', mid, ctype, expected=expected_kind, actual=tkind)
    mapping = {'ok': not (mapping_mismatches or kind_mismatches), 'mismatchCount': len(mapping_mismatches), 'mismatches': mapping_mismatches,
               'kindMismatchCount': len(kind_mismatches), 'kindMismatches': kind_mismatches}

    # 3-5 field number/type/structure checks (compare each MsgID's real type to schema type)
    field_number_issues = []; field_type_issues = []; field_struct_issues = []; field_name_issues = []
    compared_types = set(); compared_fields = 0
    for mid, ctype in sorted(client_ids.items()):
        afields = {f['fieldNumber']: f for f in client_fields.get(ctype, [])}
        full = schema_messages.get(mid); st = schema_types.get(full) if full else None
        sfields = {int(f['id']): f for f in st.get('fields', [])} if st else {}
        compared_types.add(ctype)
        missing_nums = sorted(set(afields) - set(sfields)); extra_nums = sorted(set(sfields) - set(afields))
        if missing_nums:
            detail = [{'fieldNumber': n, 'fieldName': afields[n]['name'], 'fieldType': afields[n]['type'], 'reason': 'missing in schema'} for n in missing_nums]
            field_number_issues.append({'msgId': mid, 'messageType': ctype, 'schemaType': full, 'missingFromSchema': detail, 'extraInSchema': []})
            for n in missing_nums:
                issue('fieldNumbers', 'field number present in real client but missing in schema', mid, ctype, n, afields[n]['name'], expected='present', actual='missing')
        if extra_nums:
            detail = [{'fieldNumber': n, 'fieldName': sfields[n].get('name'), 'reason': 'extra in schema'} for n in extra_nums]
            if not missing_nums:
                field_number_issues.append({'msgId': mid, 'messageType': ctype, 'schemaType': full, 'missingFromSchema': [], 'extraInSchema': detail})
            else:
                # merge into last detail for this msgId
                field_number_issues[-1]['extraInSchema'] = detail
            for n in extra_nums:
                issue('fieldNumbers', 'field number in schema not in real client', mid, ctype, n, sfields[n].get('name'), expected='absent', actual='present')
        for n in sorted(set(afields) & set(sfields)):
            compared_fields += 1; af = afields[n]; sf = sfields[n]
            # field type: scalar or message; for map compare value type, key separately in structure
            exp_type = af['valueType'] if af.get('map') else af['type']
            act_type = sf.get('type')
            if exp_type != act_type:
                field_type_issues.append({'msgId': mid, 'messageType': ctype, 'fieldNumber': n, 'fieldName': af['name'], 'expectedType': exp_type, 'actualType': act_type, 'reason': 'type differs'})
                issue('fieldTypes', 'field type differs from real client', mid, ctype, n, af['name'], expected=exp_type, actual=act_type)
            # structure
            exp_struct = {'repeated': bool(af['repeated']), 'map': bool(af['map']), 'keyType': af.get('keyType') if af.get('map') else None, 'valueType': exp_type}
            act_struct = {'repeated': (sf.get('rule') == 'repeated'), 'map': bool(sf.get('map')), 'keyType': sf.get('keyType') if sf.get('map') else None, 'valueType': act_type}
            if exp_struct != act_struct:
                field_struct_issues.append({'msgId': mid, 'messageType': ctype, 'fieldNumber': n, 'fieldName': af['name'], 'expected': exp_struct, 'actual': act_struct, 'reason': 'repeated/map structure differs'})
                issue('fieldStructures', 'repeated/map structure differs from real client', mid, ctype, n, af['name'], expected=exp_struct, actual=act_struct)
            # actual client field name (schema originalName preserves it even when runtime alias is kept)
            exp_name = af['name']; act_name = sf.get('originalName', sf.get('name'))
            if exp_name != act_name:
                field_name_issues.append({'msgId': mid, 'messageType': ctype, 'fieldNumber': n, 'expectedName': exp_name, 'actualName': act_name, 'reason': 'original field name differs'})
                issue('fieldNames', 'original field name differs from real client', mid, ctype, n, exp_name, expected=exp_name, actual=act_name)
    field_numbers = {'ok': not field_number_issues, 'comparedMsgIds': len(client_ids), 'comparedFields': compared_fields,
                     'mismatchCount': len(field_number_issues), 'mismatches': field_number_issues}
    field_types = {'ok': not field_type_issues, 'comparedFields': compared_fields, 'mismatchCount': len(field_type_issues), 'mismatches': field_type_issues}
    field_structures = {'ok': not field_struct_issues, 'comparedFields': compared_fields, 'mismatchCount': len(field_struct_issues), 'mismatches': field_struct_issues}
    field_names = {'ok': not field_name_issues, 'mismatchCount': len(field_name_issues), 'mismatches': field_name_issues}

    # 6. unresolved
    unres_manifest = m.get('unresolved', [])
    unresolved_rows = []
    uf = pathlib.Path(a.out).parent / 'unresolved_fields.tsv'
    if uf.exists():
        with open(uf, encoding='utf-8', newline='') as f:
            unresolved_rows = list(csv.DictReader(f, delimiter='\t'))
    unresolved = {'ok': len(unres_manifest) == 0 and len(unresolved_rows) == 0, 'manifestCount': len(unres_manifest),
                  'listFileCount': len(unresolved_rows), 'fields': unres_manifest}
    for u in unres_manifest:
        issue('unresolved', 'real client field extraction unresolved', None, u.get('message'), None, u.get('field'), expected='resolved', actual=u.get('reason'))

    # 7. empty/placeholder structures
    actual_empty = {t for t, fs in client_fields.items() if not fs}
    schema_empty = {full.split('.')[-1] for full, t in schema_types.items() if not t.get('fields')}
    # use exact actual type names (strip only .Aki.Protocol prefix, preserve inner dots)
    schema_empty = {full[len('.Aki.Protocol.'):] for full, t in schema_types.items() if full.startswith('.Aki.Protocol.') and not t.get('fields')}
    unexplained = sorted(schema_empty - actual_empty)
    missing_empty_schema = sorted(actual_empty - schema_empty)
    for t in unexplained:
        issue('emptyPlaceholders', 'schema type has zero fields but real client has fields', None, t, expected='non-empty or real-empty', actual='empty')
    for t in missing_empty_schema:
        issue('emptyPlaceholders', 'real client empty type missing/empty representation in schema', None, t, expected='empty type present', actual='missing')
    placeholders = {'ok': not (unexplained or missing_empty_schema), 'clientEmptyTypeCount': len(actual_empty),
                    'schemaEmptyTypeCount': len(schema_empty), 'unexplainedPlaceholderTypes': unexplained,
                    'missingEmptySchemaTypes': missing_empty_schema,
                    'realEmptyTypes': sorted(actual_empty)}

    # 8. namespaced types
    ns_ids = {mid: t for mid, t in client_ids.items() if '.' in t}
    ns_bad = []
    for mid, t in sorted(ns_ids.items()):
        sm = schema_messages.get(mid)
        if sm != '.Aki.Protocol.' + t:
            ns_bad.append({'msgId': mid, 'expected': t, 'schema': sm})
            issue('namespacedTypes', 'namespaced client type not preserved in schema MsgID mapping', mid, t, expected='.Aki.Protocol.' + t, actual=sm)
        if t in ('CombatMessage.$fs', 'CombatMessage.Hfs', 'CombatMessage.aZn', 'CombatMessage.sZn', 'CombatMessage.Vfs', 'CombatMessage.jfs',
                 'Debug.FZn', 'Debug.VZn', 'Debug.GZn', 'Debug.OZn', 'Ai.zXn', 'Ai.ZXn'):
            # no guessed R/S type names in TSV/schema for these IDs
            if tsv_rows.get(mid, {}).get('Message') != t or sm != '.Aki.Protocol.' + t:
                ns_bad.append({'msgId': mid, 'expected': t, 'schema': sm, 'tsv': tsv_rows.get(mid, {}).get('Message')})
    namespaced = {'ok': not ns_bad, 'clientNamespacedMsgIds': len(ns_ids), 'mismatches': ns_bad,
                  'mapped': [{'msgId': mid, 'clientType': t, 'schemaType': schema_messages.get(mid)} for mid, t in sorted(ns_ids.items())]}

    # proto declarations and mapping
    proto_missing = []
    for t in client_fields:
        if sanitize_type(t) not in proto_msgs:
            proto_missing.append({'clientType': t, 'expectedProtoName': sanitize_type(t)})
            issue('protoDeclarations', 'real client message type absent from protocol_final.proto', None, t, expected=sanitize_type(t), actual='missing')
    proto_check = {'ok': not proto_missing, 'protoMessageDeclarations': len(proto_msgs), 'clientMessageTypes': len(client_fields),
                   'missingProtoTypes': proto_missing}

    # 9. enums
    proto_enum_names = proto_enums
    enum_field_refs = []
    for t, fs in client_fields.items():
        for f in fs:
            if f.get('map'):
                if f.get('valueType') in client_enums: enum_field_refs.append({'type':t,'field':f['name'],'fieldNumber':f['fieldNumber'],'enum':f['valueType']})
            elif f['type'] in client_enums: enum_field_refs.append({'type':t,'field':f['name'],'fieldNumber':f['fieldNumber'],'enum':f['type']})
    schema_enum_refs = []
    for t, ty in schema_types.items():
        for f in ty.get('fields', []):
            if f.get('kind') == 'enum' or f.get('type') in schema.get('enums', {}):
                schema_enum_refs.append({'type':t,'field':f.get('name'),'fieldNumber':f.get('id')})
    enum_ok = len(schema.get('enums', {})) == len(client_enums) if enum_field_refs else len(schema.get('enums', {})) == 0
    enums_check = {'ok': enum_ok, 'clientEnumDeclarations': len(client_enums), 'clientEnumValues': sum(len(v) for v in client_enums.values()),
                   'protoEnumDeclarations': len(proto_enum_names), 'schemaEnums': len(schema.get('enums', {})),
                   'clientFieldEnumReferences': len(enum_field_refs), 'schemaEnumFieldReferences': len(schema_enum_refs),
                   'unreferencedEnumCount': len(client_enums), 'decision': 'schema.enums empty because client field encoders use scalar writers and no field references an enum; declarations retained in proto/client manifest',
                   'clientFieldRefs': enum_field_refs, 'schemaFieldRefs': schema_enum_refs}
    if not enum_ok:
        issue('enums', 'schema enum coverage differs from real-client enum-reference evidence', expected=len(client_enums) if enum_field_refs else 0, actual=len(schema.get('enums', {})))

    # hashes
    hashes = {str((pdir / n).resolve()): sha(pdir / n) for n in ['protocol_final.proto', 'protocol_final.tsv', 'protocol_schema.json']}
    hash_check = {'ok': True, 'hashes': hashes}
    if not a.no_hash_check and pathlib.Path(a.input_manifest).exists():
        im = json.loads(pathlib.Path(a.input_manifest).read_text(encoding='utf-8'))
        exp = im.get('generatedProtocolHashes', {})
        for rel, hv in exp.items():
            fn = pathlib.Path(rel).name; cur = hashes.get(str((pdir / fn).resolve()))
            if cur != hv:
                hash_check['ok'] = False; issue('inputHashes', 'current protocol file hash differs from frozen input_manifest generatedProtocolHashes', None, rel, expected=hv, actual=cur)
    checks = {
        'coverage': coverage, 'msgIdTypeMapping': mapping, 'fieldNumbers': field_numbers, 'fieldTypes': field_types,
        'fieldStructures': field_structures, 'fieldNames': field_names, 'unresolved': unresolved,
        'emptyPlaceholders': placeholders, 'namespacedTypes': namespaced, 'enums': enums_check,
        'protoDeclarations': proto_check, 'inputHashes': hash_check,
    }
    # remove duplicate issue spam: field type/name share check but all entries retained
    passed = all(c['ok'] for c in checks.values()) and len(issues) == 0
    report = {'schema': 'proto_gate_3_8_1.v1', 'generatedAt': datetime.datetime.now().isoformat(timespec='seconds'),
              'protocolDir': str(pdir.resolve()), 'manifest': str(pathlib.Path(a.manifest).resolve()),
              'passed': passed, 'issueCount': len(issues), 'summary': {
                  'clientMsgIds': len(client_ids), 'tsvMsgIds': len(tsv_rows), 'schemaMsgIds': len(schema_messages),
                  'clientMessageTypes': len(client_fields), 'protoMessageDeclarations': len(proto_msgs),
                  'schemaTypes': len(schema_types), 'comparedFields': compared_fields,
                  'unresolvedFields': len(unres_manifest), 'emptyClientTypes': len(actual_empty),
                  'unexplainedPlaceholderTypes': len(unexplained), 'clientNamespacedMsgIds': len(ns_ids),
                  'clientEnums': len(client_enums), 'clientEnumValues': sum(len(v) for v in client_enums.values()),
                  'schemaEnums': len(schema.get('enums', {})),
                  'issueCount': len(issues)},
              'checks': checks, 'issues': issues}
    out = pathlib.Path(a.out); out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps({'passed': passed, 'issueCount': len(issues), 'summary': report['summary']}, ensure_ascii=False, indent=2))
    return 0 if passed else 1
if __name__ == '__main__':
    sys.exit(main())
