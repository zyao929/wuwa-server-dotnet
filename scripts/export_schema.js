'use strict';
// Regenerates ProtocolData/protocol_schema.json from protocol_final.proto + protocol_final.tsv.
// Usage: node scripts/export_schema.js [node_proto_dir] [protocol_dir]
//   node_proto_dir defaults to the Node reference server's src dir (needs protobufjs + proto.js).
const fs = require('fs'), path = require('path');
const ROOT = path.resolve(__dirname, '..');
const nodeSrc = process.argv[2] || process.env.WUWA_NODE_REF || '/root/游戏/audit_38_server_20261218/鸣潮3.8私服_服务端_2026-11-18/1_服务端代码/src';
const protoDir = process.argv[3] || path.join(ROOT, 'ProtocolData');
process.env.WUWA_PROTO = path.join(protoDir, 'protocol_final.proto');
process.env.WUWA_MESSAGES = path.join(protoDir, 'protocol_final.tsv');
const proto = require(path.join(nodeSrc, 'proto'));
const loaded = proto.load();
loaded.root.resolveAll();
const types = {}, enums = {}, messages = {}, seen = new Set();
function addType(T) {
  if (!T || seen.has(T.fullName)) return; seen.add(T.fullName);
  const fields = [];
  for (const f of T.fieldsArray) {
    const kind = f.resolvedType ? (f.resolvedType.values ? 'enum' : 'message') : 'scalar';
    fields.push({ name: f.name, id: f.id, type: f.type, rule: f.rule || null, map: !!f.map, keyType: f.keyType || null, kind, ref: f.resolvedType ? f.resolvedType.fullName : null });
    if (f.resolvedType && !f.resolvedType.values) addType(f.resolvedType);
    else if (f.resolvedType && f.resolvedType.values) enums[f.resolvedType.fullName] = f.resolvedType.values;
  }
  types[T.fullName] = { name: T.name, fields };
}
for (const [id] of proto.idToName) {
  const T = proto.typeOf(id); if (!T) continue;
  messages[String(id)] = T.fullName; addType(T);
}
const out = path.join(protoDir, 'protocol_schema.json');
fs.writeFileSync(out, JSON.stringify({ messages, types, enums }));
console.log('schema written:', out, Object.keys(messages).length, 'messages,', Object.keys(types).length, 'types');
