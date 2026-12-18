'use strict';
// Kuro wire 帧编解码 —— 依据报告 §3.2（pcap 对齐的实测格式）
//
//  Request / Response / Exception（头 16 字节）
//    0  3  len    u24 LE，= 整帧长度 - 3
//    3  1  type   1=Request 2=Response 3=Exception
//    4  4  seq    u32 LE
//    8  2  rpcId  u16 LE，请求/响应必须原样回带
//    10 2  msgId  u16 LE
//    12 4  crc    u32 LE，payload 的 IEEE CRC32（CrcCheckDisable 下接受 0）
//    16 -  payload  protobuf
//
//  Push / Notify（头 14 字节，无 rpcId）
//    0  3  len    u24 LE
//    3  1  type   = 4
//    4  4  seq    u32 LE
//    8  2  msgId  u16 LE
//    10 4  crc    u32 LE
//    14 -  payload
//
// 两条致命细节（报告原文）：
//   1) type=3 是 Exception，不是通知；通知必须用 4，否则客户端把 msgId 当 errorCode
//   2) Push 头 14 字节、其余 16 字节；头长度判错 = 全流错位

const TYPE_REQUEST = 1;
const TYPE_RESPONSE = 2;
const TYPE_EXCEPTION = 3;
const TYPE_PUSH = 4;

const HDR_LEN = { 1: 16, 2: 16, 3: 16, 4: 14 };

// ---- IEEE CRC32（与 zlib.crc32 一致）----
let T = null;
function table() {
  if (T) return T;
  T = new Uint32Array(256);
  for (let i = 0; i < 256; i++) {
    let c = i;
    for (let k = 0; k < 8; k++) c = c & 1 ? (c >>> 1) ^ 0xEDB88320 : c >>> 1;
    T[i] = c >>> 0;
  }
  return T;
}
function crc32(buf) {
  const t = table();
  let c = 0xFFFFFFFF;
  for (let i = 0; i < buf.length; i++) c = (t[(c ^ buf[i]) & 0xff] ^ (c >>> 8)) >>> 0;
  return (c ^ 0xFFFFFFFF) >>> 0;
}

function headerSize(type) {
  const h = HDR_LEN[type];
  if (!h) throw new Error(`未知帧类型 ${type}`);
  return h;
}

// ---- 编码 ----
function encodeFrame({ type, seq = 0, rpcId = 0, msgId = 0, payload = Buffer.alloc(0), crc = null, crcForce = null }) {
  const hdr = headerSize(type);
  const body = Buffer.isBuffer(payload) ? payload : Buffer.from(payload);
  const total = 3 + hdr + body.length;
  const out = Buffer.alloc(total);
  out.writeUIntLE(total - 3, 0, 3);      // u24 LE
  out[3] = type;
  out.writeUInt32LE(seq >>> 0, 4);
  if (hdr === 16) {
    out.writeUInt16LE(rpcId & 0xffff, 8);
    out.writeUInt16LE(msgId & 0xffff, 10);
  } else {
    out.writeUInt16LE(msgId & 0xffff, 8);
  }
  const c = crcForce !== null ? (crcForce >>> 0) : (crc !== null ? (crc >>> 0) : crc32(body));
  out.writeUInt32LE(c, hdr === 16 ? 12 : 10);
  body.copy(out, 3 + hdr);
  return out;
}

// ---- 解码单帧 ----
function decodeFrame(buf) {
  if (buf.length < 4) return null;
  const len = buf.readUIntLE(0, 3);
  const total = len + 3;
  if (buf.length < total) return null;
  const type = buf[3];
  const hdr = HDR_LEN[type];
  if (!hdr) throw new Error(`未知帧类型 ${type}（len=${len}）`);
  if (len < hdr) throw new Error(`len=${len} 小于头长 ${hdr}`);
  const seq = buf.readUInt32LE(4);
  let rpcId = 0, msgId = 0, crc = 0;
  if (hdr === 16) {
    rpcId = buf.readUInt16LE(8);
    msgId = buf.readUInt16LE(10);
    crc = buf.readUInt32LE(12);
  } else {
    msgId = buf.readUInt16LE(8);
    crc = buf.readUInt32LE(10);
  }
  const payload = buf.subarray(3 + hdr, total);
  return { type, seq, rpcId, msgId, crc, payload, total, len };
}

// ---- 流式解析（KCP 是流，需按 len 切帧）----
class FrameParser {
  constructor(opts = {}) {
    this.buf = Buffer.alloc(0);
    this.disableCrc = !!opts.disableCrc;
    this.seenCrc;                // undefined = 尚未判定
    this.stats = { frames: 0, crcOk: 0, crcBad: 0 };
  }
  push(chunk) {
    this.buf = this.buf.length ? Buffer.concat([this.buf, chunk]) : chunk;
    const out = [];
    for (;;) {
      if (this.buf.length < 4) break;
      const len = this.buf.readUIntLE(0, 3);
      const total = len + 3;
      if (len < 10 || len > 0xFFFFF) {           // 明显非法：丢一个字节重新对齐
        this.buf = this.buf.subarray(1);
        continue;
      }
      if (this.buf.length < total) break;
      let f;
      try { f = decodeFrame(this.buf.subarray(0, total)); }
      catch (e) { this.buf = this.buf.subarray(1); continue; }
      this.buf = this.buf.subarray(total);
      // CRC 判定：客户端可能在 CrcCheckDisable 下发 0
      const real = crc32(f.payload);
      if (f.crc === 0) { this.stats.crcOk++; f.crcValid = true; f.crcZero = true; }
      else if (f.crc === real) { this.stats.crcOk++; f.crcValid = true; }
      else { this.stats.crcBad++; f.crcValid = false; }
      if (this.seenCrc === undefined && f.crc !== 0) this.seenCrc = f.crcValid;
      this.stats.frames++;
      out.push(f);
    }
    return out;
  }
}

module.exports = {
  encodeFrame, decodeFrame, FrameParser, crc32, headerSize,
  TYPE_REQUEST, TYPE_RESPONSE, TYPE_EXCEPTION, TYPE_PUSH, HDR_LEN,
};
