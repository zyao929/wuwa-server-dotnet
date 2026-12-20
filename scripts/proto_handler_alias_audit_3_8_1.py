#!/usr/bin/env python3
"""Audit all legacy schema field-name aliases against real client names and C# handler usage."""
import json, pathlib, re, sys, collections
ROOT=pathlib.Path(__file__).resolve().parent.parent

def main():
    m=json.loads((ROOT/'data/proto_3_8_1/client_protocol_3_8_1.json').read_text(encoding='utf-8'))
    old=json.loads((ROOT/'data/proto_3_8_1/baseline_old_protocol/protocol_schema.json').read_text(encoding='utf-8'))
    cur=json.loads((ROOT/'ProtocolData/protocol_schema.json').read_text(encoding='utf-8'))
    md={int(k):v for k,v in m['messageDefine'].items()}
    # Collect all literal string uses in C# source, with file/line.
    sources={}
    for p in sorted((ROOT/'src').rglob('*.cs')):
        rel=str(p.relative_to(ROOT)); lines=p.read_text(encoding='utf-8').splitlines()
        sources[rel]=lines
    def usages(name):
        out=[]
        # match quoted JSON keys (escaped as needed); avoid matching substrings
        pat=re.compile(r'(["\'])'+re.escape(name)+r'\1')
        for rel,lines in sources.items():
            for i,line in enumerate(lines,1):
                if pat.search(line):
                    out.append({'file':rel,'line':i,'text':line.strip()[:260]})
        return out
    aliases=[]; seen=set()
    for mid in sorted(md):
        at=md[mid]; old_type=old['messages'].get(str(mid));
        if not old_type: continue
        ot=old['types'].get(old_type); ct=cur['types'].get('.Aki.Protocol.'+at)
        if not ot or not ct: continue
        of={int(f['id']):f for f in ot['fields']}; cf={int(f['id']):f for f in ct['fields']}
        for f in m['fields'][at]:
            n=f['fieldNumber']; oldf=of.get(n); curf=cf.get(n)
            if oldf and oldf['name'] != f['name']:
                key=(at,n)
                if key in seen: continue
                seen.add(key)
                cname=curf.get('name') if curf else None
                active=bool(cname and cname==oldf['name'])
                # duplicate-name conflict in current schema type
                name_counts=collections.Counter(x.get('name') for x in ct['fields'])
                conflict = active and name_counts.get(oldf['name'],0)>1
                # Detect the original alias-name conflict even when the alias was dropped to resolve it.
                old_name = oldf['name']; other_fields = [{'fieldNumber':ff.get('id'),'originalName':ff.get('originalName'),'name':ff.get('name')} for ff in ct['fields'] if ff.get('id')!=n and (ff.get('originalName','')==old_name or ff.get('name')==old_name)]
                aliases.append({'clientType':at,'msgIds':[mid2 for mid2,t2 in md.items() if t2==at],'fieldNumber':n,
                                'originalClientFieldName':f['name'],'oldSchemaFieldName':old_name,'currentSchemaFieldName':cname,
                                'currentSchemaOriginalName':curf.get('originalName') if curf else None,
                                'status':'retained' if active else 'dropped_or_resolved',
                                'duplicateNameConflictInSchemaType':bool(name_counts.get(cname,0)>1),
                                'duplicateNameConflictInOriginalAlias':bool(other_fields),
                                'conflictDetail':({'name':old_name,'otherFields':other_fields} if other_fields else None),
                                'handlerUsageOldName':usages(old_name), 'handlerUsageClientName':usages(f['name']), 'handlerUsageCurrentSchemaName':usages(cname) if cname else []})
    aliases.sort(key=lambda x:(x['clientType'],x['fieldNumber']))
    summary={'legacyAliasCount':len(aliases),'retained':sum(1 for a in aliases if a['status']=='retained'),'droppedOrResolved':sum(1 for a in aliases if a['status']!='retained'),
             'aliasesWithOldNameHandlerUsage':sum(1 for a in aliases if a['handlerUsageOldName']),
             'aliasesWithClientNameHandlerUsage':sum(1 for a in aliases if a['handlerUsageClientName']),
             'aliasesWithAnyDuplicateNameConflict':sum(1 for a in aliases if a['duplicateNameConflictInSchemaType'] or a['duplicateNameConflictInOriginalAlias'])}
    report={'schema':'proto_handler_alias_audit_3_8_1.v1','summary':summary,
            'note':'25 legacy (MsgID,field) aliases existed in old schema; current schema preserves 24. CombatMessage.aZn field 1 old Q4n collided with real field 6 Q4n and fell back to client name XLs. Search covers C# string literals in src.; shared names can have cross-type uses.',
            'aliases':aliases}
    out=ROOT/'data/proto_3_8_1/handler_compat_audit.json'; out.write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
    print(json.dumps(summary,ensure_ascii=False,indent=2))
    for a in aliases:
        print(a['clientType'],a['fieldNumber'],a['originalClientFieldName'],'<-',a['oldSchemaFieldName'],'->',a['currentSchemaFieldName'],a['status'],'oldUses',len(a['handlerUsageOldName']),'clientUses',len(a['handlerUsageClientName']),'curUses',len(a['handlerUsageCurrentSchemaName']),'conflict',a['duplicateNameConflictInSchemaType'])
    return 0
if __name__=='__main__': sys.exit(main())
