#!/usr/bin/env python3
"""Rebuild the per-file list of the 267 files that failed with the legacy extractor.

Legacy bugs reproduced exactly:
  * LIMIT_MAP encryption prefix was consumed as one-shot (`limit=0` after the first block)
    instead of being applied across all blocks;
  * Oodle used a Kraken-only custom decoder (libooz.so), failing Mermaid/Selkie/Leviathan and
    also blocks that were not decrypted after block 0.
Old counts must equal pakchunk0=16, pakchunk1=63, pakchunk23=188 (267 total).
"""
import argparse,gzip,json,pathlib,struct,sys,zlib,hashlib
from cryptography.hazmat.primitives.ciphers import Cipher,algorithms,modes
ROOT=pathlib.Path(__file__).resolve().parent.parent
sys.path.insert(0,str(ROOT/'scripts/tools'))
import ooz_wrapper as oldooz
KEY=bytes.fromhex('6F80948821CA338739A24D4D9F778BCAC0996B2EF2A73897A789C68AFF05174E')
LIMITS={0:float('inf'),1:0x200000,2:0x800,4:0}
def aes_dec(b):
    b=b+b'\0'*((-len(b))%16); c=Cipher(algorithms.AES(KEY),modes.ECB()).decryptor(); return c.update(b)+c.finalize()
def main():
    ap=argparse.ArgumentParser(); ap.add_argument('--extract-dir',required=True); ap.add_argument('--output',required=True); a=ap.parse_args()
    out=pathlib.Path(a.extract_dir); recs=[]
    with gzip.open(out/'files_manifest.jsonl.gz','rt',encoding='utf-8') as f:
        for l in f: recs.append(json.loads(l))
    bypak={}
    for r in recs: bypak.setdefault(r['pak'],[]).append(r)
    paks={}
    for pak in ['pakchunk0-Android_ASTC.pak','pakchunk1-Android_ASTC.pak','pakchunk23-Android_ASTC.pak']:
        paks[pak]=(out/'obb/Client/Content/Paks'/pak).read_bytes()
    failures=[]; counts={}
    for pak in paks:
        pakbytes=paks[pak]; cnt=0
        for r in bypak[pak]:
            if r['method']=='None': continue
            limit=LIMITS.get(r['custom_data']); usize=r['expected_uncompressed_size']; bs=r['compression_block_size']; blocks=r['blocks']; n=len(blocks)
            raw_len_block = usize if n==1 else bs
            err=None; offset=0
            try:
                for i,b in enumerate(blocks):
                    raw=pakbytes[b['file_offset']:b['file_offset']+b['stored_size']]; blen=b['compressed_size']
                    if not r['encrypted'] or limit<=0: chunk=raw[:blen]
                    elif blen < limit: chunk=aes_dec(raw)[:blen]; limit=0
                    else:
                        lim=int(limit); chunk=aes_dec(raw[:lim])[:lim]+raw[lim:blen]; limit=0
                    expected=min(raw_len_block,usize-i*raw_len_block)
                    if r['method']=='Zlib': dec=zlib.decompress(chunk)
                    elif r['method']=='Oodle': dec=oldooz.decompress(chunk,expected)
                    else: raise ValueError('unknown method '+r['method'])
                    if len(dec)!=expected: raise ValueError(f'block size {len(dec)} != {expected}')
            except Exception as e: err=str(e)
            if err:
                cause=''
                if r['method']=='Zlib' and n>1: cause='legacy one-shot limit left later Zlib blocks encrypted'
                elif 'kraken 解压失败' in err:
                    if n>1 and 'src=' in err:
                        # distinguish bad later-block decrypt from unsupported codec by checking header
                        cause='legacy block encryption carry or non-Kraken Oodle codec (Kraken-only decoder)'
                    else: cause='Oodle codec not supported by legacy Kraken-only libooz.so'
                else: cause='legacy block decryption/compression handling'
                failures.append({'pak':pak,'relative_path':r['relative_path'],'full_path':r['path'],'type':r['type'],
                    'compression':r['method'],'block_count':n,'blocks':blocks,'compressed_size':r['stored_size'],
                    'expected_uncompressed_size':usize,'stored_sha1':r['stored_sha1'],
                    'legacy_error':err,'legacy_cause':cause,
                    'fix_method':'apply customData AES prefix across all blocks (not one-shot) + decode all Oodle codecs with official Oodle 2.9.10 library',
                    'new_status':r['status'],'new_size_verified':r['size_verified'],'new_stored_sha1_verified':r['stored_sha1_verified'],
                    'new_extracted_sha256':r.get('extracted_sha256'),'final_validation':'PASS' if r['status']=='ok' and r['size_verified'] and r['stored_sha1_verified'] else 'FAIL'})
                cnt+=1
        counts[pak]={'legacy_failures':cnt,'total_files':len(bypak[pak])}
    expected={'pakchunk0-Android_ASTC.pak':16,'pakchunk1-Android_ASTC.pak':63,'pakchunk23-Android_ASTC.pak':188}
    if any(counts[k]['legacy_failures']!=v for k,v in expected.items()):
        raise SystemExit(f'legacy failure counts mismatch: {counts} expected {expected}')
    for f in failures:
        if f['final_validation']!='PASS': raise SystemExit('previous failure not fixed: '+f['relative_path'])
    doc={'schema':'apk38_legacy_failures.v1','legacy_expected_counts':expected,'legacy_total':267,
         'counts':counts,'failure_count':len(failures),'failures':failures,
         'note':'267 = legacy pakchunk0 16 + pakchunk1 63 + pakchunk23 188; 106/113 index failures handled separately in pak_index_diagnostics.json'}
    pathlib.Path(a.output).write_text(json.dumps(doc,ensure_ascii=False,indent=1),encoding='utf-8')
    print(json.dumps({'failure_count':len(failures),'counts':counts},ensure_ascii=False))
    # complete lists for 106/113
    for pak,fn in [('pakchunk106-Android_ASTC.pak','pakchunk106_files.txt'),('pakchunk113-Android_ASTC.pak','pakchunk113_files.txt')]:
        lines=sorted(r['relative_path'] for r in bypak[pak])
        (pathlib.Path(a.output).parent/fn).write_text('\n'.join(lines)+'\n',encoding='utf-8')
if __name__=='__main__': main()
