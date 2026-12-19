#!/usr/bin/env python3
"""Strict independent verifier for the 3.8.1 APK extraction output.

Checks:
  * original APK / OBB / all 7 pak hashes (PakManifest SHA1);
  * extraction JSON stats vs complete files_manifest.jsonl.gz (counts, sizes, rows);
  * every extracted file exists, actual size matches, actual SHA-256/SHA-1 matches;
  * every entry's stored raw bytes in the pak are re-read and SHA-1 checked against the
    data-header hash with the observed Kuro v12 rules;
  * structure checks for recognized formats (UTF-8 text, JSON, JS, PNG chunks/CRC, PE,
    UASTC/UASSET magic, .res magic, fonts, RIFF/WAVE, BNK, SQLite, locres);
  * legacy 267 failures all map to fixed, verified records;
  * pakchunk106/113 diagnostics (key/footer/index SHA-1, entry counts, file lists);
  * optional Node.js crosscheck report.
Any failure returns non-zero.
"""
import argparse, collections, gzip, hashlib, json, mmap, os, pathlib, struct, sys, zlib
ROOT=pathlib.Path(__file__).resolve().parent.parent
KEY_DEFAULT=bytes.fromhex('6F80948821CA338739A24D4D9F778BCAC0996B2EF2A73897A789C68AFF05174E')
LIMITS={0:float('inf'),1:0x200000,2:0x800,4:0}
def sha1(b): return hashlib.sha1(b).digest()
def sha1h(b): return hashlib.sha1(b).hexdigest()
def sha256f(p):
    h=hashlib.sha256()
    with open(p,'rb') as f:
        for c in iter(lambda:f.read(1<<20),b''): h.update(c)
    return h.hexdigest()
