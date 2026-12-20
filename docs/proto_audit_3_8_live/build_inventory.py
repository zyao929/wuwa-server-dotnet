#!/usr/bin/env python3
"""Build a reproducible 3.8 LIVE protocol inventory from main's ProtocolData.

Optional evidence inputs (pass paths explicitly):
  --client-netdefine  real 3.8.1 APK NetDefine.js
  --lts-msgid-fields  zigrika lts proto_community/msgid_fields.json
  --lts-aki --lts-pb --lts-commit
  --field-mapping     community field_name_mapping.tsv
The repo's ProtocolData files are always read relative to repository root.
"""
import argparse, collections, csv, decimal, hashlib, json, os, pathlib, re, sys

ROOT = pathlib.Path(__file__).resolve().parents[2]
SCALARS = {'int32','int64','uint32','uint64','sint32','sint64','bool','string','bytes','float','double','fixed32','fixed64','sfixed32','sfixed64'}

def sha256(p):
    h=hashlib.sha256(); h.update(pathlib.Path(p).read_bytes()); return h.hexdigest()

def parse_proto(path):
    lines=pathlib.Path(path).read_text(encoding='utf-8-sig').splitlines()
    auto_start=None
    for i,line in enumerate(lines,1):
        if '自动补齐：被引用但未定义' in line: auto_start=i
    msgs={}; enums={}; cur=None; kind=None; depth=0; body=[]; curline=0
    for ln,line in enumerate(lines,1):
        s=line.strip()
        if not s or s.startswith('//'): continue
        m_inline=re.match(r'^(message|enum)\s+(\w+)\s*\{\s*\}$', s)
        m_open=re.match(r'^(message|enum)\s+(\w+)\s*\{\s*$', s)
        if cur is None and m_inline:
            k,n=m_inline.groups(); target=(msgs if k=='message' else enums); target[n]={'name':n,'line':ln,'body':''}; continue
        if cur is None and m_open:
            kind,name=m_open.groups(); cur=name; curline=ln; depth=1; body=[]; continue
        if cur is not None:
            depth += s.count('{')-s.count('}')
            if depth==0:
                target=(msgs if kind=='message' else enums); target[cur]={'name':cur,'line':curline,'body':'\n'.join(body),'endLine':ln}
                cur=None; body=[]
            else: body.append(s)
    fields={}; enums_data={}
    for name,m in msgs.items():
        fs=[]
        for l in m['body'].splitlines():
            fm=re.match(r'^(?:(repeated)\s+)?(map<[^>]+>|[\w.]+)\s+(\w+)\s*=\s*(\d+)\s*(?:\[[^\]]*\])?;', l.strip())
            if not fm: continue
            rep,t,fname,num=fm.groups(); num=int(num)
            vertex=t; keytype=None; valtype=None; ismap=t.startswith('map<')
            if ismap:
                inner=t[4:-1]; parts=[x.strip() for x in inner.split(',',1)]
                if len(parts)==2: keytype,valtype=parts
            fs.append({'number':num,'name':fname,'type':t,'repeated':bool(rep),'optional':False,'map':ismap,
                       'keyType':keytype,'valueType':valtype,'oneof':None,'protoLine':m['line']})
        fields[name]=sorted(fs,key=lambda x:x['number'])
    for name,m in enums.items():
        vals=[]
        for l in m['body'].splitlines():
            em=re.match(r'^(\w+)\s*=\s*(-?\d+)\s*;', l.strip())
            if em: vals.append({'name':em.group(1),'number':int(em.group(2))})
        enums_data[name]={'name':name,'line':m['line'],'values':vals}
    # duplicate numbers / missing numbers diagnostics
    dup=[]
    for n,fs in fields.items():
        ids=[f['number'] for f in fs]
        if len(ids)!=len(set(ids)): dup.append(n)
    return msgs,fields,enums_data,auto_start,dup,len(lines)

def parse_tsv(path):
    rows={}
    with open(path,encoding='utf-8-sig',newline='') as f:
        for r in csv.DictReader(f,delimiter='\t'):
            try: mid=int(r['MsgID'])
            except Exception: continue
            rows[mid]=r
    return rows

