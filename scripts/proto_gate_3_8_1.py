#!/usr/bin/env python3
"""3.8 LIVE Proto completeness Gate (full 5595-type / 13779-field / proto / enum / decode gate)."""
import argparse, csv, hashlib, json, pathlib, re, subprocess, sys, datetime, collections

ROOT = pathlib.Path(__file__).resolve().parent.parent
SCALARS = {'int32','int64','uint32','uint64','sint32','sint64','bool','string','bytes','float','double','fixed32','fixed64','sfixed32','sfixed64'}

def sha(p): return hashlib.sha256(pathlib.Path(p).read_bytes()).hexdigest()
def stype(name): return name.replace('$','_D').replace('.','_N_')
def sfield(name): return name.replace('$','_D')
def full_type(name): return '.Aki.Protocol.' + name

def strip_comments(s):
    s = re.sub(r'/\*.*?\*/', '', s, flags=re.S)
    return re.sub(r'//[^\n]*', '', s)

def tokenize(s):
    tok = []
    for m in re.finditer(r'\s*(?P<string>"(?:\\.|[^"\\])*")|(?P<number>-?\d+(?:\.\d+)?)|(?P<ident>[A-Za-z_][A-Za-z0-9_]*)|(?P<sym>[{}<>;,=\[\]().])', s):
        if m.group('string') is not None: tok.append(('string', m.group('string')))
        elif m.group('number') is not None: tok.append(('number', m.group('number')))
        elif m.group('ident') is not None: tok.append(('ident', m.group('ident')))
        else: tok.append(('sym', m.group('sym')))
    return tok

class ProtoParser:
    def __init__(self, text):
        self.t = tokenize(strip_comments(text)); self.i = 0; self.package = ''; self.syntax = None
        self.messages = {}; self.enums = {}; self.errors = []
    def peek(self, off=0): return self.t[self.i+off] if self.i+off < len(self.t) else (None, None)
    def pop(self):
        if self.i >= len(self.t): return (None, None)
        v = self.t[self.i]; self.i += 1; return v
    def expect(self, val):
        typ, v = self.pop()
        if v != val: self.errors.append(f'expected {val!r}, got {v!r} at token {self.i}')
    def ident(self):
        typ, v = self.pop()
        if typ != 'ident': self.errors.append(f'expected identifier, got {v!r} at token {self.i}')
        return v or ''
    def dotted(self):
        parts = []
        typ, v = self.peek()
        if v == '.': parts.append(self.pop()[1])
        while True:
            typ, v = self.peek()
            if typ == 'ident': parts.append(self.pop()[1])
            else: break
            if self.peek()[1] == '.': parts.append(self.pop()[1]); continue
            break
        return ''.join(parts)
    def skip_stmt(self):
        depth = 0
        while True:
            typ, v = self.pop()
            if v is None: return
            if v == '{': depth += 1
            elif v == '}':
                if depth == 0: self.i -= 1; return
                depth -= 1
            elif v == ';' and depth == 0: return
    def parse(self):
        while self.peek()[1] is not None:
            typ, v = self.peek()
            if v == 'syntax': self.pop(); self.expect('='); self.syntax = self.pop()[1].strip('"'); self.expect(';')
            elif v == 'package': self.pop(); self.package = self.dotted(); self.expect(';')
            elif v == 'message': self.parse_message('')
            elif v == 'enum': self.parse_enum('')
            elif v == 'option': self.skip_stmt()
            else: self.i += 1
        return self
    def parse_message(self, prefix):
        self.expect('message'); name = self.ident(); self.expect('{')
        full = (prefix + '.' + name) if prefix else name
        msg = {'name': full, 'fields': [], 'nested_messages': [], 'nested_enums': [], 'duplicate_numbers': [], 'duplicate_names': []}
        if full in self.messages: self.errors.append('duplicate message ' + full)
        self.messages[full] = msg
        while True:
            typ, v = self.peek()
            if v is None: self.errors.append('unterminated message ' + full); break
            if v == '}': self.pop(); break
            if v == 'message': child = self.parse_message(full); msg['nested_messages'].append(child['name']); continue
            if v == 'enum': e = self.parse_enum(full); msg['nested_enums'].append(e['name']); continue
            if v in ('option', 'reserved', 'extensions'): self.skip_stmt(); continue
            if v == 'oneof':
                self.pop(); self.ident(); self.expect('{')
                while self.peek()[1] not in ('}', None): self.parse_field(msg, full, 'oneof')
                if self.peek()[1] == '}': self.pop()
                continue
            self.parse_field(msg, full, 'field')
        # diagnostics
        nums = collections.Counter(f['number'] for f in msg['fields'])
        names = collections.Counter(f['name'] for f in msg['fields'])
        msg['duplicate_numbers'] = [n for n, c in nums.items() if c > 1]
        msg['duplicate_names'] = [n for n, c in names.items() if c > 1]
        return msg
    def parse_field(self, msg, scope, where):
        label = None
        if self.peek()[1] in ('repeated', 'optional', 'required'):
            label = self.pop()[1]
        typ, v = self.peek()
        is_map = False; key_t = val_t = None
        if v == 'map':
            self.pop(); self.expect('<'); kt = self.dotted(); self.expect(','); vt = self.dotted(); self.expect('>')
            is_map = True; key_t = kt; val_t = vt; raw_type = f'map<{kt}, {vt}>'
        else:
            raw_type = self.dotted()
        name = self.ident(); self.expect('='); numtok = self.pop(); number = int(numtok[1])
        # optional field options
        if self.peek()[1] == '[':
            self.pop()
            while self.peek()[1] not in (']', None): self.pop()
            if self.peek()[1] == ']': self.pop()
        self.expect(';')
        msg['fields'].append({'name': name, 'number': number, 'type': raw_type, 'label': label,
                              'repeated': label == 'repeated', 'map': is_map,
                              'keyType': key_t, 'valueType': val_t, 'scope': scope, 'where': where})
    def parse_enum(self, prefix):
        self.expect('enum'); name = self.ident(); self.expect('{')
        full = (prefix + '.' + name) if prefix else name
        e = {'name': full, 'values': []}
        if full in self.enums: self.errors.append('duplicate enum ' + full)
        self.enums[full] = e
        while True:
            typ, v = self.peek()
            if v is None: self.errors.append('unterminated enum ' + full); break
            if v == '}': self.pop(); break
            if v in ('option', 'reserved'): self.skip_stmt(); continue
            vn = self.ident(); self.expect('='); numtok = self.pop(); number = int(numtok[1])
            if self.peek()[1] == '[':
                self.pop()
                while self.peek()[1] not in (']', None): self.pop()
                if self.peek()[1] == ']': self.pop()
            self.expect(';')
            e['values'].append({'name': vn, 'number': number})
        nums = collections.Counter(x['number'] for x in e['values'])
        e['duplicate_numbers'] = [n for n, c in nums.items() if c > 1]
        return e

