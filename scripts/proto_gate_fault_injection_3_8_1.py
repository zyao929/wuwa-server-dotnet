#!/usr/bin/env python3
"""Six deterministic fault-injection tests for proto_gate_3_8_1.py; uses temp copies only."""
import argparse, copy, csv, json, pathlib, random, re, shutil, subprocess, sys, tempfile

ROOT = pathlib.Path(__file__).resolve().parent.parent

def sha(p): return __import__('hashlib').sha256(pathlib.Path(p).read_bytes()).hexdigest()

def run_gate(td, pdir, out):
    cmd = [sys.executable, str(ROOT/'scripts/proto_gate_3_8_1.py'), '--protocol-dir', str(pdir),
           '--manifest', str(ROOT/'data/proto_3_8_1/client_protocol_3_8_1.json'),
           '--input-manifest', str(ROOT/'data/proto_3_8_1/input_manifest.json'),
           '--decode-report', str(ROOT/'data/proto_3_8_1/decode_crosscheck.json'),
           '--unresolved-tsv', str(ROOT/'data/proto_3_8_1/unresolved_fields.tsv'),
           '--out', str(out), '--enum-report', str(td/'enum.json'), '--types-report', str(td/'types.json'), '--no-hash-check']
    p = subprocess.run(cmd, cwd=str(ROOT), capture_output=True, text=True, timeout=120)
    rep = json.loads(out.read_text(encoding='utf-8')) if out.exists() else None
    return p, rep