def parse_netdefine(path):
    s=pathlib.Path(path).read_text(encoding='utf-8-sig',errors='replace')
    def arr(name):
        m=re.search(r'\.'+re.escape(name)+r'=\[([^\]]+)\]',s)
        if not m: raise RuntimeError('missing array '+name)
        return [int(decimal.Decimal(x.strip())) for x in m.group(1).split(',') if x.strip()]
    arrays={n:arr(n) for n in ['RequestMessageIds','ResponseMessageIds','NotifyMessageIds','PushMessageIds']}
    m=re.search(r'exports\.messageDefine=\{([^}]*)\}',s)
    mm={}
    if m:
        for part in m.group(1).split(','):
            if ':' not in part: continue
            a,b=part.split(':',1)
            mid=int(decimal.Decimal(a.strip('[] '))); typ=b.strip()
            if typ.startswith('proto.'): typ=typ[6:]
            mm[mid]=typ
    kinds=collections.defaultdict(list)
    for n,vals in arrays.items():
        for i in vals: kinds[i].append(n.replace('MessageIds',''))
    return {'arrays':arrays,'messageDefine':mm,'kinds':dict(kinds)}

def sanitize_type(n): return n.replace('$','_D').replace('.','_N_')
def short_type(full): return full.split('.')[-1]

