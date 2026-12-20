'use strict';
// Independent second extraction path: parse every real-client decode() branch and compare to encode() manifest.
// Usage: node scripts/proto_decode_crosscheck_3_8_1.js --protocol-js <Protocol.js> --manifest <client_protocol_3_8_1.json> --out <decode_crosscheck.json>
const fs = require('fs'), path = require('path'), crypto = require('crypto'), Module = require('module');
const args = {};
for (let i = 2; i < process.argv.length; i += 2) args[process.argv[i].replace(/^--/, '')] = process.argv[i + 1];
if (!args['protocol-js'] || !args.manifest || !args.out) {
  console.error('usage: node scripts/proto_decode_crosscheck_3_8_1.js --protocol-js <Protocol.js> --manifest <manifest.json> --out <report.json>');
  process.exit(2);
}
const protoPath = path.resolve(args['protocol-js']);
const protoRoot = path.resolve(__dirname, '..', 'tools', 'node_ref_client', 'node_modules', 'protobufjs');
const origLoad = Module._load;
Module._load = function (request) {
  if (request === 'protobuf') return origLoad(protoRoot, module, false);
  return origLoad.apply(this, arguments);
};
const P = require(protoPath);
const proto = P.Aki.Protocol;
const manifestPath = path.resolve(args.manifest);
const M = JSON.parse(fs.readFileSync(manifestPath, 'utf8'));
const SCALAR_WIRE = { int32:0, int64:0, uint32:0, uint64:0, sint32:0, sint64:0, bool:0, string:2, bytes:2,
  float:5, double:1, fixed32:5, fixed64:1, sfixed32:5, sfixed64:1 };
const sha = p => crypto.createHash('sha256').update(fs.readFileSync(p)).digest('hex');
const esc = s => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