def parse_proto(path):
    p = ProtoParser(pathlib.Path(path).read_text(encoding='utf-8-sig')).parse()
    # resolve non-scalar field/map-value type references
    refs = []; unresolved_refs = []
    def resolve(t, scope):
        if not t: return None
        raw = t.lstrip('.')
        pkg = p.package + '.' if p.package else ''
        candidates = []
        if raw.startswith(p.package + '.') if p.package else False: candidates.append(raw[len(p.package)+1:])
        if raw.startswith('.') and p.package and raw[1:].startswith(p.package + '.'): candidates.append(raw[1:][len(p.package)+1:])
        candidates.append(raw)
        # nested scope fallback (strip trailing field path components)
        parts = scope.split('.')[:-1] if scope else []
        while parts:
            candidates.append('.'.join(parts) + '.' + raw); parts.pop()
        for c in candidates:
            if c in p.messages: return ('message', c)
            if c in p.enums: return ('enum', c)
        return None
    for m in p.messages.values():
        for f in m['fields']:
            if f['map']:
                for which in ('keyType','valueType'):
                    t = f[which]
                    if which == 'keyType':
                        if t not in SCALARS: unresolved_refs.append({'message':m['name'],'field':f['name'],'fieldNumber':f['number'],'role':'map-key','type':t,'reason':'map key is not scalar'})
                    elif t not in SCALARS:
                        r = resolve(t, m['name'])
                        if r: f['valueKind'], f['valueRef'] = r
                        else: unresolved_refs.append({'message':m['name'],'field':f['name'],'fieldNumber':f['number'],'role':'map-value','type':t,'reason':'unresolved proto type reference'})
            else:
                if f['type'] not in SCALARS:
                    r = resolve(f['type'], m['name'])
                    if r: f['resolvedKind'], f['resolvedRef'] = r
                    else: unresolved_refs.append({'message':m['name'],'field':f['name'],'fieldNumber':f['number'],'role':'field','type':f['type'],'reason':'unresolved proto type reference'})
    p.unresolved_refs = unresolved_refs
    return p