def main():
    ap=argparse.ArgumentParser()
    ap.add_argument('--client-netdefine')
    ap.add_argument('--lts-msgid-fields')
    ap.add_argument('--lts-aki')
    ap.add_argument('--lts-pb')
    ap.add_argument('--lts-commit')
    ap.add_argument('--lts-repo',default='https://github.com/shilonyin/zigrika')
    ap.add_argument('--master-commit')
    ap.add_argument('--field-mapping')
    ap.add_argument('--actual-client-fields')
    ap.add_argument('--out-json',default=str(ROOT/'docs/proto_audit_3_8_live/proto_inventory_3_8_live.json'))
    ap.add_argument('--out-tsv',default=str(ROOT/'docs/proto_audit_3_8_live/proto_inventory_3_8_live.tsv'))
    ap.add_argument('--out-template',default=str(ROOT/'docs/proto_audit_3_8_live/field_evidence_template.tsv'))
    a=ap.parse_args()

    proto_path=ROOT/'ProtocolData/protocol_final.proto'
    tsv_path=ROOT/'ProtocolData/protocol_final.tsv'
    schema_path=ROOT/'ProtocolData/protocol_schema.json'
    msgs,fields,enums,auto_start,dup,proto_lines=parse_proto(proto_path)
    tsv=parse_tsv(tsv_path)
    schema=json.loads(schema_path.read_text(encoding='utf-8-sig'))
    msg_to_type={int(k):short_type(v) for k,v in schema['messages'].items()}
    client=None
    if a.client_netdefine:
        client=parse_netdefine(a.client_netdefine)

    lts=None; lts_meta={}
    if a.lts_msgid_fields and pathlib.Path(a.lts_msgid_fields).exists():
        lts=json.loads(pathlib.Path(a.lts_msgid_fields).read_text(encoding='utf-8'))
        lts={int(x['id']):x for x in lts}
    for label,p in [('ltsAki',a.lts_aki),('ltsPb',a.lts_pb),('fieldMapping',a.field_mapping)]:
        if p and pathlib.Path(p).exists(): lts_meta[label+('Path' if label!='fieldMapping' else 'Path')]=str(pathlib.Path(p))
        if p and pathlib.Path(p).exists(): lts_meta[label+'Sha256']=sha256(p)
    lts_meta['ltsCommit']=a.lts_commit; lts_meta['masterCommit']=a.master_commit; lts_meta['repo']=a.lts_repo
    if a.lts_aki and pathlib.Path(a.lts_aki).exists():
        s=pathlib.Path(a.lts_aki).read_text(); lts_meta['ltsStructs']=len(re.findall(r'^pub const \w+ = struct \{',s,re.M))
        lts_meta['ltsMsgIds']=len(set(int(x) for x in re.findall(r'msg_id:\s*u16\s*=\s*(\d+)',s)))
    if a.lts_pb and pathlib.Path(a.lts_pb).exists():
        s=pathlib.Path(a.lts_pb).read_text(); lts_meta['ltsPbStructs']=len(re.findall(r'^pub const \w+ = struct \{',s,re.M)); lts_meta['ltsPbEnums']=len(re.findall(r'^pub const \w+ = enum\(i32\)',s,re.M))

    actual_fields=None; actual_meta={}
    if a.actual_client_fields and pathlib.Path(a.actual_client_fields).exists():
        actual_fields=collections.defaultdict(set)
        with open(a.actual_client_fields,encoding='utf-8-sig',newline='') as f:
            for r in csv.DictReader(f,delimiter='\t'):
                try: tag=int(r.get('Tag',''))
                except Exception: continue
                if tag>0: actual_fields[r.get('Message','')].add(tag>>3)
        actual_meta={'path':str(pathlib.Path(a.actual_client_fields)),'sha256':sha256(a.actual_client_fields),'rows':sum(len(v) for v in actual_fields.values())}
    field_map={}
    if a.field_mapping and pathlib.Path(a.field_mapping).exists():
        with open(a.field_mapping,encoding='utf-8',newline='') as f:
            for r in csv.DictReader(f,delimiter='\t'):
                try: key=(int(r['MsgID']),int(r['FieldNum']))
                except Exception: continue
                field_map[key]={'name':r.get('RealName'),'type':r.get('Type'),'source':'data/baseline_provenance/community/field_name_mapping.tsv','evidenceLevel':'C'}

    # map msgIds by target proto type from schema (runtime mapping)
    ids_by_type=collections.defaultdict(list)
    for mid, typ in msg_to_type.items(): ids_by_type[typ].append(mid)
    for k in ids_by_type: ids_by_type[k].sort()

    # classify fields etc.
    message_entries=[]
    inferred_manual={'R17769','R20551','R26497','R27014','R27554','R28795','S29434','S22307','S21536','S29374','S27761','S16765'}
    for name in sorted(msgs):
        m=msgs[name]; fs=fields[name]; ids=ids_by_type.get(name,[])
        is_auto = auto_start is not None and m['line'] >= auto_start
        # mapped ids may have client semantic names / kinds
        msg_ids=[]
        for mid in ids:
            tsvrow=tsv.get(mid,{})
            ctype=client['messageDefine'].get(mid) if client else None
            msg_ids.append({'msgId':mid,'kind':tsvrow.get('Kind'),'tsvMessage':tsvrow.get('Message'),
                            'actualClientType':ctype,'clientKinds':client['kinds'].get(mid,[]) if client else [],
                            'conf':tsvrow.get('Conf'),'fieldCountTsv':tsvrow.get('FieldCount')})
        missing_fields=[]
        if is_auto:
            recovery='inferred_placeholder'; evidence='D'; label='仅凭推断'
            if not fs: missing_fields.append('真实客户端字段结构未恢复；proto 仅保留空占位')
            else: missing_fields.append('响应仅人工补 Q4n=1 最小结构，需对照 3.8 客户端确认全部字段')
        elif ids:
            recovery='structure_recovered'; evidence='B'; label='已恢复（单源客户端字段）'
            if not fs: recovery='empty_structure_unconfirmed'; label='待验证（空结构）'
        else:
            recovery='unmapped_proto_declaration'; evidence='B'; label='已发现（未被运行时 MsgID 直接引用）'
            if not fs: recovery='empty_structure_unconfirmed'; label='待验证（空结构）'

        # lts reference/candidate semantics by msgid (first matching msgid)
        lts_ref=None; lts_field_names={}
        if lts:
            for mid in ids:
                if mid in lts:
                    lts_ref={'msgId':mid,'typeName':lts[mid]['name'],'fieldNumbers':[x['num'] for x in lts[mid]['fields']],
                             'fieldNumbersMatch':sorted(f['number'] for f in fs)==sorted(x['num'] for x in lts[mid]['fields'])}
                    lts_field_names={x['num']:x['name'] for x in lts[mid]['fields']}
                    break
        f_entries=[]
        for f in fs:
            candidate=None; csource=None; lev=None
            if lts and lts_ref:
                nm=lts_field_names.get(f['number'])
                if nm: candidate=nm; csource='zigrika lts msgid_fields (C)'; lev='C'
            if ids:
                for mid in ids:
                    mm=field_map.get((mid,f['number']))
                    if mm and mm['name']:
                        if candidate is None: candidate=mm['name']; csource='field_name_mapping.tsv (C)'; lev='C'
                        break
            kind='scalar'
            if not f['map']:
                if f['type'] in SCALARS: kind='scalar'
                elif f['type'] in enums: kind='enum'
                elif f['type'] in msgs: kind='message'
                else: kind='unresolved'
            f_entries.append({
                'fieldNumber':f['number'],'originalName':f['name'],'type':f['type'],
                'label':'repeated' if f['repeated'] else ('map' if f['map'] else 'singular'),
                'repeated':f['repeated'],'optional':f['optional'],'map':f['map'],
                'keyType':f['keyType'],'valueType':f['valueType'],'oneof':f['oneof'],
                'kind':kind,'ref':None if f['map'] else ('.Aki.Protocol.'+f['type'] if f['type'] in msgs or f['type'] in enums else None),
                'source':{'path':'ProtocolData/protocol_final.proto','line':f['protoLine']},
                'restorationStatus':'inferred_placeholder' if is_auto else 'recovered',
                'evidenceLevel':'D' if is_auto else 'B',
                'candidateSemanticName':candidate,'candidateSource':csource,
                'confirmedSemanticName':None,'semanticStatus':'unverified' if candidate else 'not_started',
                'pending':['对照 3.8 LIVE 客户端 Protocol.js/NetDef 验证字段号/类型/结构','确认字段语义需独立证据'] if not is_auto else ['字段为人工占位/最小结构，需对照真实客户端确认'],
                'ltsFieldCandidate': lts_field_names.get(f['number']) if lts_ref else None,
                'semanticEvidence': lev,
            })
        actual_types=sorted({x['actualClientType'] for x in msg_ids if x['actualClientType']})
        type_mismatch=bool(actual_types and any(sanitize_type(x)!=name for x in actual_types))
        if type_mismatch and ids:
            recovery='inferred_placeholder' if is_auto or not fs else 'structure_recovered_client_type_alias'
            missing_fields.append('TSV 名称/类型与客户端 messageDefine 不同: '+', '.join(actual_types))
            if is_auto: label='仅凭推断'
        actual_check=None
        if actual_fields is not None and ids:
            checks=[]
            for mid in ids:
                ctype=(client['messageDefine'].get(mid) if client else None)
                if not ctype or ctype not in actual_fields:
                    # empty top-level class or namespaced type not extracted by fields_v5
                    checks.append({'msgId':mid,'actualClientType':ctype,'match':'no_actual_field_row'})
                    continue
                af=sorted(actual_fields[ctype]); rf=sorted({f['number'] for f in fs})
                missing=sorted(set(af)-set(rf)); extra=sorted(set(rf)-set(af))
                checks.append({'msgId':mid,'actualClientType':ctype,'actualFields':af,'repoFields':rf,
                               'match':'same' if not missing and not extra else ('both_differ' if missing and extra else ('repo_missing' if missing else 'repo_extra')),
                               'missingFromRepo':missing,'extraInRepo':extra})
            actual_check=checks
        message_entries.append({
            'protoName':name,'declaredName':name,'msgIds':msg_ids,'mappedKinds':sorted({x['kind'] for x in msg_ids if x['kind']}),
            'actualClientTypes':actual_types,'clientTypeMismatch':type_mismatch,
            'fieldCount':len(fs),'fields':f_entries,'actualClientFieldCheck':actual_check,'enums':[], 'nestedMessages':[],'oneofs':[],
            'source':{'path':'ProtocolData/protocol_final.proto','line':m['line']},
            'recoveryStatus':recovery,'recoveryLabel':label,'evidenceLevel':evidence,
            'ltsReference':lts_ref,'missing':missing_fields,
            'pendingVerification':(['补齐真实客户端类型/字段'] if not ids and not is_auto else []) + (['确认占位结构'] if is_auto else ['用独立来源复核字段结构','确认字段语义'])
        })

    # client missing IDs
    client_missing=[]
    if client:
        tsv_ids=set(tsv)
        for mid in sorted(set(client['messageDefine'])-tsv_ids):
            ctype=client['messageDefine'][mid]
            client_missing.append({'msgId':mid,'actualClientType':ctype,'clientKinds':client['kinds'].get(mid,[]),
                                   'inTsv':False,'inSchema':str(mid) in schema['messages'],
                                   'presentInLts': bool(lts and mid in lts),'ltsType': lts[mid]['name'] if lts and mid in lts else None,
                                   'evidenceLevel':'B','status':'missing','source':'real 3.8.1 APK NetDefine.js messageDefine'})
        # actual client type mismatches for mapped IDs
        for mid, typ in sorted(client['messageDefine'].items()):
            if mid in msg_to_type and sanitize_type(typ)!=msg_to_type[mid]:
                # already surfaced in message entry; keep a compact list too
                client_missing.append({'msgId':mid,'actualClientType':typ,'clientKinds':client['kinds'].get(mid,[]),
                                       'inTsv':True,'inSchema':True,'schemaType':msg_to_type[mid],'presentInLts':bool(lts and mid in lts),
                                       'evidenceLevel':'B','status':'name_or_placeholder_mismatch',
                                       'source':'real 3.8.1 APK NetDefine.js messageDefine'})
    else:
        client_missing=[]

    enum_entries=[{'name':n,'source':{'path':'ProtocolData/protocol_final.proto','line':e['line']},'valueCount':len(e['values']),
                   'values':e['values'],'referencedByFields':0,'status':'unreferenced_in_schema','evidenceLevel':'B'} for n,e in sorted(enums.items())]
    # unmapped proto messages
    unmapped=[x['protoName'] for x in message_entries if not x['msgIds']]
    summary={
        'protoMessageDeclarations':len(msgs),'protoEnumDeclarations':len(enums),'protoEnumValues':sum(len(e['values']) for e in enums.values()),
        'protoFieldDeclarations':sum(len(fields[n]) for n in msgs),
        'protoFieldLabels':dict(collections.Counter(('repeated' if f['repeated'] else ('map' if f['map'] else 'singular')) for n in msgs for f in fields[n])),
        'protoEmptyMessages':sum(1 for n in msgs if not fields[n]),
        'protoAutoAddedSectionMessages':sum(1 for n in msgs if auto_start and msgs[n]['line']>=auto_start),
        'protoAutoAddedEmptyMessages':sum(1 for n in msgs if auto_start and msgs[n]['line']>=auto_start and not fields[n]),
        'protoAutoAddedMinimalResponses':sum(1 for n in msgs if auto_start and msgs[n]['line']>=auto_start and len(fields[n])==1 and fields[n][0]['name']=='Q4n'),
        'protoDuplicateFieldNumbers':dup,
        'protoUnmappedDeclarations':len(unmapped),'protoUnmappedFields':sum(len(fields[n]) for n in unmapped),
        'tsvMappedMessageIds':len(tsv),'schemaMessageIds':len(schema['messages']),'schemaUniqueMessageTypes':len(set(schema['messages'].values())),
        'schemaTypes':len(schema['types']),'schemaFields':sum(len(t['fields']) for t in schema['types'].values()),'schemaEnums':len(schema['enums']),
        'schemaDuplicateMsgIdTargets':sum(c-1 for c in collections.Counter(schema['messages'].values()).values() if c>1),
        'schemaTypesNotInProto':len({short_type(k) for k in schema['types']}-set(msgs)),
        'clientMappedMessageIds':len(client['messageDefine']) if client else None,
        'clientMissingFromTsvCount':len([x for x in client_missing if x['status']=='missing']),
        'clientTypeNameMismatchCount':len([x for x in client_missing if x['status']=='name_or_placeholder_mismatch']),
        'ltsReference':lts_meta,'candidateSemanticFields':sum(1 for m in message_entries for f in m['fields'] if f['candidateSemanticName']),
        'inventoryMessages':len(message_entries),'inventoryEnumEntries':len(enum_entries),
    }
    actual_summary=None
    if actual_fields is not None:
        ac=collections.Counter(); missing_total=0
        for m in message_entries:
            for chk in (m.get('actualClientFieldCheck') or []):
                k=chk['match']; ac[k]+=1
                if k in ('repo_missing','both_differ'): missing_total+=len(chk.get('missingFromRepo',[]))
        actual_summary={'actualClientFieldRows':actual_meta,'counts':dict(ac),'repoMissingFieldCount':missing_total}
    summary['actualClientFieldCrosscheck']=actual_summary
    out={'schema':'proto_inventory_3_8_live.v1','repoMainCommit':'413e2df137677ab26b96f22f197a65d85777a3a5',
         'generatedBy':'docs/proto_audit_3_8_live/build_inventory.py','generatedAt':'2026-12-20',
         'definitions':{
             'evidenceLevels':{'A':'官方 LIVE 运行时协议观察（本轮未取得）','B':'官方客户端 3.8.1 资源/协议文件事实','C':'社区 Zigrika lts/字段映射参考','D':'本地生成/人工推断占位','E':'证据不足'},
             'recoveryStatus':{'structure_recovered':'结构已从当前 proto 恢复，但仅单源客户端事实','inferred_placeholder':'仅人工/自动补齐的占位结构，尚未由真实客户端确认','empty_structure_unconfirmed':'空结构，无法区分官方空消息与缺失提取','unmapped_proto_declaration':'proto 中有声明但未被主协议 MsgID 直接引用','clientTypeNameMismatch':'客户端真实类型名与 TSV/proto 占位名不同'}
         },
         'sourceFiles':{'proto':{'path':'ProtocolData/protocol_final.proto','sha256':sha256(proto_path),'lines':proto_lines},
                        'tsv':{'path':'ProtocolData/protocol_final.tsv','sha256':sha256(tsv_path)},
                        'schema':{'path':'ProtocolData/protocol_schema.json','sha256':sha256(schema_path)},
                        'clientNetDefine':({'path':a.client_netdefine,'sha256':sha256(a.client_netdefine)} if a.client_netdefine else None)},
         'summary':summary,'messages':message_entries,'enums':enum_entries,'clientMissingOrMismatch':client_missing,
         'unmappedProtoMessages':unmapped}

    outj=pathlib.Path(a.out_json); outj.parent.mkdir(parents=True,exist_ok=True)
    outj.write_text(json.dumps(out,ensure_ascii=False,indent=2),encoding='utf-8')
    # flat TSV
    cols=['msgId','protoName','tsvMessage','kind','clientType','fieldNumber','fieldName','fieldType','label','repeated','map','keyType','valueType','kindOfField','ref','oneof','recoveryStatus','evidenceLevel','candidateSemanticName','candidateSource','semanticStatus','pending']
    with open(a.out_tsv,'w',encoding='utf-8',newline='') as f:
        w=csv.writer(f,delimiter='\t'); w.writerow(cols)
        for m in message_entries:
            ids=m['msgIds']
            base_ids=ids if ids else [{}]
            for mid in base_ids:
                for fld in m['fields'] or [{}]:
                    w.writerow([mid.get('msgId',''),m['protoName'],mid.get('tsvMessage',''),mid.get('kind',''),mid.get('actualClientType') or '',
                                fld.get('fieldNumber',''),fld.get('originalName',''),fld.get('type',''),fld.get('label',''),fld.get('repeated',''),fld.get('map',''),
                                fld.get('keyType') or '',fld.get('valueType') or '',fld.get('kind',''),fld.get('ref') or '',fld.get('oneof') or '',
                                m['recoveryStatus'],m['evidenceLevel'],fld.get('candidateSemanticName') or '',fld.get('candidateSource') or '',fld.get('semanticStatus',''),
                                ';'.join(m['pendingVerification']+fld.get('pending',[]))])
    # template rows: login/enter core message fields, blank confirmed fields
    tcols=['msg_id','message_name','field_number','original_field_name','field_type','structure','candidate_semantic_name','confirmed_semantic_name','evidence_source','confidence','status','pending_verification']
    rows=[]
    for mid in [103,104,105,106,107,108,111,112]:
        typ=msg_to_type.get(mid); 
        if not typ: continue
        me=next((x for x in message_entries if x['protoName']==typ),None)
        if not me: continue
        for fld in me['fields']:
            rows.append([mid,typ,fld['fieldNumber'],fld['originalName'],fld['type'],fld['label'],fld.get('candidateSemanticName') or '','',fld.get('candidateSource') or 'ProtocolData/protocol_final.proto (B)','','unverified' if fld.get('candidateSemanticName') else 'not_started','对照 3.8 LIVE 客户端读写路径/协议观察确认语义'])
    with open(a.out_template,'w',encoding='utf-8',newline='') as f:
        w=csv.writer(f,delimiter='\t'); w.writerow(tcols); w.writerows(rows)
    print(json.dumps(summary,ensure_ascii=False,indent=2))
    print('wrote',outj,a.out_tsv,a.out_template)

if __name__=='__main__': main()