function extractDecode(Msg) {
  const dec = Msg.decode.toString();
  // Outer branch markers: switch(i>>>3) cases and if/ternary (i>>>3==N), scientific tags included.
  const markers = [];
  for (const m of dec.matchAll(/(?:case (\d+(?:e\d+)?):|i>>>3==(\d+(?:e\d+)?))/g)) {
    markers.push({ index: m.index, end: m.index + m[0].length, number: Number(m[1] || m[2]) });
  }
  const names = [...new Set([...dec.matchAll(/(?<![\w$])n\.([\w$]+)/g)].map(m => m[1]))];
  const fields = {};
  for (const name of names) {
    const nm = esc(name);
    const occ = new RegExp('(?<![\\w$])n\\.' + nm + '(?=[=.\\[])').exec(dec);
    if (!occ) continue;
    let marker = null;
    for (const x of markers) { if (x.index < occ.index) marker = x; else break; }
    if (!marker) { fields[name] = { unresolved: true, reason: 'no outer branch marker (i>>>3/case)' }; continue; }
    const mi = markers.indexOf(marker);
    const body = dec.slice(marker.end, mi + 1 < markers.length ? markers[mi + 1].index : dec.length);
    const wireTypes = new Set();
    let kind = 'scalar'; let unresolved = null;
    const owns = new RegExp('(?<![\\w$])n\\.' + nm + '===').test(body);
    if (owns && /for\(|switch\(/.test(body)) {
      wireTypes.add(2); kind = 'map';
    } else if (/\.push\(\$root\./.test(body) || /=\$root\.[^;]+\.decode\(t,t\.uint32\(\)\)/.test(body)) {
      wireTypes.add(2); kind = 'message';
    } else if (/2==\(7&i\)/.test(body)) {
      wireTypes.add(2);
      const r = body.match(/t\.(int32|int64|uint32|uint64|sint32|sint64|bool|string|bytes|float|double|fixed32|fixed64|sfixed32|sfixed64)\(/);
      if (r && SCALAR_WIRE[r[1]] !== undefined) wireTypes.add(SCALAR_WIRE[r[1]]); else unresolved = 'packed repeated reader not recognized';
      kind = 'repeated-packed';
    } else {
      let r = body.match(new RegExp('(?<![\\w$])n\\.' + nm + '(?:\\.push\\(|=)t\\.(\\w+)\\('));
      if (!r) r = body.match(/\.push\(t\.(\w+)\(/);
      if (r && SCALAR_WIRE[r[1]] !== undefined) { wireTypes.add(SCALAR_WIRE[r[1]]); kind = /\.push\(/.test(body) ? 'repeated-scalar' : 'scalar'; }
      else unresolved = r ? ('unknown decode reader ' + r[1]) : 'decode reader not recognized';
    }
    if (unresolved) fields[name] = { unresolved: true, reason: unresolved, fieldNumber: marker.number };
    else fields[name] = { fieldNumber: marker.number, wireTypes: [...wireTypes].sort((a,b)=>a-b), kind };
  }
  return fields;
}

const types = {};
const walk = (o, prefix, seen) => {
  if (!o || seen.has(o)) return; seen.add(o);
  for (const k of Object.keys(o)) {
    const v = o[k];
    if (v && typeof v.encode === 'function') types[prefix + k] = extractDecode(v);
    else if (v && typeof v === 'object' && !Array.isArray(v) && Object.keys(v).some(x => v[x] && typeof v[x].encode === 'function')) walk(v, prefix + k + '.', seen);
  }
};
walk(proto, '', new Set());
const perType = {}; const issues = []; const encodeCounts = {};
let encodeFields = 0, decodeFields = 0, encodeOnly = 0, decodeOnly = 0, wireMismatch = 0, nameMismatch = 0, decodeUnresolved = 0, duplicateDecodeFieldNumbers = 0;
for (const [type, efs] of Object.entries(M.fields)) {
  encodeCounts[type] = efs.length; encodeFields += efs.length;
  const d = types[type] || {};
  const df = Object.entries(d).filter(([, x]) => !x.unresolved);
  const du = Object.entries(d).filter(([, x]) => x.unresolved);
  decodeFields += df.length; decodeUnresolved += du.length;
  const em = new Map(efs.map(f => [f.fieldNumber, f]));
  const dm = new Map(); const dup = [];
  for (const [name, x] of df) { if (dm.has(x.fieldNumber)) dup.push({ fieldNumber: x.fieldNumber, first: dm.get(x.fieldNumber).name, second: name }); dm.set(x.fieldNumber, { ...x, name }); }
  duplicateDecodeFieldNumbers += dup.length;
  const eOnly = [], dOnly = [], wm = [], nm = [];
  for (const [n, f] of em) {
    if (!dm.has(n)) { eOnly.push({ fieldNumber: n, fieldName: f.name, fieldType: f.type }); continue; }
    const x = dm.get(n);
    if (x.name !== f.name) nm.push({ fieldNumber: n, encodeName: f.name, decodeName: x.name });
    if (f.wireType !== undefined && !x.wireTypes.includes(f.wireType)) wm.push({ fieldNumber: n, fieldName: f.name, encodeWireType: f.wireType, decodeWireTypes: x.wireTypes });
  }
  for (const [n, x] of dm) if (!em.has(n)) dOnly.push({ fieldNumber: n, decodeName: x.name, decodeKind: x.kind });
  encodeOnly += eOnly.length; decodeOnly += dOnly.length; wireMismatch += wm.length; nameMismatch += nm.length;
  for (const u of du) issues.push({ type, check:'decodeUnresolved', fieldName:u[0], fieldNumber:u[1].fieldNumber, reason:u[1].reason });
  for (const x of eOnly) issues.push({ type, check:'encodeOnly', ...x });
  for (const x of dOnly) issues.push({ type, check:'decodeOnly', ...x });
  for (const x of wm) issues.push({ type, check:'wireTypeMismatch', ...x });
  for (const x of nm) issues.push({ type, check:'fieldNameMismatch', ...x });
  for (const x of dup) issues.push({ type, check:'duplicateDecodeFieldNumber', ...x });
  perType[type] = { encodeFieldCount: efs.length, decodeFieldCount: df.length, encodeOnly: eOnly, decodeOnly: dOnly,
    wireTypeMismatches: wm, fieldNameMismatches: nm, duplicateDecodeFieldNumbers: dup, decodeUnresolved: du.map(([n,x])=>({fieldName:n,...x})) };
}
const report = {
  schema: 'proto_decode_crosscheck_3_8_1.v1', extractorVersion: '2026-12-20-r2',
  sources: { protocolJs: { path: protoPath, sha256: sha(protoPath) }, manifest: { path: manifestPath, sha256: sha(manifestPath) },
             script: { path: path.resolve(__filename), sha256: sha(__filename) } },
  counts: { messageTypesCompared: Object.keys(M.fields).length, decodeTypesParsed: Object.keys(types).length,
            encodeFields, decodeFields, encodeOnly, decodeOnly, wireTypeMismatches: wireMismatch,
            fieldNameMismatches: nameMismatch, duplicateDecodeFieldNumbers, decodeUnresolved },
  passed: issues.length === 0 && Object.keys(types).length === Object.keys(M.fields).length,
  issues, perType,
};
fs.mkdirSync(path.dirname(path.resolve(args.out)), { recursive: true });
fs.writeFileSync(path.resolve(args.out), JSON.stringify(report), 'utf8');
console.log(JSON.stringify({ passed: report.passed, counts: report.counts, issueCount: issues.length }, null, 2));
process.exit(report.passed ? 0 : 1);
