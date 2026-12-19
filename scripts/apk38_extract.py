#!/usr/bin/env python3
"""Extract all APK/OBB/pak resources from the official 3.8.1 Android APK.

Handles Kuro UE4 pak version 12:
  * footer layout with EncryptionKeyGuid + bEncryptedIndex before magic;
  * per-pak index key selection verified against footer SHA-1 (default key plus
    official external keys for mounted chunks 101..114);
  * data-header SHA-1 (stored raw bytes) and exact uncompressed size checks;
  * encrypted prefix (entry customData: 0=all, 1=2MiB, 2=0x800, 4=none) applied
    across compression blocks;
  * Zlib via Python zlib and Oodle (Kraken/Mermaid/Selkie/Leviathan) via the
    official Oodle 2.9.10 library.
Exit non-zero on any index/entry/hash/size/decompression/write failure.
"""
import argparse, base64, collections, ctypes, hashlib, json, os, pathlib, struct, sys, tarfile, zlib
from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes

DEFAULT_KEY = bytes.fromhex('6F80948821CA338739A24D4D9F778BCAC0996B2EF2A73897A789C68AFF05174E')
LIMITS = {0: float('inf'), 1: 0x200000, 2: 0x800, 4: 0}

class R:
    def __init__(self, b, p=0): self.b=b; self.p=p
    def u8(self): v=self.b[self.p]; self.p+=1; return v
    def i32(self): v=struct.unpack_from('<i',self.b,self.p)[0]; self.p+=4; return v
    def u32(self): v=struct.unpack_from('<I',self.b,self.p)[0]; self.p+=4; return v
    def i64(self): v=struct.unpack_from('<q',self.b,self.p)[0]; self.p+=8; return v
    def u64(self): v=struct.unpack_from('<Q',self.b,self.p)[0]; self.p+=8; return v
    def f32(self): v=struct.unpack_from('<f',self.b,self.p)[0]; self.p+=4; return v
    def bytes(self,n):
        if n < 0 or self.p+n > len(self.b): raise ValueError(f'read out of bounds n={n} p={self.p} len={len(self.b)}')
        v=self.b[self.p:self.p+n]; self.p+=n; return v
    def fstr(self):
        n=self.i32()
        if n==0: return ''
        if n>0:
            raw=self.bytes(n); return raw.rstrip(b'\0').decode('utf-8','replace')
        raw=self.bytes(-n*2)
        return raw.decode('utf-16le','replace').rstrip('\0')

def aes_dec(key, data):
    pad=(-len(data))%16
    if pad: data=data+b'\0'*pad
    c=Cipher(algorithms.AES(key),modes.ECB()).decryptor()
    return c.update(data)+c.finalize()

def unscramble(b):
    return (((b>>16)&0x3F)|((b&0xFFFF)<<6)|((b&(1<<28))>>6)|
            ((b&0x0FC00000)<<1)|((b&0xC0000000)>>1)|((b&0x20000000)<<2)) & 0xFFFFFFFF

def parse_footer(fp, file_size):
    if file_size < 4096: search=file_size
    else: search=4096
    fp.seek(file_size-search); tail=fp.read(search)
    magic=b'\xE1\x12\x6F\x5A'
    mg=tail.rfind(magic)
    if mg<0: raise ValueError('pak magic not found in last 4096 bytes')
    abs_magic=file_size-search+mg
    if abs_magic < 17: raise ValueError('footer has no room for GUID/flag')
    version=struct.unpack_from('<I',tail,mg+4)[0]
    ioff,isize=struct.unpack_from('<QQ',tail,mg+8)
    idx_hash=tail[mg+24:mg+44]
    if abs_magic+44+160 > file_size: raise ValueError('footer truncated methods')
    methods=['None']; mp=mg+44
    for _ in range(5):
        nm=tail[mp:mp+32].split(b'\0',1)[0].decode('latin1')
        mp+=32
        if nm: methods.append(nm)
    fp.seek(abs_magic-17); pre=fp.read(17)
    guid=pre[:16]; encrypted=(pre[16]!=0)
    if ioff+isize > file_size: raise ValueError(f'index out of bounds {ioff}+{isize}>{file_size}')
    return {'version':version,'index_offset':ioff,'index_size':isize,'index_hash':idx_hash.hex(),
            'encryption_guid':guid.hex(),'encrypted':encrypted,'methods':methods,
            'footer_offset':abs_magic-17,'file_size':file_size}

