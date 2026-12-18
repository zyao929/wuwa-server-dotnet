'use strict';
// ���� protocol_final.proto��5500 ���ͣ�����¶ MsgID -> Type ӳ��
const fs = require('fs');
const path = require('path');
const protobuf = require('protobufjs');

const PROTO_PATH = process.env.WUWA_PROTO ||
  path.resolve(__dirname, '../../protocol/protocol_final.proto');
const MESSAGES_TSV = process.env.WUWA_MESSAGES ||
  path.resolve(__dirname, '../../protocol/protocol_final.tsv');

let root = null;
let ns = null;
const idToName = new Map();   // MsgID -> proto type name
const nameToType = new Map(); // proto type name -> Type

function load() {
  const code = fs.readFileSync(PROTO_PATH, 'utf8');
  const parsed = protobuf.parse(code);
  root = parsed.root || parsed;
  ns = root.lookup('Aki.Protocol');
  if (!ns) throw new Error('Aki.Protocol namespace not found');

  // MsgID ����protocol_final.tsv (MsgID / Kind / Message / ...)
  const lines = fs.readFileSync(MESSAGES_TSV, 'utf8').split('\n').slice(1).filter(Boolean);
  const missing = [];
  for (const line of lines) {
    const c = line.split('\t');
    const id = Number(c[0]);
    const msgName = c[2];
    // proto ����Ϣ�������Ϸ�����$ -> _D, . -> _N_��
    const protoName = String(msgName).replace(/\$/g, '_D').replace(/\./g, '_N_');
    idToName.set(id, protoName);
    // ���� MsgID �� proto ��ȱʧ�������˻����������������������״�
    let t = null;
    try { t = ns.lookupType(protoName); } catch { t = null; }
    // tsv 里的消息名可能与 proto 里的大小写不一致（如 jgs vs Jgs），做一次首字母大写回退
    if (!t) {
      const cap = protoName.charAt(0).toUpperCase() + protoName.slice(1);
      const low = protoName.charAt(0).toLowerCase() + protoName.slice(1);
      // 小写优先：proto 里绝大多数消息是小写形式（如 IC_ → iC_），大写多为 tsv 记录问题
      for (const alt of [low, cap]) {
        try { t = ns.lookupType(alt); } catch { t = null; }
        if (t) break;
      }
    }
    // 若命中的类型没有任何字段，而大小写变体有字段，取有字段的那个
    // （主 proto 里存在 IC_ {} 这类空壳，会遮蔽真正的 iC_）
    if (t && Object.keys(t.fields || {}).length === 0) {
      const cap2 = protoName.charAt(0).toUpperCase() + protoName.slice(1);
      const low2 = protoName.charAt(0).toLowerCase() + protoName.slice(1);
      for (const alt of [low2, cap2]) {
        if (alt === protoName) continue;
        let t2 = null;
        try { t2 = ns.lookupType(alt); } catch { t2 = null; }
        if (t2 && Object.keys(t2.fields || {}).length > 0) { t = t2; break; }
      }
    }
    if (t) nameToType.set(protoName, t);
    else missing.push(protoName);
  }
  if (missing.length) console.warn(`[proto] ${missing.length} 个 MsgID 在 proto 中缺失，示例: ${missing.slice(0,5).join(',')}`);
  return { root, ns, idToName, nameToType, missing };
}

function typeOf(MsgID) {
  const n = idToName.get(MsgID);
  return n ? nameToType.get(n) : undefined;
}

function encode(MsgID, obj) {
  const T = typeOf(MsgID);
  if (!T) throw new Error(`no proto type for MsgID ${MsgID}`);
  return T.encode(T.fromObject(obj || {})).finish();
}

function decode(MsgID, buf) {
  const T = typeOf(MsgID);
  if (!T) throw new Error(`no proto type for MsgID ${MsgID}`);
  return T.toObject(T.decode(buf), { longs: Number, enums: Number, defaults: true });
}

module.exports = { load, typeOf, encode, decode, idToName, nameToType,
  get ns() { return ns; }, stats: () => ({ ids: idToName.size, types: nameToType.size }) };