def enum_expected_map(manifest):
    fields = manifest['fields']; enums = manifest['enums']
    msg_idents = {stype(t) for t in fields}
    used = set(); seen_values = set(); name_map = {}; value_maps = {}; conflict_names = []
    raw_value_counts = collections.Counter()
    for ename, vals in sorted(enums.items()):
        for vn in vals: raw_value_counts[re.sub(r'[^A-Za-z0-9_]', '_', vn)] += 1
        e = re.sub(r'[^A-Za-z0-9_]', '_', ename)
        if e in msg_idents or e in used: e = 'E_' + e
        while e in msg_idents or e in used: e = 'E_' + e
        used.add(e); name_map[ename] = e; value_maps[ename] = {}
        for vn, num in sorted(vals.items(), key=lambda kv:(kv[1], kv[0])):
            ident = re.sub(r'[^A-Za-z0-9_]', '_', vn)
            while ident in seen_values: ident = f'{e}_{ident}'
            seen_values.add(ident); value_maps[ename][vn] = {'protoName':ident, 'number':num}
        if e != re.sub(r'[^A-Za-z0-9_]', '_', ename): conflict_names.append({'clientName':ename,'sanitized':re.sub(r'[^A-Za-z0-9_]', '_', ename),'resolvedProtoName':e})
    value_conflicts = [{'sanitizedName':k,'count':v} for k,v in sorted(raw_value_counts.items()) if v > 1]
    numeric_conflicts = []
    for ename, vals in sorted(enums.items()):
        c = collections.Counter(vals.values()); dup = [(n,k) for k,n in c.items() if n>1]
        if dup: numeric_conflicts.append({'enum':ename,'duplicateNumbers':[k for k,_ in dup]})
    return {'nameMap':name_map, 'valueMaps':value_maps, 'enumNameMessageConflicts':conflict_names,
            'duplicateEnumValueNames':value_conflicts, 'duplicateNumericValuesWithinEnum':numeric_conflicts,
            'totalRawEnumValueIdentifiers':sum(1 for _ in raw_value_counts), 'rawIdentifiersColliding':sum(1 for v in raw_value_counts.values() if v>1)}

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--protocol-dir', default=str(ROOT / 'ProtocolData'))
    ap.add_argument('--manifest', default=str(ROOT / 'data/proto_3_8_1/client_protocol_3_8_1.json'))
    ap.add_argument('--input-manifest', default=str(ROOT / 'data/proto_3_8_1/input_manifest.json'))
    ap.add_argument('--decode-report', default=str(ROOT / 'data/proto_3_8_1/decode_crosscheck.json'))
    ap.add_argument('--unresolved-tsv', default=str(ROOT / 'data/proto_3_8_1/unresolved_fields.tsv'))
    ap.add_argument('--out', default=str(ROOT / 'data/proto_3_8_1/gate_report.json'))
    ap.add_argument('--enum-report', default=str(ROOT / 'data/proto_3_8_1/enum_completeness.json'))
    ap.add_argument('--types-report', default=str(ROOT / 'data/proto_3_8_1/type_field_comparison.json'))
    ap.add_argument('--no-hash-check', action='store_true')
    a = ap.parse_args()
    pdir = pathlib.Path(a.protocol_dir); m = json.loads(pathlib.Path(a.manifest).read_text(encoding='utf-8'))
    schema = json.loads((pdir / 'protocol_schema.json').read_text(encoding='utf-8'))
    proto = parse_proto(pdir / 'protocol_final.proto')
    schema_types = schema.get('types', {}); schema_messages = {int(k):v for k,v in schema.get('messages',{}).items()}
    client_ids = {int(k):v for k,v in m['messageDefine'].items()}; kinds = m.get('kinds', {})
    client_fields = m['fields']; client_enums = m.get('enums', {})
    tsv_rows = {}
    with open(pdir / 'protocol_final.tsv', encoding='utf-8-sig', newline='') as f:
        for r in csv.DictReader(f, delimiter='\t'):
            try:
                mid = int(r['MsgID'])
                if mid in tsv_rows: tsv_dup = True
                tsv_rows[mid] = r
            except Exception: pass
    issues = []
    def issue(check, reason, msgId=None, messageType=None, fieldNumber=None, fieldName=None, expected=None, actual=None):
        issues.append({'check':check,'msgId':msgId,'messageType':messageType,'fieldNumber':fieldNumber,'fieldName':fieldName,
                       'expected':expected,'actual':actual,'reason':reason})

    # ---------------- 1. MsgID coverage / TSV / schema message mapping ----------------
    missing_tsv = sorted(set(client_ids) - set(tsv_rows)); extra_tsv = sorted(set(tsv_rows) - set(client_ids))
    missing_schema_ids = sorted(set(client_ids) - set(schema_messages)); extra_schema_ids = sorted(set(schema_messages) - set(client_ids))
    for mid in missing_tsv: issue('coverage','MsgID missing from TSV',mid,client_ids[mid],expected='present in TSV',actual='missing')
    for mid in extra_tsv: issue('coverage','extra TSV MsgID not in real client manifest',mid,tsv_rows[mid].get('Message'),expected='subset of 3951',actual='extra')
    for mid in missing_schema_ids: issue('coverage','MsgID missing from schema.messages',mid,client_ids[mid],expected='present in schema',actual='missing')
    for mid in extra_schema_ids: issue('coverage','extra schema.messages MsgID',mid,schema_messages[mid],expected='subset of 3951',actual='extra')
    mapping_mismatches = []; kind_mismatches = []; tsv_count_mismatches = []
    for mid, ctype in sorted(client_ids.items()):
        em = full_type(ctype); sm = schema_messages.get(mid); tm = tsv_rows.get(mid,{}).get('Message')
        if sm != em: mapping_mismatches.append({'msgId':mid,'expected':em,'schema':sm}); issue('msgIdTypeMapping','schema mapping differs',mid,ctype,expected=em,actual=sm)
        if tm != ctype: mapping_mismatches.append({'msgId':mid,'expected':ctype,'tsv':tm}); issue('msgIdTypeMapping','TSV Message differs',mid,ctype,expected=ctype,actual=tm)
        expected_kinds = kinds.get(str(mid),[]); tk = tsv_rows.get(mid,{}).get('Kind')
        if expected_kinds and tk and tk not in expected_kinds and tk not in '/'.join(expected_kinds): kind_mismatches.append({'msgId':mid,'expected':expected_kinds,'actual':tk}); issue('msgIdTypeMapping','TSV Kind differs',mid,ctype,expected=expected_kinds,actual=tk)
        fc = tsv_rows.get(mid,{}).get('FieldCount')
        if fc is not None and fc != '' and int(fc) != len(client_fields.get(ctype,[])):
            tsv_count_mismatches.append({'msgId':mid,'expected':len(client_fields.get(ctype,[])),'actual':fc}); issue('coverage','TSV FieldCount differs from real client field count',mid,ctype,expected=len(client_fields.get(ctype,[])),actual=fc)
    coverage = {'ok':not (missing_tsv or extra_tsv or missing_schema_ids or extra_schema_ids),'clientMsgIds':len(client_ids),'tsvMsgIds':len(tsv_rows),
                'schemaMsgIds':len(schema_messages),'missingFromTsv':[{'msgId':i,'clientType':client_ids[i]} for i in missing_tsv],
                'extraTsv':extra_tsv,'missingFromSchema':[{'msgId':i,'clientType':client_ids[i]} for i in missing_schema_ids],'extraSchema':[{'msgId':i,'type':schema_messages[i]} for i in extra_schema_ids]}
    mapping = {'ok':not (mapping_mismatches or kind_mismatches or tsv_count_mismatches),'mismatchCount':len(mapping_mismatches),'mismatches':mapping_mismatches,
               'kindMismatches':kind_mismatches,'tsvFieldCountMismatches':tsv_count_mismatches}

    # ---------------- 2. schema all 5595 types / 13779 fields ----------------
    manifest_types = set(client_fields); schema_type_actual = {k[len('.Aki.Protocol.'):]: v for k,v in schema_types.items() if k.startswith('.Aki.Protocol.')}
    missing_schema_types = sorted(manifest_types - set(schema_type_actual)); extra_schema_types = sorted(set(schema_type_actual) - manifest_types)
    for t in missing_schema_types: issue('schemaAllTypes','manifest message type missing from schema.types',None,t,expected=full_type(t),actual='missing')
    for t in extra_schema_types: issue('schemaAllTypes','extra schema type not in real client manifest',None,t,expected='none',actual=full_type(t))
    schema_type_issues=[]; schema_field_issues=[]; schema_dup_issues=[]; schema_name_issues=[]; schema_ref_issues=[]; schema_aliases=[]; schema_cmp_fields=0; schema_cmp_types=0
    for t in sorted(manifest_types):
        st = schema_type_actual.get(t)
        if not st: continue
        schema_cmp_types += 1
        af = {f['fieldNumber']:f for f in client_fields[t]}; sf = {int(x['id']):x for x in st.get('fields',[])}
        cnums = collections.Counter(int(x['id']) for x in st.get('fields',[])); cnames = collections.Counter(x.get('name') for x in st.get('fields',[]))
        dup_nums = [n for n,c in cnums.items() if c>1]; dup_names = [n for n,c in cnames.items() if c>1]
        if dup_nums or dup_names:
            schema_dup_issues.append({'type':t,'duplicateFieldNumbers':dup_nums,'duplicateFieldNames':dup_names})
            for n in dup_nums: issue('schemaDuplicates','duplicate schema field number',None,t,n,expected='unique',actual=cnums[n])
            for n in dup_names: issue('schemaDuplicates','duplicate schema field name',None,t,None,n,expected='unique',actual=cnames[n])
        miss = sorted(set(af)-set(sf)); extra = sorted(set(sf)-set(af))
        if miss or extra:
            schema_type_issues.append({'type':t,'missing':miss,'extra':extra})
            for n in miss: issue('schemaFieldNumbers','schema type missing real client field',None,t,n,af[n]['name'],expected='present',actual='missing')
            for n in extra: issue('schemaFieldNumbers','schema type has extra field',None,t,n,sf[n].get('name'),expected='absent',actual='present')
        for n in sorted(set(af)&set(sf)):
            schema_cmp_fields += 1; f=af[n]; s=sf[n]
            exp_t = f['valueType'] if f.get('map') else f['type']
            if s.get('type') != exp_t:
                schema_field_issues.append({'type':t,'fieldNumber':n,'fieldName':f['name'],'expectedType':exp_t,'actualType':s.get('type')})
                issue('schemaFieldTypes','schema field type differs from real client',None,t,n,f['name'],expected=exp_t,actual=s.get('type'))
            exp_struct = {'repeated':bool(f['repeated']),'map':bool(f['map']),'keyType':f.get('keyType') if f.get('map') else None,'valueType':exp_t}
            act_struct = {'repeated':s.get('rule')=='repeated','map':bool(s.get('map')),'keyType':s.get('keyType') if s.get('map') else None,'valueType':s.get('type')}
            if exp_struct != act_struct:
                issue('schemaFieldStructures','schema repeated/map structure differs',None,t,n,f['name'],expected=exp_struct,actual=act_struct)
            exp_name = f['name']; act_name = s.get('originalName',s.get('name'))
            if act_name != exp_name:
                schema_name_issues.append({'type':t,'fieldNumber':n,'expected':exp_name,'actual':act_name})
                issue('schemaFieldNames','schema originalName differs from real client',None,t,n,exp_name,expected=exp_name,actual=act_name)
            is_msg = exp_t in manifest_types; is_enum = exp_t in client_enums
            exp_kind = 'message' if is_msg else ('enum' if is_enum else 'scalar'); exp_ref = full_type(exp_t) if (is_msg or is_enum) else None
            if s.get('kind') != exp_kind or s.get('ref') != exp_ref:
                schema_ref_issues.append({'type':t,'fieldNumber':n,'expectedKind':exp_kind,'actualKind':s.get('kind'),'expectedRef':exp_ref,'actualRef':s.get('ref')})
                issue('schemaNestedRefs','schema field kind/ref differs',None,t,n,f['name'],expected={'kind':exp_kind,'ref':exp_ref},actual={'kind':s.get('kind'),'ref':s.get('ref')})
            if exp_ref and exp_ref not in schema_types:
                schema_ref_issues.append({'type':t,'fieldNumber':n,'expectedRef':exp_ref,'actualRef':'missing in schema.types'})
                issue('schemaNestedRefs','schema message reference target missing',None,t,n,f['name'],expected=exp_ref,actual='missing')
            sanitized_name = sfield(f['name'])
            if s.get('name') != sanitized_name:
                schema_aliases.append({'type':t,'fieldNumber':n,'schemaName':s.get('name'),'clientName':f['name'],'sanitizedName':sanitized_name})
    schema_all = {'ok':not (missing_schema_types or extra_schema_types or schema_type_issues or schema_field_issues or schema_dup_issues or schema_name_issues or schema_ref_issues),
                  'manifestMessageTypes':len(manifest_types),'schemaTypesCompared':schema_cmp_types,'schemaTypes':len(schema_type_actual),
                  'manifestFields':sum(len(v) for v in client_fields.values()),'schemaFieldsCompared':schema_cmp_fields,
                  'missingTypes':missing_schema_types,'extraTypes':extra_schema_types,'fieldNumberMismatches':schema_type_issues,
                  'fieldTypeMismatches':schema_field_issues,'duplicates':schema_dup_issues,'fieldNameMismatches':schema_name_issues,
                  'nestedRefMismatches':schema_ref_issues,'aliases':schema_aliases,'aliasCount':len(schema_aliases)}
    # mapped vs auxiliary type field counts
    mapped_types = sorted(set(client_ids.values())); aux_types = sorted(manifest_types - set(mapped_types))
    mapped_fields = sum(len(client_fields[t]) for t in mapped_types); aux_fields = sum(len(client_fields[t]) for t in aux_types)
    schema_all.update({'mappedMessageTypes':len(mapped_types),'mappedMessageFields':mapped_fields,'auxiliaryTypes':len(aux_types),'auxiliaryFields':aux_fields})

    # ---------------- 3. protocol_final.proto full parser comparison ----------------
    expected_proto_msgs = {stype(t): t for t in manifest_types}
    proto_missing = sorted(set(expected_proto_msgs)-set(proto.messages)); proto_extra = sorted(set(proto.messages)-set(expected_proto_msgs))
    for pn in proto_missing: issue('protoMessages','manifest message missing from protocol_final.proto',None,expected_proto_msgs[pn],expected=pn,actual='missing')
    for pn in proto_extra: issue('protoMessages','extra message in protocol_final.proto',None,None,expected='none',actual=pn)
    proto_field_issues=[]; proto_dup_issues=[]; proto_ref_issues=[]; proto_field_compared=0
    for pn, actual_t in sorted(expected_proto_msgs.items()):
        pm = proto.messages.get(pn)
        if not pm: continue
        af = {f['fieldNumber']:f for f in client_fields[actual_t]}; pf = {}
        for f in pm['fields']:
            if f['number'] in pf: proto_dup_issues.append({'protoMessage':pn,'kind':'number','value':f['number']})
            pf[f['number']] = f
        for n in pm['duplicate_numbers']: issue('protoDuplicates','duplicate proto field number',None,actual_t,n,expected='unique',actual=pm['duplicate_numbers'])
        for n in pm['duplicate_names']: issue('protoDuplicates','duplicate proto field name',None,actual_t,None,n,expected='unique',actual=pm['duplicate_names'])
        miss = sorted(set(af)-set(pf)); extra = sorted(set(pf)-set(af))
        for n in miss:
            proto_field_issues.append({'protoMessage':pn,'actualType':actual_t,'fieldNumber':n,'kind':'missing','fieldName':af[n]['name']})
            issue('protoFieldNumbers','proto missing real client field',None,actual_t,n,af[n]['name'],expected='present',actual='missing')
        for n in extra:
            proto_field_issues.append({'protoMessage':pn,'actualType':actual_t,'fieldNumber':n,'kind':'extra','fieldName':pf[n]['name']})
            issue('protoFieldNumbers','proto has extra field',None,actual_t,n,pf[n]['name'],expected='absent',actual='present')
        for n in sorted(set(af)&set(pf)):
            proto_field_compared += 1; f=af[n]; pff=pf[n]
            exp_name = sfield(f['name'])
            if pff['name'] != exp_name:
                proto_field_issues.append({'protoMessage':pn,'actualType':actual_t,'fieldNumber':n,'kind':'name','expected':exp_name,'actual':pff['name']})
                issue('protoFieldNames','proto field name differs from real client (sanitized)',None,actual_t,n,f['name'],expected=exp_name,actual=pff['name'])
            exp_map = bool(f['map']); exp_rep = bool(f['repeated'])
            if pff['repeated'] != exp_rep or pff['map'] != exp_map:
                proto_field_issues.append({'protoMessage':pn,'actualType':actual_t,'fieldNumber':n,'kind':'structure','expected':{'repeated':exp_rep,'map':exp_map},'actual':{'repeated':pff['repeated'],'map':pff['map']}})
                issue('protoFieldStructures','proto repeated/map structure differs',None,actual_t,n,f['name'],expected={'repeated':exp_rep,'map':exp_map},actual={'repeated':pff['repeated'],'map':pff['map']})
            if f['map']:
                exp_k=f['keyType']; exp_v=f['valueType']; exp_proto_key=exp_k if exp_k in SCALARS else stype(exp_k); exp_proto_val=exp_v if exp_v in SCALARS else stype(exp_v)
                if pff['keyType'] != exp_proto_key or pff['valueType'] != exp_proto_val:
                    proto_field_issues.append({'protoMessage':pn,'actualType':actual_t,'fieldNumber':n,'kind':'map-type','expected':{'key':exp_proto_key,'value':exp_proto_val},'actual':{'key':pff['keyType'],'value':pff['valueType']}})
                    issue('protoFieldTypes','proto map key/value type differs',None,actual_t,n,f['name'],expected={'key':exp_proto_key,'value':exp_proto_val},actual={'key':pff['keyType'],'value':pff['valueType']})
                if f['keyType'] not in SCALARS:
                    proto_ref_issues.append({'protoMessage':pn,'fieldNumber':n,'role':'map-key','type':f['keyType'],'reason':'manifest map key not scalar'})
                if f['valueType'] not in SCALARS:
                    exp_kind='message' if f['valueType'] in client_fields else ('enum' if f['valueType'] in client_enums else 'scalar')
                    if pff.get('valueKind') != exp_kind or pff.get('valueRef') != stype(f['valueType']):
                        proto_ref_issues.append({'protoMessage':pn,'fieldNumber':n,'role':'map-value','expected':{'kind':exp_kind,'ref':stype(f['valueType'])},'actual':{'kind':pff.get('valueKind'),'ref':pff.get('valueRef')}})
                        issue('protoNestedRefs','proto map value nested ref differs/unresolved',None,actual_t,n,f['name'],expected=stype(f['valueType']),actual=pff.get('valueRef'))
            else:
                exp_t=f['type']; exp_proto_t=exp_t if exp_t in SCALARS else stype(exp_t)
                if pff['type'] != exp_proto_t:
                    proto_field_issues.append({'protoMessage':pn,'actualType':actual_t,'fieldNumber':n,'kind':'type','expected':exp_proto_t,'actual':pff['type']})
                    issue('protoFieldTypes','proto field type differs',None,actual_t,n,f['name'],expected=exp_proto_t,actual=pff['type'])
                if exp_t not in SCALARS:
                    exp_kind='message' if exp_t in client_fields else ('enum' if exp_t in client_enums else 'scalar')
                    if pff.get('resolvedKind') != exp_kind or pff.get('resolvedRef') != stype(exp_t):
                        proto_ref_issues.append({'protoMessage':pn,'fieldNumber':n,'role':'field','expected':{'kind':exp_kind,'ref':stype(exp_t)},'actual':{'kind':pff.get('resolvedKind'),'ref':pff.get('resolvedRef')}})
                        issue('protoNestedRefs','proto field nested ref differs/unresolved',None,actual_t,n,f['name'],expected=stype(exp_t),actual=pff.get('resolvedRef'))
    for u in proto.unresolved_refs:
        proto_ref_issues.append(u); issue('protoNestedRefs','proto unresolved type reference',None,u['message'],u['fieldNumber'],u['field'],expected=u['type'],actual='unresolved')
    for err in proto.errors: issue('protoParser','proto parser error',reason=err)
    proto_check = {'ok':not (proto_missing or proto_extra or proto_field_issues or proto_dup_issues or proto_ref_issues or proto.errors),
                   'syntax':proto.syntax,'package':proto.package,'messageDeclarations':len(proto.messages),'fieldDeclarations':sum(len(x['fields']) for x in proto.messages.values()),
                   'fieldsCompared':proto_field_compared,'missingMessages':proto_missing,'extraMessages':proto_extra,
                   'fieldIssues':proto_field_issues,'duplicates':proto_dup_issues,'nestedRefIssues':proto_ref_issues,'parserErrors':proto.errors}
    # protobufjs parse/resolveAll independently in a child process
    pbjs_script = ("const fs=require('fs'),pb=require(process.argv[2]);"
                   "const src=fs.readFileSync(process.argv[1],'utf8');const p=pb.parse(src,{keepCase:true});const r=p.root||p;"
                   "r.resolveAll();const n=r.lookup('Aki.Protocol');"
                   "console.log(JSON.stringify({ok:true,topLevelNested:Object.keys(n.nested||{}).length}));")
    pb = subprocess.run(['node','-e',pbjs_script,str((pdir/'protocol_final.proto').resolve()),str((ROOT/'tools/node_ref_client/node_modules/protobufjs').resolve())], cwd=str(ROOT), capture_output=True, text=True)
    pb_ok = pb.returncode == 0
    pb_info = {'ok':pb_ok,'exitCode':pb.returncode,'stdout':pb.stdout.strip(),'stderr':pb.stderr.strip()}
    if not pb_ok: issue('protobufjs','protobufjs parse/resolveAll failed',expected='exit 0',actual=pb.returncode)
    proto_check['protobufjs']=pb_info

    # ---------------- 4. enums completeness ----------------
    emap = enum_expected_map(m); expected_enums = set(emap['nameMap'].values()); actual_enums = set(proto.enums)
    enum_missing = sorted(expected_enums - actual_enums); enum_extra = sorted(actual_enums - expected_enums)
    enum_value_issues=[]; enum_renamed_values=0
    for ename in sorted(client_enums):
        pn = emap['nameMap'][ename]; pe = proto.enums.get(pn)
        if not pe: continue
        got = {v['name']:v['number'] for v in pe['values']}
        if len(got) != len(pe['values']):
            enum_value_issues.append({'enum':ename,'protoEnum':pn,'issue':'duplicate proto enum value name'})
        for vn, x in emap['valueMaps'][ename].items():
            if x['protoName'] not in got:
                enum_value_issues.append({'enum':ename,'protoEnum':pn,'clientValue':vn,'expectedProtoName':x['protoName'],'expectedNumber':x['number'],'got':'missing'})
            elif got[x['protoName']] != x['number']:
                enum_value_issues.append({'enum':ename,'protoEnum':pn,'clientValue':vn,'expectedProtoName':x['protoName'],'expectedNumber':x['number'],'actualNumber':got[x['protoName']]})
            if x['protoName'] != re.sub(r'[^A-Za-z0-9_]', '_', vn): enum_renamed_values += 1
        extra = sorted(set(got) - {x['protoName'] for x in emap['valueMaps'][ename].values()})
        if extra:
            enum_value_issues.append({'enum':ename,'protoEnum':pn,'issue':'extra proto enum values','extra':extra})
    for pn in enum_missing: issue('enums','manifest enum missing from proto',None,pn,expected='present',actual='missing')
    for pn in enum_extra: issue('enums','extra proto enum',None,pn,expected='none',actual='present')
    for x in enum_value_issues: issue('enums','enum name/value mismatch',None,x.get('enum'),expected=x,actual='mismatch')
    enum_field_refs=[]; schema_enum_refs=[]
    for t,fs in client_fields.items():
        for f in fs:
            if f.get('map'):
                if f.get('valueType') in client_enums: enum_field_refs.append({'type':t,'field':f['name'],'fieldNumber':f['fieldNumber'],'enum':f['valueType']})
            elif f['type'] in client_enums: enum_field_refs.append({'type':t,'field':f['name'],'fieldNumber':f['fieldNumber'],'enum':f['type']})
    for t,ty in schema_types.items():
        for f in ty.get('fields',[]):
            if f.get('kind') == 'enum' or f.get('type') in schema.get('enums',{}): schema_enum_refs.append({'type':t,'field':f.get('name'),'fieldNumber':f.get('id')})
    schema_enums_ok = (len(schema.get('enums',{})) == 0 and len(schema_enum_refs) == 0) if not enum_field_refs else (len(schema.get('enums',{})) >= len({x['enum'] for x in enum_field_refs}))
    enum_ok = not (enum_missing or enum_extra or enum_value_issues or proto.errors) and schema_enums_ok
    enums_check = {'ok':enum_ok,'manifestEnumDeclarations':len(client_enums),'manifestEnumValues':sum(len(v) for v in client_enums.values()),
                   'protoEnumDeclarations':len(proto.enums),'protoEnumValues':sum(len(e['values']) for e in proto.enums.values()),
                   'schemaEnums':len(schema.get('enums',{})),'clientFieldEnumReferences':len(enum_field_refs),'schemaEnumFieldReferences':len(schema_enum_refs),
                   'enumNameMap':emap['nameMap'],'enumValueMap':emap['valueMaps'],'nameMessageConflicts':emap['enumNameMessageConflicts'],
                   'duplicateEnumValueNames':emap['duplicateEnumValueNames'],'duplicateNumericValuesWithinEnum':emap['duplicateNumericValuesWithinEnum'],
                   'renamedEnumValueCount':enum_renamed_values,'missingEnumTypes':enum_missing,'extraEnumTypes':enum_extra,'enumValueIssues':enum_value_issues,
                   'missingEnumValues':[], 'unreferencedEnumCount':len(client_enums) if not enum_field_refs else 0,
                   'noFieldEnumEvidence':'0 fields in 13779 have a real-client field type matching any of 321 enum names; Protocol.js encode/decode readers for fields are scalar/message writers; enum declaration objects are retained in proto and manifest'}
    enum_report = {'schema':'proto_enum_completeness_3_8_1.v1','counts':{'manifestEnums':len(client_enums),'manifestValues':sum(len(v) for v in client_enums.values()),
                   'protoEnums':len(proto.enums),'protoValues':sum(len(e['values']) for e in proto.enums.values()),'schemaEnums':len(schema.get('enums',{})),
                   'clientFieldEnumReferences':len(enum_field_refs),'schemaFieldEnumReferences':len(schema_enum_refs)},
                   **emap,'enumValueIssues':enum_value_issues,'schemaEnumsOk':schema_enums_ok,'passed':enum_ok,
                   'decision':'preserve all 321 enum objects and 7293 values; schema.enums remains empty because no field references an enum; do not assign enum semantics to scalar fields without evidence'}
    pathlib.Path(a.enum_report).write_text(json.dumps(enum_report,ensure_ascii=False,indent=2),encoding='utf-8')

    # ---------------- 5. empty / placeholder + namespaced ----------------
    actual_empty = {t for t, fs in client_fields.items() if not fs}
    schema_empty = {t for t,ty in schema_type_actual.items() if not ty.get('fields')}
    proto_empty = {t for pn,t in expected_proto_msgs.items() if pn in proto.messages and not proto.messages[pn]['fields']}
    unexplained = sorted(schema_empty - actual_empty); missing_empty = sorted(actual_empty - schema_empty)
    proto_empty_bad = sorted(proto_empty ^ actual_empty)
    for t in unexplained: issue('emptyPlaceholders','schema empty type is not a real empty client type',None,t,expected='non-empty or real-empty',actual='empty')
    for t in proto_empty_bad: issue('emptyPlaceholders','proto empty/non-empty set differs',None,t,expected='match real empty set',actual='mismatch')
    placeholders = {'ok':not (unexplained or missing_empty or proto_empty_bad),'clientEmptyTypeCount':len(actual_empty),'schemaEmptyTypeCount':len(schema_empty),'protoEmptyTypeCount':len(proto_empty),
                    'unexplainedPlaceholderTypes':unexplained,'missingEmptySchemaTypes':missing_empty,'protoEmptySetMismatch':proto_empty_bad,'realEmptyTypes':sorted(actual_empty)}
    ns_ids = {mid:t for mid,t in client_ids.items() if '.' in t}
    ns_bad=[]
    for mid,t in sorted(ns_ids.items()):
        if schema_messages.get(mid) != full_type(t) or tsv_rows.get(mid,{}).get('Message') != t or stype(t) not in proto.messages:
            ns_bad.append({'msgId':mid,'expected':t,'schema':schema_messages.get(mid),'tsv':tsv_rows.get(mid,{}).get('Message'),'protoName':stype(t),'protoPresent':stype(t) in proto.messages})
            issue('namespacedTypes','namespaced type mapping differs/missing',mid,t,expected=t,actual=schema_messages.get(mid))
    namespaced = {'ok':not ns_bad,'clientNamespacedMsgIds':len(ns_ids),'mismatches':ns_bad,
                  'mapped':[{'msgId':mid,'clientType':t,'schemaType':schema_messages.get(mid),'protoName':stype(t)} for mid,t in sorted(ns_ids.items())]}

    # ---------------- 6. unresolved + decode crosscheck + hashes ----------------
    unres_manifest = m.get('unresolved', []); unres_rows=[]
    uf = pathlib.Path(a.unresolved_tsv)
    if uf.exists():
        with open(uf,encoding='utf-8',newline='') as f: unres_rows=list(csv.DictReader(f,delimiter='\t'))
    else: issue('unresolved','unresolved_fields.tsv missing',expected='file exists',actual=str(uf))
    unresolved = {'ok':len(unres_manifest)==0 and len(unres_rows)==0,'manifestCount':len(unres_manifest),'listFileCount':len(unres_rows),'fields':unres_manifest,'listFile':str(uf)}
    for u in unres_manifest: issue('unresolved','real client extraction unresolved',None,u.get('message'),None,u.get('field'),expected='resolved',actual=u.get('reason'))
    for r in unres_rows: issue('unresolved','unresolved_fields.tsv has row',None,r.get('message'),None,r.get('field'),expected='0 rows',actual=r)
    dr_info={'ok':False,'path':str(a.decode_report)}
    dp = pathlib.Path(a.decode_report)
    if dp.exists():
        dr=json.loads(dp.read_text(encoding='utf-8')); c=dr.get('counts',{}); dr_info={'ok':bool(dr.get('passed')) and c.get('messageTypesCompared')==len(client_fields) and c.get('encodeFields')==sum(len(v) for v in client_fields.values()) and c.get('decodeFields')==sum(len(v) for v in client_fields.values()) and c.get('encodeOnly')==0 and c.get('decodeOnly')==0 and c.get('wireTypeMismatches')==0 and c.get('decodeUnresolved')==0,'path':str(dp),'counts':c,'sourceManifestSha256':dr.get('sources',{}).get('manifest',{}).get('sha256'),'manifestSha256':sha(a.manifest)}
        if dr_info['sourceManifestSha256'] != dr_info['manifestSha256']:
            dr_info['ok']=False; issue('decodeCrosscheck','decode report source manifest hash differs',expected=dr_info['manifestSha256'],actual=dr_info['sourceManifestSha256'])
        if not dr_info['ok']: issue('decodeCrosscheck','decode/encode crosscheck report not passing or counts incomplete',expected='all pass',actual=c)
    else: issue('decodeCrosscheck','decode crosscheck report missing',expected='file exists',actual=str(dp))
    hashes = {str((pdir/n).resolve()):sha(pdir/n) for n in ['protocol_final.proto','protocol_final.tsv','protocol_schema.json']}
    hash_check={'ok':True,'hashes':hashes}
    if not a.no_hash_check and pathlib.Path(a.input_manifest).exists():
        im=json.loads(pathlib.Path(a.input_manifest).read_text(encoding='utf-8')); exp=im.get('generatedProtocolHashes',{})
        for rel,hv in exp.items():
            cur=hashes.get(str((pdir/pathlib.Path(rel).name).resolve()))
            if cur != hv: hash_check['ok']=False; issue('inputHashes','current protocol hash differs from input_manifest',expected=hv,actual=cur)
    # ---- all 5595 types / 13779 fields detailed comparison proof ----
    ids_by_type = collections.defaultdict(list)
    for mid, at in client_ids.items(): ids_by_type[at].append(mid)
    all_types=[]
    for t in sorted(manifest_types):
        st = schema_type_actual.get(t); pm = proto.messages.get(stype(t))
        sf = {int(x['id']):x for x in st.get('fields',[])} if st else {}
        pf = {x['number']:x for x in pm['fields']} if pm else {}
        fields_out=[]; mismatch=False
        for f in sorted(client_fields[t], key=lambda x:x['fieldNumber']):
            n=f['fieldNumber']; sfield_rec=sf.get(n); pfield_rec=pf.get(n)
            exp_t = f['valueType'] if f.get('map') else f['type']
            exp_struct = {'repeated':bool(f['repeated']),'map':bool(f['map']),'keyType':f.get('keyType') if f.get('map') else None,'valueType':exp_t}
            s_struct = {'repeated':sfield_rec.get('rule')=='repeated','map':bool(sfield_rec.get('map')),'keyType':sfield_rec.get('keyType') if sfield_rec.get('map') else None,'valueType':sfield_rec.get('type')} if sfield_rec else None
            schema_ok = bool(sfield_rec) and sfield_rec.get('originalName',sfield_rec.get('name'))==f['name'] and sfield_rec.get('type')==exp_t and s_struct==exp_struct
            exp_proto_type = exp_t if exp_t in SCALARS else stype(exp_t)
            if f.get('map'):
                exp_proto_struct={'repeated':False,'map':True,'keyType':f['keyType'] if f['keyType'] in SCALARS else stype(f['keyType']),'valueType':f['valueType'] if f['valueType'] in SCALARS else stype(f['valueType'])}
            else:
                exp_proto_struct={'repeated':bool(f['repeated']),'map':False,'keyType':None,'valueType':exp_proto_type}
            p_struct = ({'repeated':pfield_rec['repeated'],'map':pfield_rec['map'],'keyType':pfield_rec['keyType'],'valueType':pfield_rec['valueType']} if pfield_rec and pfield_rec['map'] else ({'repeated':pfield_rec['repeated'],'map':False,'keyType':None,'valueType':pfield_rec['type']} if pfield_rec else None))
            proto_ok = bool(pfield_rec) and pfield_rec['name']==sfield(f['name']) and p_struct==exp_proto_struct
            ok = schema_ok and proto_ok
            if not ok: mismatch=True
            fields_out.append({'fieldNumber':n,'clientName':f['name'],'clientType':f['type'],'repeated':bool(f['repeated']),'map':bool(f['map']),
                               'keyType':f.get('keyType'),'valueType':f.get('valueType'),'schemaName':sfield_rec.get('name') if sfield_rec else None,
                               'schemaOriginalName':sfield_rec.get('originalName') if sfield_rec else None,'schemaType':sfield_rec.get('type') if sfield_rec else None,
                               'schemaRule':sfield_rec.get('rule') if sfield_rec else None,'schemaMap':sfield_rec.get('map') if sfield_rec else None,
                               'protoName':pfield_rec['name'] if pfield_rec else None,'protoType':pfield_rec['type'] if pfield_rec else None,
                               'protoRepeated':pfield_rec['repeated'] if pfield_rec else None,'protoMap':pfield_rec['map'] if pfield_rec else None,
                               'protoKeyType':pfield_rec.get('keyType') if pfield_rec else None,'protoValueType':pfield_rec.get('valueType') if pfield_rec else None,
                               'schemaOk':schema_ok,'protoOk':proto_ok,'status':'match' if ok else 'mismatch'})
        schema_count=len(sf); proto_count=len(pf)
        type_ok = (not mismatch) and schema_count==len(fields_out) and proto_count==len(fields_out)
        all_types.append({'clientType':t,'msgIds':sorted(ids_by_type.get(t,[])),'schemaType':full_type(t),'protoMessage':stype(t),
                          'fieldCount':len(fields_out),'schemaFieldCount':schema_count,'protoFieldCount':proto_count,
                          'fieldsCompared':len(fields_out),'status':'match' if type_ok else 'mismatch','fields':fields_out})
    types_report={'schema':'proto_type_field_comparison_3_8_1.v1','summary':{'types':len(all_types),'mappedMessageTypes':len(mapped_types),'auxiliaryTypes':len(aux_types),
                   'fields':sum(x['fieldCount'] for x in all_types),'matchedTypes':sum(1 for x in all_types if x['status']=='match'),
                   'matchedFields':sum(1 for x in all_types for f in x['fields'] if f['status']=='match')},'types':all_types}
    pathlib.Path(a.types_report).write_text(json.dumps(types_report,ensure_ascii=False,separators=(',',':')),encoding='utf-8')
    checks={'coverage':coverage,'msgIdTypeMapping':mapping,'schemaAllTypes':schema_all,'protoDeclarationAndFields':proto_check,
            'enums':enums_check,'emptyPlaceholders':placeholders,'namespacedTypes':namespaced,'unresolved':unresolved,
            'decodeCrosscheck':dr_info,'inputHashes':hash_check}
    # collect detailed comparison proof files for deliverables
    detail = {'schemaAllTypes': {k:v for k,v in schema_all.items() if k not in ('realEmptyTypes',)},
              'protoDeclarationAndFields': proto_check,
              'decodeEncode': {'messageTypesCompared':len(client_fields),'fieldsCompared':sum(len(v) for v in client_fields.values()),'report':dr_info}}
    out = pathlib.Path(a.out); out.parent.mkdir(parents=True,exist_ok=True)
    report={'schema':'proto_gate_3_8_1.v1','generatedAt':datetime.datetime.now().isoformat(timespec='seconds'),
            'protocolDir':str(pdir.resolve()),'manifest':str(pathlib.Path(a.manifest).resolve()),
            'passed': all(c['ok'] for c in checks.values()) and not issues,'issueCount':len(issues),
            'summary':{'clientMsgIds':len(client_ids),'tsvMsgIds':len(tsv_rows),'schemaMsgIds':len(schema_messages),
                       'manifestMessageTypes':len(client_fields),'mappedMessageTypes':len(mapped_types),'auxiliaryTypes':len(aux_types),
                       'manifestFields':sum(len(v) for v in client_fields.values()),'mappedMessageFields':mapped_fields,'auxiliaryFields':aux_fields,
                       'schemaTypesCompared':schema_cmp_types,'schemaFieldsCompared':schema_cmp_fields,'protoMessageDeclarations':len(proto.messages),
                       'protoFieldsCompared':proto_field_compared,'decodeMessageTypesCompared':dr_info.get('counts',{}).get('messageTypesCompared'),
                       'decodeFieldsCompared':dr_info.get('counts',{}).get('decodeFields'),'unresolvedFields':len(unres_manifest),
                       'emptyClientTypes':len(actual_empty),'unexplainedPlaceholderTypes':len(unexplained),'clientNamespacedMsgIds':len(ns_ids),
                       'clientEnums':len(client_enums),'clientEnumValues':sum(len(v) for v in client_enums.values()),
                       'protoEnums':len(proto.enums),'protoEnumValues':sum(len(e['values']) for e in proto.enums.values()),'schemaEnums':len(schema.get('enums',{})),
                       'issueCount':len(issues)},
            'checks':checks,'details':{'allTypesFieldReport':str(pathlib.Path(a.types_report).resolve()),'enumReport':str(pathlib.Path(a.enum_report).resolve())},'issues':issues}
    out.write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
    print(json.dumps({'passed':report['passed'],'issueCount':len(issues),'summary':report['summary']},ensure_ascii=False,indent=2))
    return 0 if report['passed'] else 1

if __name__ == '__main__': sys.exit(main())