def choose_index_key(fp, footer, idx_raw, extra_keys):
    candidates=[]
    if not footer['encrypted']:
        if hashlib.sha1(idx_raw).digest()==bytes.fromhex(footer['index_hash']):
            return None, idx_raw
        raise ValueError('index unencrypted but SHA1 mismatch')
    candidates.append(('default',DEFAULT_KEY))
    for name,k in extra_keys.items():
        kb=bytes.fromhex(k) if isinstance(k,str) else bytes(k)
        candidates.append((name,kb))
    for name,key in candidates:
        dec=aes_dec(key, idx_raw)
        if hashlib.sha1(dec).digest()==bytes.fromhex(footer['index_hash']):
            return key, dec
    raise ValueError('no AES key decrypts index to footer SHA1')

def decode_index_entry(enc, pos, methods):
    r=R(enc,pos); bf=unscramble(r.u32()); custom=r.u8()
    cbs = r.u32() if (bf&0x3F)==0x3F else ((bf&0x3F)<<11)
    mi=(bf>>23)&0x3F; method=methods[mi] if mi<len(methods) else 'Unknown'
    off=r.u32() if bf&(1<<31) else r.i64()
    usize=r.u32() if bf&(1<<30) else r.i64()
    off,usize=usize,off
    encrypted=(bf&(1<<22))!=0
    csize=usize
    if mi!=0: csize=r.u32() if bf&(1<<29) else r.i64()
    count=(bf>>6)&0xFFFF
    struct_size=53 + ((4+count*16) if mi!=0 else 0)
    blocks=[]
    if count>0:
        align=16 if encrypted else 1
        start=off+struct_size
        for _ in range(count):
            ln=r.u32(); blocks.append((start,ln)); start += -(-ln//align)*align
    return {'off':off,'usize':usize,'csize':csize,'method':method,'method_idx':mi,
            'encrypted':encrypted,'blocks':blocks,'count':count,'custom':custom,'cbs':cbs,'struct_size':struct_size}

def parse_data_header(fp, off, index_entry, methods):
    fp.seek(off); base=fp.read(48)
    if len(base)<48: raise ValueError('data header truncated')
    stored_csize, usize = struct.unpack_from('<QQ',base,8)
    method_idx=struct.unpack_from('<I',base,24)[0]
    sha=base[28:48]
    blocks=[]; flags=0; cbs=0
    if method_idx!=0:
        if method_idx>=len(methods): raise ValueError(f'unknown compression method index {method_idx}')
        cnt=struct.unpack_from('<I',base,48)[0] if False else None
        bc=fp.read(4); cnt=struct.unpack('<I',bc)[0]
        rawbuf=bytearray()
        for _ in range(cnt):
            rec=fp.read(16)
            if len(rec)!=16: raise ValueError('block table truncated')
            st,en=struct.unpack('<QQ',rec); blocks.append((st,en))
        tail=fp.read(5)
        if len(tail)!=5: raise ValueError('data header flags truncated')
        flags=tail[0]; cbs=struct.unpack_from('<I',tail,1)[0]
        header_size=52+16*cnt+5
    else:
        cnt=0; cbs=0
        tail=fp.read(5)
        if len(tail)!=5: raise ValueError('data header flags truncated')
        flags=tail[0]; cbs=struct.unpack_from('<I',tail,1)[0]
        header_size=53
    # consistency between index entry and data header
    errs=[]
    if index_entry:
        if index_entry['usize']!=usize: errs.append(f"usize index={index_entry['usize']} header={usize}")
        if index_entry['csize']!=stored_csize: errs.append(f"csize index={index_entry['csize']} header={stored_csize}")
        if index_entry['method_idx']!=method_idx: errs.append(f"method index={index_entry['method_idx']} header={method_idx}")
        if index_entry['count']!=cnt: errs.append(f"blockcount index={index_entry['count']} header={cnt}")
        # index block lengths are only lengths; compare end-start
        if len(index_entry['blocks'])==cnt:
            for i,((ist,il),(hst,hen)) in enumerate(zip(index_entry['blocks'],blocks)):
                if il != hen-hst: errs.append(f'block{i} len index={il} header={hen-hst}')
    if errs: raise ValueError('header/index mismatch: '+'; '.join(errs))
    if method_idx==0 and blocks: raise ValueError('method None with blocks')
    return {'stored_csize':stored_csize,'usize':usize,'method_idx':method_idx,'method':methods[method_idx],
            'sha1':sha.hex(),'blocks':blocks,'flags':flags,'cbs':cbs,'header_size':header_size,
            'block_count':cnt}

class Oodle:
    def __init__(self, libpath):
        self.lib=ctypes.CDLL(str(libpath))
        self.fn=self.lib.OodleLZ_Decompress
        self.fn.restype=ctypes.c_ssize_t
        self.fn.argtypes=[ctypes.c_void_p,ctypes.c_ssize_t,ctypes.c_void_p,ctypes.c_ssize_t,
                          ctypes.c_uint,ctypes.c_uint,ctypes.c_uint,ctypes.c_uint64,ctypes.c_size_t,
                          ctypes.c_uint64,ctypes.c_uint64,ctypes.c_void_p,ctypes.c_size_t,ctypes.c_uint]
        try: self.lib.OodleCore_Plugins_SetPrintf(ctypes.c_void_p(0))
        except Exception: pass
        # save pointer types; no need
    def decompress(self, src, dst_len):
        if dst_len==0: return b''
        out=ctypes.create_string_buffer(dst_len+64)
        n=self.fn(src,len(src),out,dst_len,1,1,0,0,0,0,0,None,0,3)
        if n<0 or n!=dst_len:
            raise ValueError(f'oodle decompress failed n={n} expected={dst_len} src={len(src)}')
        return out.raw[:n]

def extract_pak(pakpath, pakname, outdir, extra_keys, oodle, manifest_records, previous_failures):
    pakpath=pathlib.Path(pakpath)
    fp=open(pakpath,'rb'); file_size=os.path.getsize(pakpath)
    footer=parse_footer(fp,file_size)
    if footer['version']!=12: raise ValueError(f"unexpected pak version {footer['version']} (expected 12)")
    fp.seek(footer['index_offset']); idx_raw=fp.read(footer['index_size'])
    if len(idx_raw)!=footer['index_size']: raise ValueError('index truncated')
    key, primary = choose_index_key(fp,footer,idx_raw,extra_keys)
    r=R(primary); mount=r.fstr()
    # primary index layout from Kuro version 12 (same as original tool)
    r.i32(); r.i64(); r.i32(); r.p+=36; r.i32()
    dir_off,dir_size=r.i64(),r.i64(); r.p+=20
    enclen=r.i32(); enc=r.bytes(enclen)
    fp.seek(dir_off); dir_raw=fp.read(dir_size)
    if len(dir_raw)!=dir_size: raise ValueError('directory index truncated')
    dir_dec = aes_dec(key,dir_raw) if footer['encrypted'] else dir_raw
    di=R(dir_dec); dc=di.i32()
    entries=[]; index_records=0; deleted=0
    for _ in range(dc):
        dn=di.fstr(); n=di.i32()
        for _ in range(n):
            fn=di.fstr(); loc=di.i32(); index_records+=1
            if loc>=0: entries.append((mount+dn+fn,loc))
            else: deleted+=1
    paths=collections.Counter()
    for path,_ in entries:
        rel=normalize_path(path); paths[rel]+=1
    duplicate_paths={p:c for p,c in paths.items() if c>1}
    stats={'pak':pakname,'pak_file':str(pakpath),'pak_sha256':sha_file(pakpath),
           'pak_size':file_size,'footer':footer,'index_key_sha256': hashlib.sha256(key).hexdigest() if key else None,
           'index_key_name': 'default' if key==DEFAULT_KEY else next((n for n,k in extra_keys.items() if bytes.fromhex(k)==key), 'unknown'),
           'mount_point':mount,'directory_count':dc,'index_records_total':index_records,
           'deleted_records':deleted,'should_extract':len(entries),'extracted':0,'decompressed':0,
           'written':0,'size_verified':0,'hash_verified':0,'structure_verified':0,
           'binary_nonempty_verified':0,'unknown_format':0,'failed':0,'skipped':0,
           'duplicate_path_count':len(duplicate_paths),'duplicate_paths':duplicate_paths,
           'total_uncompressed_bytes':0,'total_stored_bytes':0,'records':[]}
    errors=[]
    for path,loc in entries:
        rel=normalize_path(path)
        rec={'pak':pakname,'path':path,'relative_path':rel,'type':pathlib.Path(rel).suffix.lower()}
        try:
            ie=decode_index_entry(enc,loc,footer['methods'])
            dh=parse_data_header(fp,ie['off'],ie,footer['methods'])
            rec.update({
                'offset':ie['off'],'method':ie['method'],'method_idx':ie['method_idx'],
                'encrypted':ie['encrypted'],'custom_data':ie['custom'],
                'block_count':ie['count'],'compression_block_size':dh['cbs'],
                'expected_uncompressed_size':dh['usize'],'stored_size':dh['stored_csize'],
                'stored_sha1':dh['sha1'],'index_header_match':True,
            })
            # build blocks from header table (absolute file offsets: off + relative start)
            file_blocks=[]
            for st,en in dh['blocks']:
                if en<st or st<dh['header_size'] or ie['off']+en>file_size:
                    raise ValueError(f'bad block table st={st} en={en} header={dh["header_size"]} off={ie["off"]}')
                blen=en-st; align=16 if ie['encrypted'] else 1
                stored_len=-(-blen//align)*align
                file_blocks.append((ie['off']+st,blen,stored_len))
            if dh['method_idx']==0:
                if dh['stored_csize']!=dh['usize']: raise ValueError('method None csize != usize')
                align=16 if ie['encrypted'] else 1
                stored_len=-(-dh['stored_csize']//align)*align
                # Kuro custom4 unencrypted entries pad the 53-byte data header to 64 bytes
                # (the data starts at the next 16-byte boundary; observed flags=0x10).
                data_base=dh['header_size']
                if (not ie['encrypted']) and (dh['flags'] & 0x10):
                    data_base=((dh['header_size']+15)//16)*16
                if ie['off']+data_base+stored_len>file_size: raise ValueError('method None data out of bounds')
                file_blocks=[(ie['off']+data_base,dh['stored_csize'],stored_len)]
            # read raw stored bytes and verify header SHA1
            raw_parts=[]; raw_for_hash=bytearray(); block_info=[]
            for abs_off,blen,stored_len in file_blocks:
                fp.seek(abs_off); raw=fp.read(stored_len)
                if len(raw)!=stored_len: raise ValueError(f'short read block off={abs_off} want={stored_len} got={len(raw)}')
                raw_parts.append((raw,blen,abs_off,stored_len))
                # stored_csize covers aligned blocks for compressed, or usize bytes for None
                raw_for_hash += raw[:min(stored_len, dh['stored_csize']-len(raw_for_hash))]
                block_info.append({'file_offset':abs_off,'compressed_size':blen,'stored_size':stored_len})
            if len(raw_for_hash)!=dh['stored_csize']:
                # compressed: csize should equal sum stored_len; if not, fall back exact sum check
                raw_for_hash=bytearray()
                for raw,blen,abs_off,stored_len in raw_parts: raw_for_hash+=raw
                if len(raw_for_hash)!=dh['stored_csize']: raise ValueError(f'stored bytes {len(raw_for_hash)} != csize {dh["stored_csize"]}')
            # Observed Kuro v12 header-hash rules:
            #   compressed entries: SHA1(all stored block bytes, aligned, = csize)
            #   method None custom2 (partial AES): SHA1(first 0x800 ciphertext bytes only)
            #   method None custom0: SHA1(raw[:csize]) (padding excluded)
            hash_input = raw_for_hash
            if dh['method_idx']==0 and ie['custom']==2:
                hash_input = raw_for_hash[:min(0x800, len(raw_for_hash))]
            elif dh['method_idx']==0:
                hash_input = raw_for_hash[:dh['stored_csize']]
            sha=hashlib.sha1(hash_input).hexdigest()
            if sha!=dh['sha1']:
                raise ValueError(f'stored SHA1 mismatch got={sha} expected={dh["sha1"]} (hash_input={len(hash_input)})')
            rec['stored_sha1_calculated']=sha
            rec['stored_sha1_verified']=True
            rec['blocks']=block_info
            # decrypt/decompress blocks with encryption prefix across the entry
            remaining = LIMITS.get(ie['custom'])
            if remaining is None: raise ValueError(f'unknown customData {ie["custom"]}')
            out=bytearray()
            if dh['method_idx']==0:
                raw,blen,abs_off,stored_len=raw_parts[0]
                if not ie['encrypted'] or remaining<=0: chunk=raw[:blen]
                else:
                    # prefix encryption across uncompressed data
                    if remaining >= stored_len: chunk=aes_dec(key,raw)[:blen]
                    else:
                        enc_len=int(remaining); chunk=aes_dec(key,raw[:enc_len])[:enc_len]+raw[enc_len:blen]
                out+=chunk
            else:
                bs=dh['cbs'] if dh['cbs']>0 else dh['usize']
                for i,(raw,blen,abs_off,stored_len) in enumerate(raw_parts):
                    if not ie['encrypted'] or remaining<=0: chunk=raw[:blen]
                    elif remaining >= stored_len:
                        chunk=aes_dec(key,raw)[:blen]; remaining-=stored_len
                    else:
                        enc_len=int(remaining)
                        if enc_len%16: raise ValueError(f'partial encrypted prefix not 16-aligned {enc_len}')
                        chunk=aes_dec(key,raw[:enc_len])[:enc_len]+raw[enc_len:blen]; remaining=0
                    expected=min(bs, dh['usize']-i*bs) if dh['block_count']!=1 else dh['usize']
                    if expected<0: raise ValueError('expected block length negative')
                    if dh['method']=='Zlib':
                        try: dec=zlib.decompress(chunk)
                        except Exception as e: raise ValueError(f'zlib decompress failed block {i}: {e}')
                    elif dh['method']=='Oodle':
                        dec=oodle.decompress(chunk,expected)
                    elif dh['method']=='None':
                        dec=chunk
                    else: raise ValueError(f'unsupported compression {dh["method"]}')
                    if len(dec)!=expected: raise ValueError(f'block {i} output {len(dec)} != expected {expected}')
                    out+=dec
            if len(out)!=dh['usize']:
                raise ValueError(f'output size {len(out)} != expected {dh["usize"]}')
            content=bytes(out)
            rec['extracted_size']=len(content); rec['size_verified']=True
            rec['extracted_sha256']=hashlib.sha256(content).hexdigest()
            rec['extracted_sha1']=hashlib.sha1(content).hexdigest()
            # structured content checks for recognizable formats; unverified binaries stay separate
            ext=rec['type']; struct_ok=False; struct_note=''; known_format=True
            if ext=='.js' or ext in ('.ini','.csv','.txt','.xml','.h','.cpp','.tsv'):
                try:
                    if content.startswith(b'\xff\xfe') or content.startswith(b'\xfe\xff'):
                        content.decode('utf-16'); struct_note='utf16-text'
                    else: content.decode('utf-8'); struct_note='utf8-text'
                    struct_ok=bool(content)
                except Exception as e: struct_note='text-error:'+str(e)
            elif ext in ('.json','.uplugin','.uproject'):
                try: json.loads(content.decode('utf-8-sig')); struct_ok=True; struct_note='json-parse'
                except Exception as e: struct_note='json-error:'+str(e)
            elif ext in ('.uasset','.umap'):
                if content[:4]==bytes.fromhex('c1832a9e'): struct_ok=True; struct_note='uasset-magic'
                else: struct_note='unexpected-uasset-magic:'+content[:4].hex()
            elif ext=='.res':
                if content[:4]==bytes.fromhex('2000da27'): struct_ok=True; struct_note='res-magic'
                else: struct_note='unexpected-res-magic:'+content[:4].hex()
            elif ext=='.png':
                try:
                    if not content.startswith(b'\x89PNG\r\n\x1a\n'): raise ValueError('bad png signature')
                    q=8; chunks=[]
                    while q+8<=len(content):
                        ln=struct.unpack_from('>I',content,q)[0]; typ=content[q+4:q+8]; dat=content[q+8:q+8+ln]
                        if q+12+ln>len(content): raise ValueError('png chunk truncated')
                        crc=struct.unpack_from('>I',content,q+8+ln)[0]
                        if (zlib.crc32(typ+dat)&0xffffffff)!=crc: raise ValueError(f'png crc {typ!r}')
                        chunks.append(typ.decode('latin1')); q+=12+ln
                        if typ==b'IEND': break
                    if q!=len(content) or not chunks or chunks[-1]!='IEND': raise ValueError('png length/IEND')
                    struct_ok=True; struct_note='png-crc:'+','.join(chunks[:4])
                except Exception as e: struct_note='png-error:'+str(e)
            elif ext=='.dll':
                try:
                    if content[:2]!=b'MZ': raise ValueError('no MZ')
                    pe=struct.unpack_from('<I',content,0x3c)[0]
                    if content[pe:pe+4]!=b'PE\0\0': raise ValueError('no PE signature')
                    struct_ok=True; struct_note='pe-mz'
                except Exception as e: struct_note='pe-error:'+str(e)
            elif ext in ('.ttf','.otf','.ufont'):
                if content[:4] in (b'\x00\x01\x00\x00',b'OTTO',b'true',b'ttcf'): struct_ok=True; struct_note='font-magic'
                else: struct_note='unexpected-font-magic:'+content[:4].hex()
            elif ext=='.wem':
                if content[:4]==b'RIFF' and content[8:12]==b'WAVE': struct_ok=True; struct_note='riff-wave'
                else: struct_note='unexpected-wem-magic:'+content[:12].hex()
            elif ext=='.bnk':
                if content[:4]==b'BKHD': struct_ok=True; struct_note='bnk-magic'
                else: struct_note='unexpected-bnk-magic:'+content[:4].hex()
            elif ext=='.db':
                if content[:16]==b'SQLite format 3\0': struct_ok=True; struct_note='sqlite-header'
                else: struct_note='unexpected-db-magic:'+content[:16].hex()
            elif ext=='.locres':
                if content[:4]==bytes.fromhex('0e147475'): struct_ok=True; struct_note='locres-magic'
                else: struct_note='unexpected-locres-magic:'+content[:4].hex()
            elif ext in ('.uexp','.ubulk'):
                struct_note='binary-nonempty' if content else 'empty'
            else:
                known_format=False; struct_note='unknown-format-nonempty' if content else 'empty'
            rec['structure_checked']=bool(struct_note); rec['structure_valid']=struct_ok; rec['structure_note']=struct_note
            rec['known_format']=known_format
            if not struct_ok and content: rec['binary_nonempty']=True
            # write file (path safe)
            dest=pathlib.Path(outdir)/'paks'/pakname[:-4]/rel
            dest.parent.mkdir(parents=True,exist_ok=True)
            with open(dest,'wb') as fo: fo.write(content)
            rec['output_path']=str(dest.relative_to(outdir)) if str(dest).startswith(str(outdir)) else str(dest)
            rec['written']=True; rec['status']='ok'; rec['error']=None
            stats['extracted']+=1; stats['decompressed']+=1; stats['written']+=1
            stats['size_verified']+=1; stats['hash_verified']+=1; stats['total_uncompressed_bytes']+=len(content)
            stats['total_stored_bytes']+=dh['stored_csize']
            if struct_ok: stats['structure_verified']+=1
            elif not known_format: stats['unknown_format']+=1
            else: stats['binary_nonempty_verified']+=1
            # previous failure annotation from precomputed old-map
            old=previous_failures.get((pakname,rel))
            if old:
                rec['previous_failure']=old
                rec['fix_method']='apply encryption prefix across all blocks (not one-shot); use official Oodle lib for all codecs; zlib per block'
                rec['final_validation']='PASS (size+stored sha1+decompress)'
            manifest_records.append(rec); stats['records'].append(rec)
        except Exception as e:
            rec['status']='failed'; rec['error']=str(e); rec['written']=False
            stats['failed']+=1; errors.append({'path':rel,'error':str(e)})
            manifest_records.append(rec); stats['records'].append(rec)
    fp.close()
    if stats['failed'] or stats['written']!=stats['should_extract']:
        raise RuntimeError(f"{pakname}: extracted {stats['written']}/{stats['should_extract']} failed={stats['failed']} errors={errors[:5]}")
    return stats

def normalize_path(p):
    p=p.replace('\\','/')
    while p.startswith('../') or p.startswith('/'):
        p=p[3:] if p.startswith('../') else p[1:]
    if p.startswith('./'): p=p[2:]
    if any(x=='..' for x in p.split('/')): raise ValueError(f'unsafe path {p}')
    return p

def sha_file(p):
    h=hashlib.sha256()
    with open(p,'rb') as f:
        for b in iter(lambda:f.read(1<<20),b''): h.update(b)
    return h.hexdigest()

def main():
    ap=argparse.ArgumentParser()
    ap.add_argument('--apk',required=True); ap.add_argument('--out',required=True)
    ap.add_argument('--keys-json',default='data/baseline_provenance/apk38_20261219/external_keys.json')
    ap.add_argument('--oodle-lib',default='scripts/tools/liboo2corelinuxarm64.so.9')
    ap.add_argument('--only-pak',default='')
    a=ap.parse_args()
    root=pathlib.Path(__file__).resolve().parent.parent
    keys_doc=json.load(open(root/a.keys_json,encoding='utf-8')) if pathlib.Path(a.keys_json).exists() else {}
    extra={}
    for pak,info in keys_doc.get('identification',{}).items():
        extra[pak]=info['key_hex']
    # also map all uuid keys? only identified ones required; add all as fallback names
    for k in keys_doc.get('keys',[]): extra.setdefault(k['uuid'],k['key_hex'])
    od=Oodle(root/a.oodle_lib)
    out=pathlib.Path(a.out).resolve(); out.mkdir(parents=True,exist_ok=True)
    apk=pathlib.Path(a.apk)
    apk_info={'size':apk.stat().st_size,'sha256':sha_file(apk)}
    # read APK entries and extract all
    import zipfile
    z=zipfile.ZipFile(apk); zip_bad=z.testzip()
    apk_dir=out/'apk'; apk_dir.mkdir(exist_ok=True)
    for info in z.infolist():
        # extract all entries (including dirs) preserving names
        z.extract(info,apk_dir)
    obb_rel='assets/main.obb.png'; obb_path=apk_dir/obb_rel
    obb_info={'path':obb_rel,'size':obb_path.stat().st_size,'sha256':sha_file(obb_path)}
    zo=zipfile.ZipFile(obb_path); obb_bad=zo.testzip()
    obb_dir=out/'obb'; obb_dir.mkdir(exist_ok=True)
    for info in zo.infolist(): zo.extract(info,obb_dir)
    # manifest check
    pak_dir=obb_dir/'Client/Content/Paks'
    man_lines=[l.strip() for l in (pak_dir/'PakManifest.txt').read_text().splitlines() if l.strip()]
    man_ok=True; pak_infos=[]
    for line in man_lines:
        name,want=line.split(',',1); p=pak_dir/name
        got=hashlib.sha1(p.read_bytes()).hexdigest().upper()
        ok=got==want; man_ok &= ok
        pak_infos.append({'name':name,'size':p.stat().st_size,'sha1':got,'pak_manifest_sha1':want,'sha1_match':ok,'sha256':sha_file(p)})
    if not man_ok: raise RuntimeError('PakManifest SHA1 mismatch')
    # load old failure annotations if present
    olddoc_path=root/'data/baseline_provenance/apk38_20261219/previous_failures.json'
    oldlist=json.load(open(olddoc_path,encoding='utf-8')).get('failures',[]) if olddoc_path.exists() else []
    prev={(x['pak'],x['relative_path']):x for x in oldlist}
    all_records=[]; stats={}
    for pinfo in pak_infos:
        name=pinfo['name']
        if a.only_pak and a.only_pak!=name: continue
        print('extract',name,flush=True)
        st=extract_pak(pak_dir/name,name,out,extra,od,all_records,prev)
        stats[name]=st
        print(' ',name,{k:st[k] for k in ['index_records_total','should_extract','written','failed','size_verified','hash_verified','structure_verified','unknown_format','duplicate_path_count']},flush=True)
    slim_stats={}
    for pn,st in stats.items():
        slim={k:v for k,v in st.items() if k!='records'}
        slim['unverified_binary_count']=st['should_extract']-st['structure_verified']-st['unknown_format']
        slim_stats[pn]=slim
    manifest={'generated_by':'scripts/apk38_extract.py','apk':apk_info,'apk_zip_bad':zip_bad,'obb':obb_info,
              'obb_zip_bad':obb_bad,'pak_manifest_ok':man_ok,'paks':pak_infos,'pak_stats':slim_stats,
              'files_manifest':'files_manifest.jsonl.gz','files_count':len(all_records),
              'dedupe':'none; each pak path written once; duplicates counted/failed if any',
              'notes':'all checks strict; exit nonzero if any extraction failure'}
    json.dump(manifest,open(out/'extraction_manifest.json','w',encoding='utf-8'),ensure_ascii=False,indent=1)
    # write complete per-file manifest jsonl gz
    import gzip as _gzip
    with open(out/'files_manifest.jsonl.gz','wb') as rawfg:
      with _gzip.GzipFile(fileobj=rawfg,mode='wb',mtime=0) as fg:
        for r in all_records: fg.write((json.dumps(r,ensure_ascii=False,sort_keys=True)+'\n').encode('utf-8'))
    print('DONE files',len(all_records),'paks',len(stats),'out',out)

if __name__=='__main__': main()
