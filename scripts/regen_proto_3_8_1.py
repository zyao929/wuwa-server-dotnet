#!/usr/bin/env python3
"""Regenerate the 3.8 LIVE protocol trio from the frozen real-client manifest.

Inputs:
  data/proto_3_8_1/client_protocol_3_8_1.json  (from scripts/proto_extract_3_8_1.js on real 3.8.1 APK)
  ProtocolData/protocol_final.tsv (preserved kind/usage metadata per MsgID)
  ProtocolData/protocol_schema.json (legacy field-name aliases for C# handler compatibility)

Outputs:
  ProtocolData/protocol_final.proto / protocol_final.tsv / protocol_schema.json
  data/proto_3_8_1/*.json/.tsv manifests, unresolved/placeholder/enum analysis
"""
import argparse, csv, hashlib, json, pathlib, re, sys
ROOT=pathlib.Path(__file__).resolve().parent.parent
SCALARS={'int32','int64','uint32','uint64','sint32','sint64','bool','string','bytes','float','double','fixed32','fixed64','sfixed32','sfixed64'}

def sha(p): return hashlib.sha256(pathlib.Path(p).read_bytes()).hexdigest()
def stype(name): return name.replace('$','_D').replace('.','_N_')       # proto message/type identifier
def sfield(name): return name.replace('$','_D')                         # proto field identifier (valid proto3 ident)
def full_type(name): return '.Aki.Protocol.'+name

def parse_old_names(old_schema, manifest):
    # (msgId, fieldNumber) -> old schema field name for preserving C# handler JSON keys
    alias={}
    for mid, full in old_schema.get('messages',{}).items():
        t=old_schema.get('types',{}).get(full)
        if not t: continue
        for f in t.get('fields',[]): alias[(mid, int(f['id']))]=f['name']
    return alias

