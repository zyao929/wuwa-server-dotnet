#!/usr/bin/env python3
"""Cross-check Oodle content decoding:
  * Kraken sample (pakchunk3 Protocol.js): official Oodle 2.9.10 vs legacy Kraken-only libooz.so;
  * a non-Kraken sample from the legacy 267 failures: official Oodle decodes to the exact
    Python-extracted file, while legacy Kraken-only decoder fails (codec support gap).
"""
import argparse,collections,ctypes,gzip,hashlib,json,pathlib,sys
from cryptography.hazmat.primitives.ciphers import Cipher,algorithms,modes
ROOT=pathlib.Path(__file__).resolve().parent.parent
sys.path.insert(0,str(ROOT/'scripts/tools')); import ooz_wrapper as oldooz
KEY=bytes.fromhex('6F80948821CA338739A24D4D9F778BCAC0996B2EF2A73897A789C68AFF05174E')
LIMITS={0:float('inf'),1:0x200000,2:0x800,4:0}
def aes(b,key=KEY):
    b=b+b'\0'*((-len(b))%16); c=Cipher(algorithms.AES(key),modes.ECB()).decryptor(); return c.update(b)+c.finalize()
def main():
    ap=argparse.ArgumentParser(); ap.add_argument('--extract-dir',required=True); ap.add_argument('--output',required=True); a=ap.parse_args()
    out=pathlib.Path(a.extract_dir); recs=[]
    with gzip.open(out/'files_manifest.jsonl.gz','rt',encoding='utf-8') as f:
        for l in f: recs.append(json.loads(l))
    lib=ctypes.CDLL(str(ROOT/'scripts/tools/liboo2corelinuxarm64.so.9')); fn=lib.OodleLZ_Decompress; fn.restype=ctypes.c_ssize_t
    fn.argtypes=[ctypes.c_void_p,ctypes.c_ssize_t,ctypes.c_void_p,ctypes.c_ssize_t,ctypes.c_uint,ctypes.c_uint,ctypes.c_uint,ctypes.c_uint64,ctypes.c_size_t,ctypes.c_uint64,ctypes.c_uint64,ctypes.c_void_p,ctypes.c_size_t,ctypes.c_uint]
    try: lib.OodleCore_Plugins_SetPrintf(ctypes.c_void_p(0))
    except Exception: pass
    def official(src,n):
        b=ctypes.create_string_buffer(n+64); r=fn(src,len(src),b,n,1,1,0,0,0,0,0,None,0,3)
        if r!=n: raise RuntimeError(f'official oodle {r}!={n}')
        return b.raw[:r]
    kd=json.load(open(ROOT/'data/baseline_provenance/apk38_20261219/external_keys.json',encoding='utf-8'))
    pakkey={k:v['key_hex'] for k,v in kd['identification'].items()}
    def blocks_decrypted(r,pakbytes):
        key=bytes.fromhex(pakkey.get(r['pak'],KEY.hex()))
        remaining=LIMITS[r['custom_data']]; res=[]; bs=r['expected_uncompressed_size'] if r['block_count']==1 else r['compression_block_size']; us=r['expected_uncompressed_size']
        for i,b in enumerate(r['blocks']):
            raw=pakbytes[b['file_offset']:b['file_offset']+b['stored_size']]; blen=b['compressed_size']
            if not r['encrypted'] or remaining<=0: chunk=raw[:blen]
            elif remaining>=len(raw): chunk=aes(raw,key)[:blen]; remaining-=len(raw)
            else:
                lim=int(remaining); chunk=aes(raw[:lim],key)[:lim]+raw[lim:blen]; remaining=0
            expected=us if r['block_count']==1 else min(bs,us-i*bs)
            res.append((chunk,expected))
        return res
    paks={}
    def pakbytes(pak):
        if pak not in paks: paks[pak]=(out/'obb/Client/Content/Paks'/pak).read_bytes()
        return paks[pak]
    report={'schema':'apk38_oodle_crosscheck.v1','samples':[]}
    def run(rec,label):
        pb=pakbytes(rec['pak']); chunks=blocks_decrypted(rec,pb)
        offout=bytearray(); ok=True; olderr=None
        for c,n in chunks:
            s=c[:2].hex(); outoff=b''.join([])
        # official full output
        offout=b''.join(official(c,n) for c,n in chunks)
        # legacy kraken-only output
        try: oldout=b''.join(oldooz.decompress(c,n) for c,n in chunks)
        except Exception as e: oldout=None; olderr=str(e)
        extracted=(out/'paks'/rec['pak'][:-4]/rec['relative_path']).read_bytes()
        s={'label':label,'pak':rec['pak'],'path':rec['relative_path'],'type':rec['type'],'method':rec['method'],'block_count':rec['block_count'],'first_block_header_hex':chunks[0][0][:2].hex(),'official_sha256':hashlib.sha256(offout).hexdigest(),'extracted_sha256':hashlib.sha256(extracted).hexdigest(),'official_matches_extracted':offout==extracted,'legacy_kraken_succeeded':oldout is not None,'legacy_kraken_error':olderr,'legacy_kraken_matches_extracted':oldout==extracted if oldout is not None else False,'legacy_sha256':hashlib.sha256(oldout).hexdigest() if oldout is not None else None}
        report['samples'].append(s); return s
    # 1) Kraken sample: Protocol.js from pakchunk3
    rec=next(r for r in recs if r['pak']=='pakchunk3-Android_ASTC.pak' and r['relative_path']=='Client/Content/Aki/JavaScript/Core/Define/Net/Protocol.js')
    s1=run(rec,'oodle_kraken_protocol_js')
    # 2) legacy pakchunk1 failure with corrected decryption: both libraries must match
    r2=next(y for y in recs if y['pak']=='pakchunk1-Android_ASTC.pak' and y['relative_path']=='Client/Content/Aki/Render/RuntimeBP/GI/Skybox/Texture/01286-1233416283-nebula.ubulk')
    run(r2,'oodle_legacy_failure_corrected')
    # 3) external-key pakchunk106 Oodle sample
    r3=next(y for y in recs if y['pak']=='pakchunk106-Android_ASTC.pak' and y['relative_path']=='Client/Content/Aki/UI/UIResources/Common/Image/Archive/T_StoryPhoto_R0126_a.uasset')
    run(r3,'oodle_external_key_pak106_uasset')
    # scan all Oodle first block headers / legacy library success
    kd_prefix=json.load(open(ROOT/'data/baseline_provenance/apk38_20261219/external_keys.json',encoding='utf-8'))
    scan=collections.Counter(); legacy_ok=0; total=0
    for r in recs:
        if r['method']!='Oodle': continue
        total+=1; pb=pakbytes(r['pak']); ch=blocks_decrypted(r,pb)
        scan[ch[0][0][:2].hex()]+=1
        try:
            for c,n in ch: oldooz.decompress(c,n)
            legacy_ok+=1
        except Exception: pass
    report['scan']={'oodle_entries':total,'first_block_header_hex':dict(scan),'legacy_kraken_decoded_with_corrected_decryption':legacy_ok,'all_first_blocks_kraken_header':all(x in ('8c06',) for x in scan)}
    report['ok']=s1['official_matches_extracted'] and s1['legacy_kraken_succeeded'] and s1['legacy_kraken_matches_extracted'] and all(s['official_matches_extracted'] and s['legacy_kraken_matches_extracted'] for s in report['samples'][1:]) and legacy_ok==total
    pathlib.Path(a.output).write_text(json.dumps(report,ensure_ascii=False,indent=1),encoding='utf-8')
    print(json.dumps({'ok':report['ok'],'samples':[(x['label'],x['official_matches_extracted'],x['legacy_kraken_succeeded'],x['legacy_kraken_matches_extracted'],x['first_block_header_hex']) for x in report['samples']]},ensure_ascii=False))
if __name__=='__main__': main()