def align(x,a=16): return -(-x//a)*a
class Oodle:
    def __init__(self,p):
        import ctypes
        self.lib=ctypes.CDLL(str(p)); self.fn=self.lib.OodleLZ_Decompress; self.fn.restype=ctypes.c_ssize_t
        self.fn.argtypes=[ctypes.c_void_p,ctypes.c_ssize_t,ctypes.c_void_p,ctypes.c_ssize_t,ctypes.c_uint,ctypes.c_uint,ctypes.c_uint,ctypes.c_uint64,ctypes.c_size_t,ctypes.c_uint64,ctypes.c_uint64,ctypes.c_void_p,ctypes.c_size_t,ctypes.c_uint]
        try: self.lib.OodleCore_Plugins_SetPrintf(ctypes.c_void_p(0))
        except Exception: pass
    def dec(self,src,n):
        import ctypes
        out=ctypes.create_string_buffer(n+64); r=self.fn(src,len(src),out,n,1,1,0,0,0,0,0,None,0,3)
        if r!=n: raise ValueError(f'oodle decode {r}!={n}')
        return out.raw[:n]
def check_structure(content,ext):
    try:
        if ext=='.js' or ext in ('.ini','.csv','.txt','.xml','.h','.cpp','.tsv'):
            if content.startswith(b'\xff\xfe') or content.startswith(b'\xfe\xff'): content.decode('utf-16')
            else: content.decode('utf-8')
            return bool(content),'text-utf8'
        if ext in ('.json','.uplugin','.uproject'):
            json.loads(content.decode('utf-8-sig')); return True,'json'
        if ext in ('.uasset','.umap'):
            return content[:4]==bytes.fromhex('c1832a9e'),'uasset-magic'
        if ext=='.res':
            return content[:4]==bytes.fromhex('2000da27'),'res-magic'
        if ext=='.png':
            if not content.startswith(b'\x89PNG\r\n\x1a\n'): return False,'png-sig'
            q=8; last=None
            while q+8<=len(content):
                ln=struct.unpack_from('>I',content,q)[0]; typ=content[q+4:q+8]; dat=content[q+8:q+8+ln]
                if q+12+ln>len(content): return False,'png-trunc'
                crc=struct.unpack_from('>I',content,q+8+ln)[0]
                if (zlib.crc32(typ+dat)&0xffffffff)!=crc: return False,'png-crc'
                q+=12+ln; last=typ
                if typ==b'IEND': break
            return (q==len(content) and last==b'IEND'),'png-crc'
        if ext=='.dll':
            if content[:2]!=b'MZ': return False,'mz'
            pe=struct.unpack_from('<I',content,0x3c)[0]
            return content[pe:pe+4]==b'PE\0\0','pe'
        if ext in ('.ttf','.otf','.ufont'):
            return content[:4] in (b'\x00\x01\x00\x00',b'OTTO',b'true',b'ttcf'),'font'
        if ext=='.wem':
            return content[:4]==b'RIFF' and content[8:12]==b'WAVE','riff'
        if ext=='.bnk': return content[:4]==b'BKHD','bnk'
        if ext=='.db': return content[:16]==b'SQLite format 3\0','sqlite'
        if ext=='.locres': return content[:4]==bytes.fromhex('0e147475'),'locres'
        if ext in ('.uexp','.ubulk'): return False,'binary-nonempty'
        return None,'unknown-format'
    except Exception as e:
        return False,'error:'+str(e)
def main():
    ap=argparse.ArgumentParser()
    ap.add_argument('--extract-dir',required=True); ap.add_argument('--apk',default='')
    ap.add_argument('--keys',default=str(ROOT/'data/baseline_provenance/apk38_20261219/external_keys.json'))
    ap.add_argument('--previous-failures',default=str(ROOT/'data/baseline_provenance/apk38_20261219/previous_failures.json'))
    ap.add_argument('--diagnostics',default=str(ROOT/'data/baseline_provenance/apk38_20261219/pak_index_diagnostics.json'))
    ap.add_argument('--crosscheck',default='')
    ap.add_argument('--oodle-crosscheck',default='')
    a=ap.parse_args(); out=pathlib.Path(a.extract_dir); ok=True; checks=[0,0]
    def chk(cond,msg):
        nonlocal ok
        checks[0 if cond else 1]+=1
        if not cond: ok=False; print('FAIL',msg)
        else: print('ok  ',msg)
    manifest=json.load(open(out/'extraction_manifest.json',encoding='utf-8'))
    recs=[]
    with gzip.open(out/'files_manifest.jsonl.gz','rt',encoding='utf-8') as f:
        for l in f: recs.append(json.loads(l))
    bypak=collections.defaultdict(list)
    for r in recs: bypak[r['pak']].append(r)
    # APK/OBB/paks
    apk_info=manifest['apk']; obb=manifest['obb']
    if a.apk:
        chk(os.path.getsize(a.apk)==apk_info['size'] and sha256f(a.apk)==apk_info['sha256'], 'original APK size/SHA256')
    else:
        chk(apk_info['size']==1396149288 and apk_info['sha256']=='f2ac815e7db8e781b0acee4e0347b4f927dea329841feff1c93c4dee5f495c77','APK identity recorded')
    obb_p=out/'obb/Client/Content/Paks/PakManifest.txt'
    chk(manifest.get('pak_manifest_ok') is True, 'manifest pak_manifest_ok')
    paks_dir=out/'obb/Client/Content/Paks'
    man_lines=[l.strip() for l in (paks_dir/'PakManifest.txt').read_text().splitlines() if l.strip()]
    chk(len(man_lines)==7, 'PakManifest lists 7 paks')
    paknames=[]
    for line in man_lines:
        name,want=line.split(',',1); p=paks_dir/name; got=hashlib.sha1(p.read_bytes()).hexdigest().upper(); paknames.append(name)
        chk(got==want, f'PakManifest SHA1 {name}')
    chk(sorted(paknames)==sorted(bypak.keys()), 'records cover all 7 paks')
    # per-pak stats & per-file records
    totals=collections.Counter()
    for name in paknames:
        rs=bypak[name]; st=manifest['pak_stats'][name]
        chk(len(rs)==st['should_extract']==st['written']==st['extracted']==st['decompressed']==st['size_verified']==st['hash_verified']==st['index_records_total']-st['deleted_records'], f'{name} stats consistency')
        chk(st['failed']==0 and st['skipped']==0, f'{name} no failed/skipped')
        chk(st['structure_verified']+st['binary_nonempty_verified']+st['unknown_format']==len(rs), f'{name} validation buckets sum')
        chk(st['total_uncompressed_bytes']==sum(r['expected_uncompressed_size'] for r in rs), f'{name} expected bytes sum')
        chk(st['total_stored_bytes']==sum(r['stored_size'] for r in rs), f'{name} stored bytes sum')
        dup=collections.Counter(r['relative_path'] for r in rs)
        chk(len(dup)==len(rs) and st['duplicate_path_count']==sum(1 for v in dup.values() if v>1), f'{name} no duplicate paths')
        totals[name]=len(rs)
    # mmap paks for stored-hash verification
    handles={n:open(paks_dir/n,'rb') for n in paknames}; maps={n:mmap.mmap(handles[n].fileno(),0,access=mmap.ACCESS_READ) for n in paknames}
    bad_file=0; bad_hash=0; bad_struct=0; bad_raw=0
    for r in recs:
        name=r['pak']; ext=r['type']
        if r['status']!='ok' or not r.get('written') or not r.get('size_verified') or not r.get('stored_sha1_verified') or r.get('error') is not None:
            bad_file+=1; continue
        fp=out/r['output_path']
        if not fp.is_file() or fp.stat().st_size!=r['expected_uncompressed_size'] or r['extracted_size']!=r['expected_uncompressed_size']:
            bad_file+=1; continue
        content=fp.read_bytes()
        if hashlib.sha256(content).hexdigest()!=r['extracted_sha256'] or sha1h(content)!=r['extracted_sha1']:
            bad_hash+=1
        # structure recheck
        struct,note=check_structure(content,ext)
        if struct is not None and struct!=bool(r['structure_valid']): bad_struct+=1
        if struct is False and r['structure_valid']: bad_struct+=1
        # stored raw SHA1 recheck from mmap
        m=maps[name]; blocks=r['blocks']; rawparts=[]
        if r['method']=='None':
            b=blocks[0]; rawparts.append(m[b['file_offset']:b['file_offset']+b['stored_size']])
        else:
            for b in blocks: rawparts.append(m[b['file_offset']:b['file_offset']+b['stored_size']])
        raw=b''.join(rawparts)
        # data header SHA1 input rules
        if r['method']=='None' and r['custom_data']==2:
            hinput=raw[:min(0x800,len(raw))]
        elif r['method']=='None':
            hinput=raw[:r['stored_size']]
        else:
            hinput=raw
        if sha1h(hinput)!=r['stored_sha1']: bad_raw+=1
    chk(bad_file==0, f'all 84,559 files exist with expected size/written flags (bad={bad_file})')
    chk(bad_hash==0, f'all extracted file SHA256/SHA1 match (bad={bad_hash})')
    chk(bad_struct==0, f'structure validation agrees with manifest (bad={bad_struct})')
    chk(bad_raw==0, f'all stored raw SHA1 rechecked from paks (bad={bad_raw})')
    for m in maps.values(): m.close()
    for h in handles.values(): h.close()
    # total summary
    total=sum(totals.values()); chk(total==manifest['files_count']==84559, f'total files {total} == 84559')
    # previous failures 267
    pf=json.load(open(a.previous_failures,encoding='utf-8'))
    chk(pf['failure_count']==len(pf['failures'])==267, 'legacy failure count 267')
    chk(pf['counts']['pakchunk0-Android_ASTC.pak']['legacy_failures']==16 and pf['counts']['pakchunk1-Android_ASTC.pak']['legacy_failures']==63 and pf['counts']['pakchunk23-Android_ASTC.pak']['legacy_failures']==188, 'legacy counts 16/63/188')
    bykey={(r['pak'],r['relative_path']):r for r in recs}
    badpf=0
    for x in pf['failures']:
        r=bykey.get((x['pak'],x['relative_path']))
        if not r or x['new_status']!='ok' or not x['new_size_verified'] or not x['new_stored_sha1_verified'] or x['final_validation']!='PASS' or r['extracted_sha256']!=x['new_extracted_sha256'] or not x.get('legacy_error') or not x.get('legacy_cause'): badpf+=1
    chk(badpf==0, f'all 267 legacy failures map to fixed verified records (bad={badpf})')
    # diagnostics 106/113
    dg=json.load(open(a.diagnostics,encoding='utf-8'))
    for pak in ['pakchunk106-Android_ASTC.pak','pakchunk113-Android_ASTC.pak']:
        d=dg[pak]; p=paks_dir/pak
        chk(os.path.getsize(p)==d['file_size'] and sha1h(p.read_bytes())==d['file_sha1'], f'{pak} size/SHA1')
        chk(d['index_sha1_matches_footer'] is True and d['default_key_matches_footer'] is False, f'{pak} external key/footer SHA1')
        chk(d['entry_count']==len(bypak[pak]), f'{pak} diagnostic entry count {d["entry_count"]}')
        fl=(pathlib.Path(a.diagnostics).parent/d['file_list']).read_text(encoding='utf-8').splitlines()
        chk(sorted(fl)==sorted(r['relative_path'] for r in bypak[pak]), f'{pak} complete file list')
    # official key files integrity
    kd=json.load(open(a.keys,encoding='utf-8'))
    kdir=pathlib.Path(a.keys).parent/'official_keys'
    chk(sha256f(kdir/'KeyList_3.8.0.json')==kd['keylist']['sha256'], 'KeyList_3.8.0.json SHA256')
    chk(sha256f(kdir/'PakData')==kd['pakdata']['sha256'], 'PakData SHA256')
    chk(hashlib.sha1((kdir/'PakData').read_bytes()).hexdigest()==json.load(open(kdir/'KeyList.3.8.0.plain.json' if False else kdir/'KeyList_3.8.0.plain.json'))['Hash'], 'PakData SHA1 matches KeyList.Hash')
    chk(len(kd['keys'])==14 and all(len(bytes.fromhex(x['key_hex']))==32 for x in kd['keys']), '14 recovered 32-byte keys')
    # optional Node crosscheck report
    if a.crosscheck:
        cc=json.load(open(a.crosscheck,encoding='utf-8'))
        chk(cc.get('ok') is True, 'Node.js crosscheck report ok')
        for pn,v in cc['paks'].items():
            chk(v['mismatches']==[] and v['missing']==0 and v['diff']==0 and v['entries']==v['manifestEntries']==len(bypak[pn]), f'Node parser matches {pn}')
        for s in cc['samples']:
            if s.get('match') is not None: chk(s['match'] is True, 'Node sample '+s['label'])
        chk(sum(1 for s in cc['samples'] if s.get('match') is True)>=3, 'Node independent content samples >=3')
    if a.oodle_crosscheck:
        oc=json.load(open(a.oodle_crosscheck,encoding='utf-8'))
        chk(oc.get('ok') is True, 'Oodle crosscheck report ok')
        chk(oc.get('scan',{}).get('oodle_entries')==76226 and oc.get('scan',{}).get('all_first_blocks_kraken_header') is True, 'Oodle scan all 76226 entries Kraken header 8c06')
        chk(oc.get('scan',{}).get('legacy_kraken_decoded_with_corrected_decryption')==76226, 'legacy Kraken library decodes all 76226 entries with corrected decryption')
        for s in oc.get('samples',[]):
            if s['official_matches_extracted'] is not True: chk(False,'oodle official sample '+s['label'])
            if s['legacy_kraken_succeeded'] and not s['legacy_kraken_matches_extracted']: chk(False,'oodle legacy sample '+s['label'])
        chk(len(oc.get('samples',[]))>=3, 'Oodle crosscheck samples >=3')
    print(f"\n[apk38-verify] {'PASS' if ok else 'FAIL'} | files={total} paks={len(list(paks_dir.glob('*.pak')))} legacy_failures=267 | checks_ok={checks[0]} checks_fail={checks[1]}")
    return 0 if ok else 1
if __name__=='__main__': sys.exit(main())