def main():
    ap=argparse.ArgumentParser()
    ap.add_argument('--manifest',default=str(ROOT/'data/proto_3_8_1/client_protocol_3_8_1.json'))
    ap.add_argument('--proto-dir',default=str(ROOT/'ProtocolData'))
    ap.add_argument('--out-dir',default=str(ROOT/'data/proto_3_8_1'))
    ap.add_argument('--baseline-main-commit',default='413e2df137677ab26b96f22f197a65d85777a3a5')
    ap.add_argument('--pr2-commit',default='ef377a850ef7a44f7477d57494317ed1b74407f6')
    ap.add_argument('--lts-commit',default='634582037e9bc806d10fa5d6decea251e5280e7f')
    ap.add_argument('--lts-pb-sha256',default='ab7304a9e80a39618d77330af314245b526216133c5839a9b705aeafced130c5')
    ap.add_argument('--lts-aki-sha256',default='0b893890c1ae579239d86f6f9c83a055ec58b54bdc44ef9a13c3176ee236022c')
    ap.add_argument('--baseline-unresolved-tsv',default='/tmp/proto_actual_fixed/fields_v5.tsv')
    a=ap.parse_args()
    pdir=pathlib.Path(a.proto_dir); odir=pathlib.Path(a.out_dir); odir.mkdir(parents=True,exist_ok=True)
    manifest_path=pathlib.Path(a.manifest); m=json.loads(manifest_path.read_text(encoding='utf-8'))
    fields=m['fields']; md={k:v for k,v in m['messageDefine'].items()}; kinds=m['kinds']; enums=m['enums']
    old_tsv_rows={}
    tsv_path=pdir/'protocol_final.tsv'; proto_path=pdir/'protocol_final.proto'; schema_path=pdir/'protocol_schema.json'
    old_hashes={str(p.relative_to(ROOT)):sha(p) for p in (proto_path,tsv_path,schema_path) if p.exists()}
    if tsv_path.exists():
        with open(tsv_path,encoding='utf-8-sig',newline='') as f:
            for r in csv.DictReader(f,delimiter='\t'):
                try: old_tsv_rows[int(r['MsgID'])]=r
                except Exception: pass
    old_schema=json.loads(schema_path.read_text(encoding='utf-8')) if schema_path.exists() else {'messages':{},'types':{}}
    alias=parse_old_names(old_schema,m)

    # ---- proto (all 5595 real client message types + 321 enum declarations) ----
    lines=['syntax = "proto3";','package Aki.Protocol;','',
           '// Generated from real 3.8.1 APK Protocol.js/NetDefine.js evidence.',
           '// proto type names are flattened sanitized identifiers ($ -> _D, . -> _N_);',
           '// the original client type name is preserved in TSV and protocol_schema.json.',
           '// Enums are declarations only: no message field references an enum in this client.']
    # enum names/values: dedupe value identifier scope by prefixing colliding enum values
    enum_value_seen={}
    msg_identifiers={stype(t) for t in fields}
    enum_name_map={}
    used_enum_names=set()
    for ename in sorted(enums):
        vals=enums[ename]
        e=sanitize_enum_ident(ename)
        if e in msg_identifiers or e in used_enum_names:
            e='E_'+e
        while e in msg_identifiers or e in used_enum_names:
            e='E_'+e
        used_enum_names.add(e); enum_name_map[ename]=e
        lines.append(f'enum {e} {{')
        for vn, num in sorted(vals.items(), key=lambda kv:(kv[1],kv[0])):
            ident=sanitize_enum_ident(vn)
            while ident in enum_value_seen:
                ident=f'{e}_{ident}'
            enum_value_seen[ident]=num
            lines.append(f'  {ident} = {num};')
        lines.append('}')
    lines.append('')
    for tname in sorted(fields):
        lines.append(f'message {stype(tname)} {{')
        for f in sorted(fields[tname], key=lambda x:x['fieldNumber']):
            fname=sfield(f['name'])
            if f['map']:
                kt=f['keyType']; vt=f['valueType']
                k=kt if kt in SCALARS else stype(kt); v=vt if vt in SCALARS else stype(vt)
                line=f'  map<{k}, {v}> {fname} = {f["fieldNumber"]};'
            else:
                t=f['type']; pn=t if t in SCALARS else stype(t)
                line=f'  {"repeated " if f["repeated"] else ""}{pn} {fname} = {f["fieldNumber"]};'
            if stype(f['name'])!=fname or fname!=f['name']:
                line += f'  // client field: {f["name"]}'
            lines.append(line)
        lines.append('}')
        lines.append('')
    proto_text='\n'.join(lines)
    proto_path.write_text(proto_text,encoding='utf-8')

    # ---- schema (actual client names for MsgID mapping/types; legacy field alias in name; originalName kept) ----
    types={}
    handler_name_diffs=[]
    for tname in sorted(fields):
        fl=[]
        flds=sorted(fields[tname], key=lambda x:x['fieldNumber'])
        # Precompute preferred legacy aliases and avoid duplicate JSON keys inside one message type.
        rows=[]
        for f in flds:
            aliases=sorted({alias[(mid, f['fieldNumber'])] for mid, at in md.items() if at==tname and (mid,f['fieldNumber']) in alias})
            oldname=aliases[0] if len(aliases)==1 else None
            if len(aliases)>1: handler_name_diffs.append({'type':tname,'fieldNumber':f['fieldNumber'],'aliases':aliases})
            preferred=oldname if oldname else sfield(f['name'])
            rows.append({'f':f,'oldname':oldname,'sname':sfield(f['name']),'desired':preferred})
        desired_counts={}
        for r in rows: desired_counts[r['desired']]=desired_counts.get(r['desired'],0)+1
        used=set(); chosen={}
        # Fields whose actual sanitized client name equals the desired name win collisions.
        for i,r in enumerate(rows):
            if desired_counts[r['desired']]>1 and r['desired']==r['sname'] and r['sname'] not in used:
                chosen[i]=r['sname']; used.add(r['sname'])
        for i,r in enumerate(rows):
            if i in chosen: continue
            if r['oldname'] and r['oldname'] not in used:
                chosen[i]=r['oldname']
            elif r['sname'] not in used:
                chosen[i]=r['sname']
            else:
                n=r['sname']+'_'+str(r['f']['fieldNumber'])
                while n in used: n+='_x'
                chosen[i]=n
            used.add(chosen[i])
        for i,r in enumerate(rows):
            f=r['f']; oldname=r['oldname']; fname=chosen[i]; sname=r['sname']
            if oldname and oldname != f['name'] and oldname != fname:
                handler_name_diffs.append({'type':tname,'fieldNumber':f['fieldNumber'],'legacyName':oldname,'originalName':f['name'],'status':'alias_dropped_due_to_duplicate_name','resolvedSchemaName':fname})
            elif oldname and oldname != f['name']:
                handler_name_diffs.append({'type':tname,'fieldNumber':f['fieldNumber'],'legacyName':oldname,'originalName':f['name'],'status':'alias_retained'})
            if f['map']:
                vt=f['valueType']; is_msg=vt in fields; kind='message' if is_msg else 'scalar'
                item={'name':fname,'originalName':f['name'],'id':f['fieldNumber'],'type':vt if is_msg else vt,'rule':None,'map':True,'keyType':f['keyType'],'kind':kind,'ref':full_type(vt) if is_msg else None}
            else:
                t=f['type']; is_msg=t in fields
                item={'name':fname,'originalName':f['name'],'id':f['fieldNumber'],'type':t,'rule':'repeated' if f['repeated'] else None,'map':False,'keyType':None,'kind':'message' if is_msg else 'scalar','ref':full_type(t) if is_msg else None}
            fl.append(item)
        types[full_type(tname)]={'name':tname,'fields':fl}
    messages={str(mid):full_type(t) for mid,t in md.items()}
    schema={'messages':dict(sorted(messages.items(),key=lambda kv:int(kv[0]))),'types':dict(sorted(types.items())),'enums':{}}
    schema_path.write_text(json.dumps(schema,ensure_ascii=False,separators=(',',':')),encoding='utf-8')

    # ---- TSV (3951 real client MsgIDs; preserve usage metadata for existing rows) ----
    cols=['MsgID','Kind','Message','Conf','InConf','b0','b1','b2','b3','b4','b5','FieldCount','Usage','Handler','Modules','SampleFile']
    out_rows=[]
    for mid in sorted(int(x) for x in md):
        t=md[str(mid)]; old=old_tsv_rows.get(mid,{})
        klist=kinds.get(str(mid),[]); kind=old.get('Kind') or ('/'.join(klist) if klist else '')
        row={c:old.get(c,'') for c in cols}
        row.update({'MsgID':str(mid),'Kind':kind,'Message':t,'FieldCount':str(len(fields.get(t,[])))})
        if not old:
            row.update({'Conf':'0','InConf':'0','b0':'0','b1':'0','b2':'0','b3':'0','b4':'0','b5':'0','Usage':'','Handler':'','Modules':'','SampleFile':''})
        out_rows.append(row)
    with open(tsv_path,'w',encoding='utf-8-sig',newline='') as f:
        w=csv.DictWriter(f,fieldnames=cols,delimiter='\t',lineterminator='\n'); w.writeheader(); w.writerows(out_rows)

    new_hashes={str(p.relative_to(ROOT)):sha(p) for p in (proto_path,tsv_path,schema_path)}
    # ---- unresolved list (current) + baseline 199 fixed evidence ----
    unres=m.get('unresolved',[])
    with open(odir/'unresolved_fields.tsv','w',encoding='utf-8',newline='') as f:
        w=csv.writer(f,delimiter='\t'); w.writerow(['message','field','field_number','type','status','reason'])
        for u in unres: w.writerow([u.get('message',''),u.get('field',''),'', '', 'unresolved',u.get('reason','')])
    baseline_unresolved=pathlib.Path(a.baseline_unresolved_tsv)
    if baseline_unresolved.exists():
        rows=[]
        with open(baseline_unresolved,encoding='utf-8-sig',newline='') as f:
            for r in csv.DictReader(f,delimiter='\t'):
                if r.get('Tag')=='-1' or r.get('Type')=='?':
                    t=r['Message']; fld=r['Field']; hit=next((x for x in fields.get(t,[]) if x['name']==fld),None)
                    rows.append([t,fld,hit['fieldNumber'] if hit else '',hit['type'] if hit else '', 'fixed_by_extractor_r2' if hit else 'still_unresolved'])
        with open(odir/'baseline_unresolved_fixed.tsv','w',encoding='utf-8',newline='') as f:
            w=csv.writer(f,delimiter='\t'); w.writerow(['message','field','resolved_field_number','resolved_type','status']); w.writerows(rows)

    # ---- placeholder structures (real empty types retained with evidence; no inferred placeholders) ----
    empty=sorted(t for t,fs in fields.items() if not fs)
    with open(odir/'empty_client_types.tsv','w',encoding='utf-8',newline='') as f:
        w=csv.writer(f,delimiter='\t'); w.writerow(['client_type','field_count','evidence','status'])
        for t in empty: w.writerow([t,0,'real 3.8.1 Protocol.js encode function has no fields','real_empty'])
    placeholder={'schema':'proto_placeholder_structures_3_8_1.v1','placeholderCount':0,'unexplainedPlaceholders':[],
                 'removedOldAutoAddedMessageCount':221,'emptyClientTypeCount':len(empty),'emptyClientTypesFile':'data/proto_3_8_1/empty_client_types.tsv',
                 'note':'All 5595 real client message types were regenerated from Protocol.js; the 215 old empty auto-added types and 6 minimal Q4n=1 responses are gone. Actual empty client classes are enumerated with evidence.'}
    (odir/'placeholder_structures.json').write_text(json.dumps(placeholder,ensure_ascii=False,indent=2),encoding='utf-8')

    # ---- enum analysis ----
    enum_field_refs=[]
    for tname,fs in fields.items():
        for f in fs:
            if f.get('map'):
                if f.get('valueType') in enums: enum_field_refs.append({'type':tname,'field':f['name'],'fieldNumber':f['fieldNumber'],'enum':f['valueType'],'where':'map-value'})
            elif f['type'] in enums: enum_field_refs.append({'type':tname,'field':f['name'],'fieldNumber':f['fieldNumber'],'enum':f['type'],'where':'field'})
    enum_analysis={'schema':'proto_enum_analysis_3_8_1.v1','enumDeclarations':len(enums),'enumNameMap':enum_name_map,'enumValues':sum(len(v) for v in enums.values()),
                   'clientFieldEnumReferences':len(enum_field_refs),'enumFieldRefs':enum_field_refs,
                   'schemaEnums':len(schema['enums']),'decision':'keep schema enums empty; 321 client enum objects/7293 values are preserved in protocol_final.proto and client_protocol_3_8_1.json; no message field encodes with an explicit enum type in the static Protocol.js encoder (all use scalar int32 writers)',
                   'status':'unreferenced'}
    (odir/'enum_analysis.json').write_text(json.dumps(enum_analysis,ensure_ascii=False,indent=2),encoding='utf-8')

    # ---- input manifest ----
    in_manifest={
      'schema':'proto_input_manifest_3_8_1.v1','baselineMainCommit':a.baseline_main_commit,'pr2Commit':a.pr2_commit,
      'pr2Branch':'audit/proto-3.8-live','zigrikaLtsCommit':a.lts_commit,'zigrikaMasterCommit':'ba15a941b7baea5bfad15325096f6827c491a90d',
      'zigrikaRepo':'https://github.com/shilonyin/zigrika','ltsPbSha256':a.lts_pb_sha256,'ltsAkiGeneratedSha256':a.lts_aki_sha256,
      'clientProtocolJs':m['sources']['protocolJs'],'clientNetDefineJs':m['sources']['netDefineJs'],
      'extractor':{**m['sources']['extractor'],'version':m.get('extractorVersion')},
      'extractorCommand':'node scripts/proto_extract_3_8_1.js --protocol-js <real 3.8.1 APK .../Net/Protocol.js> --netdefine-js <real 3.8.1 APK .../Net/NetDefine.js> --out data/proto_3_8_1/client_protocol_3_8_1.json',
      'previousProtocolHashes':old_hashes,'generatedProtocolHashes':new_hashes,
      'clientManifest':{'path':str(manifest_path.relative_to(ROOT)),'sha256':sha(manifest_path)},
      'generator':{'path':'scripts/regen_proto_3_8_1.py','sha256':sha(__file__)},
      'history':{'oldProtoMessages':5400,'oldTsvIds':3919,'oldSchemaTypes':5265,'oldSchemaEnums':0,'oldAutoAddedMessages':221,'oldUnresolvedFields':199,'newClientMessageTypes':len(fields),'newTsvIds':len(md),'newSchemaTypes':len(types),'newSchemaFields':sum(len(x['fields']) for x in types.values())},
      'handlerCompatibility':{'legacyFieldAliases':handler_name_diffs,'note':'schema field.name preserves legacy schema key for existing MsgIDs; originalName is the real 3.8.1 client field name'}
    }
    (odir/'input_manifest.json').write_text(json.dumps(in_manifest,ensure_ascii=False,indent=2),encoding='utf-8')
    print(json.dumps({'messages':len(fields),'mapped':len(md),'schemaTypes':len(types),'schemaFields':sum(len(x['fields']) for x in types.values()),'tsvRows':len(out_rows),'emptyTypes':len(empty),'enums':len(enums),'unresolved':len(unres),'aliases':len(handler_name_diffs)},ensure_ascii=False))
    print('proto sha',new_hashes[str(proto_path.relative_to(ROOT))]); print('tsv sha',new_hashes[str(tsv_path.relative_to(ROOT))]); print('schema sha',new_hashes[str(schema_path.relative_to(ROOT))])

def sanitize_enum_ident(n): return re.sub(r'[^A-Za-z0-9_]', '_', n)
if __name__=='__main__': main()