def main():
    ap = argparse.ArgumentParser(); ap.add_argument('--out', default=str(ROOT/'data/proto_3_8_1/fault_injection_report.json')); ap.add_argument('--seed', type=int, default=20261220); a = ap.parse_args()
    rnd = random.Random(a.seed)
    manifest = json.loads((ROOT/'data/proto_3_8_1/client_protocol_3_8_1.json').read_text(encoding='utf-8'))
    schema0 = json.loads((ROOT/'ProtocolData/protocol_schema.json').read_text(encoding='utf-8'))
    proto0 = (ROOT/'ProtocolData/protocol_final.proto').read_text(encoding='utf-8')
    tsv0 = (ROOT/'ProtocolData/protocol_final.tsv').read_text(encoding='utf-8-sig')
    mapped_types = set(manifest['messageDefine'].values())
    aux_types = sorted(t for t in manifest['fields'] if t not in mapped_types and manifest['fields'][t])
    # deterministic random auxiliary type/field choices
    aux_type = rnd.choice(aux_types); aux_field = rnd.choice(manifest['fields'][aux_type])
    scalar_aux_types = [t for t in aux_types if any((not f.get('map') and f['type'] in {'int32','int64','uint32','uint64','bool','string','bytes','float','double'}) for f in manifest['fields'][t])]
    aux_type2 = rnd.choice(scalar_aux_types); aux_field2 = rnd.choice(manifest['fields'][aux_type2])
    scalar_fields = [f for f in manifest['fields'][aux_type2] if not f.get('map') and f['type'] in {'int32','int64','uint32','uint64','bool','string','bytes','float','double'}]
    scalar_field = rnd.choice(scalar_fields)
    proto_choice = rnd.choice(sorted((t for t in mapped_types if manifest['fields'][t]), key=str))
    proto_field = rnd.choice(manifest['fields'][proto_choice]); proto_msg_name = proto_choice.replace('$','_D').replace('.','_N_')
    enum_name = sorted(manifest['enums'])[0]; enum_value = sorted(manifest['enums'][enum_name].items(), key=lambda kv:(kv[1],kv[0]))[0]
    msg_id_choice = rnd.choice(sorted(int(k) for k in manifest['messageDefine']))

    tests = []
    def test(name, expected_check, mutate, detail):
        with tempfile.TemporaryDirectory(prefix='proto_gate_fault_') as tdstr:
            td = pathlib.Path(tdstr); pdir = td/'ProtocolData'; pdir.mkdir()
            for fn in ['protocol_final.proto','protocol_final.tsv','protocol_schema.json']: shutil.copy2(ROOT/'ProtocolData'/fn, pdir/fn)
            mutate(pdir)
            p, rep = run_gate(td, pdir, td/'gate.json')
            failed_checks = [k for k,v in (rep or {}).get('checks',{}).items() if not v.get('ok')]
            matched = rep is not None and p.returncode != 0 and expected_check in failed_checks
            issue_sample = (rep or {}).get('issues',[])[:5]
            tests.append({'test':name,'expected':'Gate fails and reports '+expected_check,'expectedCheck':expected_check,'actualExitCode':p.returncode,
                          'actualPassed':rep.get('passed') if rep else None,'failedChecks':failed_checks,'issueCount':(rep or {}).get('issueCount'),
                          'matchedExpected':matched,'mutation':detail,'issueSamples':issue_sample,'stdout':p.stdout[-400:] if p.stdout else '', 'stderr':p.stderr[-400:] if p.stderr else ''})

    def m1(pdir):
        s=json.loads((pdir/'protocol_schema.json').read_text(encoding='utf-8')); t=s['types']['.Aki.Protocol.'+aux_type]; t['fields']=[f for f in t['fields'] if f['id']!=aux_field['fieldNumber']]; (pdir/'protocol_schema.json').write_text(json.dumps(s,ensure_ascii=False,separators=(',',':')))
    test('delete_auxiliary_type_field', 'schemaAllTypes', m1, {'type':aux_type,'fieldNumber':aux_field['fieldNumber'],'fieldName':aux_field['name']})
    def m2(pdir):
        s=json.loads((pdir/'protocol_schema.json').read_text(encoding='utf-8')); t=s['types']['.Aki.Protocol.'+aux_type2]; f=next(x for x in t['fields'] if x['id']==aux_field2['fieldNumber']); f['id']=f['id']+777777; (pdir/'protocol_schema.json').write_text(json.dumps(s,ensure_ascii=False,separators=(',',':')))
    test('modify_auxiliary_type_field_number', 'schemaAllTypes', m2, {'type':aux_type2,'originalFieldNumber':aux_field2['fieldNumber'],'newFieldNumber':aux_field2['fieldNumber']+777777,'fieldName':aux_field2['name']})
    aux_type3=aux_type2
    def m3(pdir):
        s=json.loads((pdir/'protocol_schema.json').read_text(encoding='utf-8')); t=s['types']['.Aki.Protocol.'+aux_type3]; f=next(x for x in t['fields'] if x['id']==scalar_field['fieldNumber']); f['type']='bytes' if f['type']!='bytes' else 'string'; (pdir/'protocol_schema.json').write_text(json.dumps(s,ensure_ascii=False,separators=(',',':')))
    test('modify_auxiliary_type_field_type', 'schemaAllTypes', m3, {'type':aux_type3,'fieldNumber':scalar_field['fieldNumber'],'fieldName':scalar_field['name'],'originalType':scalar_field['type'],'newType':'bytes' if scalar_field['type']!='bytes' else 'string'})
    def m4(pdir):
        txt=(pdir/'protocol_final.proto').read_text(encoding='utf-8')
        # replace the field number only inside the chosen message block
        m=re.search(r'(?ms)^message '+re.escape(proto_msg_name)+r' \{\n(.*?)^\}', txt)
        assert m, proto_msg_name
        block=m.group(0); fld=proto_field['name'].replace('$','_D'); old=proto_field['fieldNumber']; new=old+777777
        pat=re.compile(r'^(\s*(?:repeated\s+)?(?:map<[^>]+>|[\w.]+)\s+'+re.escape(fld)+r'\s+=\s+)'+str(old)+r'(\s*;)', re.M)
        block2,n=pat.subn(r'\g<1>'+str(new)+r'\g<2>', block, count=1); assert n==1,(proto_msg_name,fld,old)
        (pdir/'protocol_final.proto').write_text(txt[:m.start()]+block2+txt[m.end():],encoding='utf-8')
    test('modify_proto_field_number', 'protoDeclarationAndFields', m4, {'protoMessage':proto_msg_name,'clientType':proto_choice,'fieldNumber':proto_field['fieldNumber'],'fieldName':proto_field['name'],'newNumber':proto_field['fieldNumber']+777777})
    def m5(pdir):
        txt=(pdir/'protocol_final.proto').read_text(encoding='utf-8')
        # remove one value line from the first expected enum (resolve renamed enum names by value number)
        # choose enum block containing the selected value number/name; generated first enum is sorted manifest enum
        pname=json.loads((ROOT/'data/proto_3_8_1/enum_completeness.json').read_text(encoding='utf-8'))['nameMap'][enum_name]
        m=re.search(r'(?ms)^enum '+re.escape(pname)+r' \{\n(.*?)^\}', txt); assert m,pname
        lines=m.group(1).splitlines(True); removed=None; out=[]
        for line in lines:
            if removed is None and re.match(r'^\s*\w+\s*=\s*'+str(enum_value[1])+r'\s*;', line): removed=line.strip(); continue
            out.append(line)
        assert removed,(pname,enum_value)
        (pdir/'protocol_final.proto').write_text(txt[:m.start()]+f'enum {pname} {{\n'+''.join(out)+'}'+txt[m.end():],encoding='utf-8')
    test('delete_proto_enum_value', 'enums', m5, {'enum':enum_name,'protoEnum':json.loads((ROOT/'data/proto_3_8_1/enum_completeness.json').read_text(encoding='utf-8'))['nameMap'][enum_name],'clientValue':enum_value[0],'number':enum_value[1]})
    def m6(pdir):
        s=json.loads((pdir/'protocol_schema.json').read_text(encoding='utf-8')); s['messages'].pop(str(msg_id_choice),None); (pdir/'protocol_schema.json').write_text(json.dumps(s,ensure_ascii=False,separators=(',',':')))
    test('delete_msgid_mapping', 'coverage', m6, {'msgId':msg_id_choice,'clientType':manifest['messageDefine'][str(msg_id_choice)]})
    report={'schema':'proto_gate_fault_injection_3_8_1.v1','seed':a.seed,'passed':all(t['matchedExpected'] for t in tests),'testCount':len(tests),'tests':tests}
    out=pathlib.Path(a.out); out.parent.mkdir(parents=True,exist_ok=True); out.write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
    print(json.dumps({'passed':report['passed'],'testCount':len(tests),'results':[{k:t[k] for k in ['test','matchedExpected','actualExitCode','expectedCheck','failedChecks','issueCount']} for t in tests]},ensure_ascii=False,indent=2))
    return 0 if report['passed'] else 1
if __name__=='__main__': sys.exit(main())
