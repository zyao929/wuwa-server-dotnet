'use strict';
// 3.8.1 LIVE client protocol extractor (extractor version 2026-12-20-r2).
// Usage: node scripts/proto_extract_3_8_1.js --protocol-js <Protocol.js> --netdefine-js <NetDefine.js> --out <manifest.json>
// The generated static Protocol.js expects require("protobuf"); resolve it to the vendored protobufjs in this repo.
const fs = require('fs'), path = require('path'), crypto = require('crypto'), Module = require('module');
const args = {};
for (let i = 2; i < process.argv.length; i += 2) args[process.argv[i].replace(/^--/, '')] = process.argv[i + 1];
if (!args['protocol-js'] || !args['netdefine-js'] || !args.out) {
  console.error('usage: node scripts/proto_extract_3_8_1.js --protocol-js <Protocol.js> --netdefine-js <NetDefine.js> --out <manifest.json>');
  process.exit(2);
}
const protoPath = path.resolve(args['protocol-js']);
const netPath = path.resolve(args['netdefine-js']);
const protoRoot = path.resolve(__dirname, '..', 'tools', 'node_ref_client', 'node_modules', 'protobufjs');
const origLoad = Module._load;
Module._load = function (request, parent, isMain) {
  if (request === 'protobuf') return origLoad(protoRoot, module, false);
  return origLoad.apply(this, arguments);
};
const P = require(protoPath);
const ND = require(netPath);
const proto = P.Aki.Protocol;
const SCALARS = new Set(['int32','int64','uint32','uint64','sint32','sint64','bool','string','bytes','float','double','fixed32','fixed64','sfixed32','sfixed64']);
function sha(p) { return crypto.createHash('sha256').update(fs.readFileSync(p)).digest('hex'); }
function extract(Msg) {
  const enc = Msg.encode.toString();
  const dec = Msg.decode.toString();
  const decType = new Map();
  let m;
  const dre = /case (\d+):([\s\S]{0,300}?)(?:break;|default;)/g;
  while ((m = dre.exec(dec)) !== null) {
    const tag = +m[1], b = m[2];
    let t = null;
    const s1 = b.match(/=\s*t\.(\w+)\(\)/); if (s1) t = s1[1];
    const s2 = b.match(/=\s*([\w$]+(?:\.[\w$]+)*)\.decode\(t,t\.uint32\(\)\)/); if (s2) t = s2[1];
    if (t) decType.set(tag, t);
  }
  const F = new Map();
  const put = (name, wireKey, req) => {
    if (!name || typeof name !== 'string') return;
    if (!Number.isFinite(wireKey) || wireKey <= 0) return;
    const existing = F.get(name);
    const fieldNumber = wireKey >> 3;
    if (existing && existing.fieldNumber > 0) return;
    F.set(name, Object.assign({ name, wireKey, fieldNumber, wireType: wireKey & 7 }, req));
  };
  const TAG = '(\\d+(?:e\\d+)?)';
  const MSG = '([\\w$]+(?:\\.[\\w$]+)*)';
  const OBJ = '([\\w$]+)';
  // map<key, scalar>
  let re = new RegExp('e\\.uint32\\(' + TAG + '\\)\\.fork\\(\\)\\.uint32\\((?:8|10)\\)\\.([\\w$]+)\\((' + OBJ + ')\\[([\\w$]+)\\]\\)\\.uint32\\((?:16|18)\\)\\.([\\w$]+)\\(t\\.(' + OBJ + ')\\[', 'g');
  while ((m = re.exec(enc)) !== null) put(m[7], +m[1], { type: 'map', repeated: false, map: true, keyType: m[2], valueType: m[6], mapValueKind: 'scalar' });
  // map<key, message>
  re = new RegExp('e\\.uint32\\(' + TAG + '\\)\\.fork\\(\\)\\.uint32\\((?:8|10)\\)\\.([\\w$]+)\\((' + OBJ + ')\\[([\\w$]+)\\]\\),\\$root\\.Aki\\.Protocol\\.' + MSG + '\\.encode\\(t\\.(' + OBJ + ')\\[', 'g');
  while ((m = re.exec(enc)) !== null) put(m[7], +m[1], { type: 'map', repeated: false, map: true, keyType: m[2], valueType: m[6], mapValueKind: 'message' });
  // repeated message
  re = new RegExp('t\\.([\\w$]+)\\)for\\([^)]{0,140}\\)\\$root\\.Aki\\.Protocol\\.' + MSG + '\\.encode\\(t\\.\\1\\[[\\w$]+\\],e\\.uint32\\(' + TAG + '\\)\\.fork\\(\\)', 'g');
  while ((m = re.exec(enc)) !== null) put(m[1], +m[3], { type: m[2], repeated: true, map: false });
  // repeated scalar, non-packed
  re = new RegExp('t\\.([\\w$]+)\\)for\\([^)]{0,140}\\)e\\.uint32\\(' + TAG + '\\)\\.([\\w$]+)\\(t\\.\\1\\[[\\w$]+\\]\\)', 'g');
  while ((m = re.exec(enc)) !== null) put(m[1], +m[2], { type: m[3], repeated: true, map: false });
  // repeated scalar, packed
  re = new RegExp('t\\.([\\w$]+)\\)\\{e\\.uint32\\(' + TAG + '\\)\\.fork\\(\\);for\\([^)]{0,140}\\)e\\.([\\w$]+)\\(t\\.\\1\\[[\\w$]+\\]\\)', 'g');
  while ((m = re.exec(enc)) !== null) put(m[1], +m[2], { type: m[3], repeated: true, map: false });
  // singular message
  re = new RegExp('t\\.([\\w$]+)&&\\$root\\.Aki\\.Protocol\\.' + MSG + '\\.encode\\(t\\.\\1,e\\.uint32\\(' + TAG + '\\)\\.fork\\(\\)\\)', 'g');
  while ((m = re.exec(enc)) !== null) put(m[1], +m[3], { type: m[2], repeated: false, map: false });
  // singular scalar
  re = new RegExp('t\\.([\\w$]+)&&e\\.uint32\\(' + TAG + '\\)\\.([\\w$]+)\\(t\\.\\1\\)', 'g');
  while ((m = re.exec(enc)) !== null) put(m[1], +m[2], { type: m[3], repeated: false, map: false });
  // fallback: capture names from the encoded object that none of the patterns matched
  re = /[,;(]t\.([\w$]+)[&)}]/g;
  while ((m = re.exec(enc)) !== null) if (!F.has(m[1]) && m[1] !== 'e' && m[1] !== 'o') F.set(m[1], { name:m[1], wireKey:-1, fieldNumber:-1, wireType:-1, type:'?', repeated:false, map:false });
  for (const f of F.values()) {
    if (f.fieldNumber > 0) {
      if (f.type === '?') { const t = decType.get(f.wireKey); if (t) f.type = t; }
      if (f.type === '?' || !f.type) f.unresolved = true;
    } else f.unresolved = true;
  }
  return [...F.values()].sort((a,b) => (a.fieldNumber<0?1:a.fieldNumber) - (b.fieldNumber<0?1:b.fieldNumber) || a.name.localeCompare(b.name));
}
const types = {};
const unresolved = [];
const walk = (o, prefix, seen) => {
  if (!o || seen.has(o)) return;
  seen.add(o);
  for (const k of Object.keys(o)) {
    const v = o[k];
    if (v && typeof v.encode === 'function') {
      const name = prefix + k;
      const fsx = extract(v);
      types[name] = fsx;
      for (const f of fsx) if (f.unresolved) unresolved.push({ message: name, field: f.name, reason: 'extractor did not resolve wire key/type' });
    } else if (v && typeof v === 'object' && !Array.isArray(v)) {
      // recurse only into namespace objects; enum objects have no encode-bearing children
      const childHasMessage = Object.keys(v).some(x => v[x] && typeof v[x].encode === 'function');
      if (childHasMessage) walk(v, prefix + k + '.', seen);
    }
  }
};
walk(proto, '', new Set());
const enumValues = {};
for (const [k, v] of Object.entries(proto)) {
  if (!v || typeof v !== 'object' || typeof v.encode === 'function') continue;
  const vals = {};
  for (const [ek, ev] of Object.entries(v)) if (typeof ev === 'number') vals[ek] = ev;
  if (Object.keys(vals).length > 0 && !Object.keys(v).some(x => v[x] && typeof v[x].encode === 'function')) enumValues[k] = vals;
}
const md = ND.messageDefine || {};
const messageDefine = {};
for (const [id, fn] of Object.entries(md)) {
  // Recover the actual path by identity, including namespaced children.
  let full = null;
  const find = (o, prefix, target) => {
    for (const k of Object.keys(o)) {
      const v = o[k];
      if (v === target) { full = prefix + k; return true; }
      if (v && typeof v === 'object' && !Array.isArray(v) && find(v, prefix + k + '.', target)) return true;
    }
    return false;
  };
  find(proto, '', fn);
  if (!full) throw new Error('cannot resolve messageDefine type for MsgID ' + id);
  messageDefine[String(id)] = full;
}
const kinds = {};
for (const [name, arr] of Object.entries({
  Request: ND.RequestMessageIds || [], Response: ND.ResponseMessageIds || [],
  Notify: ND.NotifyMessageIds || [], Push: ND.PushMessageIds || []
})) for (const id of arr) (kinds[String(id)] ||= []).push(name);
const out = {
  schema: 'client_protocol_3_8_1.v1', extractorVersion: '2026-12-20-r2',
  sources: {
    protocolJs: { path: protoPath, sha256: sha(protoPath) },
    netDefineJs: { path: netPath, sha256: sha(netPath) },
    extractor: { path: path.resolve(__filename), sha256: sha(__filename) }
  },
  counts: { messageTypes: Object.keys(types).length, fieldTypes: Object.values(types).reduce((n,a)=>n+a.length,0),
            messageDefine: Object.keys(messageDefine).length, enums: Object.keys(enumValues).length,
            enumValues: Object.values(enumValues).reduce((n,a)=>n+Object.keys(a).length,0), unresolved: unresolved.length },
  messageDefine, kinds, fields: types, enums: enumValues, unresolved
};
fs.mkdirSync(path.dirname(path.resolve(args.out)), { recursive: true });
fs.writeFileSync(path.resolve(args.out), JSON.stringify(out), 'utf8');
console.log(JSON.stringify(out.counts, null, 2));
fs.writeFileSync(path.resolve(args.out).replace(/\.json$/, '.unresolved.json'), JSON.stringify(unresolved, null, 2));
