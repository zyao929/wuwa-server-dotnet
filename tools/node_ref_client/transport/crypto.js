'use strict';
// 会话加密层 —— 依据报告 §3.3（pcap 实测）
//
//  会话建立：RSA PKCS#1 v1.5（DER 公钥内嵌客户端），padded size = 256（2048-bit）
//  载荷加密：AES-256-ECB，16 字节块，key 32 字节（由 RSA 下发）
//  帧扰动：  每帧在 xor_point = seq_no % length 处异或 key[seq_no % 32]
//  帧 CRC：  IEEE CRC32(payload)（见 wire.js）
//
// 与 libUE4.so 反汇编一致的部分：
//   FRsaEncryption::{InitClientPrivateKey, InitServerPublicKey, DecryptBuffer}
//   FAesEncryption::{SetKey, AESEncryptDataWithPkcs7Padding, AESDecryptDataWithPkcs7Padding, Mix}
//   FKuroNetEncryption::SetTypeAndKey(EMessageEncryptionType, key, ...)  type 0 = AES
//
// 关键顺序（错了整帧乱码）：
//   加密 = AES-256-ECB(PKCS7) → 再扰动
//   解密 = 先反扰动 → 再 AES-256-ECB 解填充

const crypto = require('crypto');

const RSA_PADDED_SIZE = 256;   // PKCS#1 v1.5，2048-bit
const AES_KEY_LEN = 32;        // AES-256

// ---------------- RSA ----------------
function generateServerKeyPair() {
  // 客户端内置的是私钥（InitClientPrivateKey），服务端持有的是与之配对的公钥。
  // 这里生成一对用于自测/演示；真实部署需注入客户端 libUE4.so 内嵌公钥。
  const { publicKey, privateKey } = crypto.generateKeyPairSync('rsa', {
    modulusLength: 2048,
    publicKeyEncoding: { type: 'spki', format: 'der' },
    privateKeyEncoding: { type: 'pkcs8', format: 'der' },
  });
  return { publicKeyDer: publicKey, privateKeyDer: privateKey };
}

function rsaPublicFromDer(der) {
  return crypto.createPublicKey({ key: der, format: 'der', type: 'spki' });
}
function rsaPrivateFromDer(der) {
  return crypto.createPrivateKey({ key: der, format: 'der', type: 'pkcs8' });
}

// 服务端视角：用客户端公钥加密 32B AES key，产出 256B
function rsaWrapKey(publicKey, aesKey) {
  if (aesKey.length !== AES_KEY_LEN) throw new Error(`AES key 必须是 ${AES_KEY_LEN} 字节`);
  const out = crypto.publicEncrypt({ key: publicKey, padding: crypto.constants.RSA_PKCS1_PADDING }, aesKey);
  if (out.length !== RSA_PADDED_SIZE) throw new Error(`RSA 包裹长度异常: ${out.length}`);
  return out;
}

// 客户端视角：用私钥解出 32B AES key
function rsaUnwrapKey(privateKey, wrapped) {
  const out = crypto.privateDecrypt({ key: privateKey, padding: crypto.constants.RSA_PKCS1_PADDING }, wrapped);
  if (out.length !== AES_KEY_LEN) throw new Error(`解出的 key 长度异常: ${out.length}`);
  return out;
}

// ---------------- AES ----------------
function aesEncrypt(key, plain) {
  const c = crypto.createCipheriv('aes-256-ecb', key, null);
  c.setAutoPadding(true);              // PKCS7
  return Buffer.concat([c.update(plain), c.final()]);
}
function aesDecrypt(key, cipher) {
  const d = crypto.createDecipheriv('aes-256-ecb', key, null);
  d.setAutoPadding(true);
  return Buffer.concat([d.update(cipher), d.final()]);
}

// ---------------- 扰动 ----------------
function xorPoint(seqNo, length) {
  return length ? (seqNo >>> 0) % length : 0;
}
function applyXor(buf, seqNo, key) {
  if (!buf.length) return buf;
  const p = xorPoint(seqNo, buf.length);
  buf[p] = buf[p] ^ key[(seqNo >>> 0) % AES_KEY_LEN];
  return buf;
}

// ---------------- 组合 ----------------
// 明文 → 密文（服务端下发 / 客户端上行都用同一套，只是方向不同）
function sealPayload(key, seqNo, plain) {
  const cipher = aesEncrypt(key, plain);
  return applyXor(Buffer.from(cipher), seqNo, key);
}
function openPayload(key, seqNo, cipher) {
  const un = applyXor(Buffer.from(cipher), seqNo, key);   // 异或可逆，同一函数
  return aesDecrypt(key, un);
}

// ---------------- 会话密钥 ----------------
class SessionCipher {
  constructor(aesKey) {
    this.key = Buffer.from(aesKey);
    this.seq = 0;       // 下行独立递增（报告 §3.2）
  }
  nextSeq() { return (this.seq = (this.seq + 1) >>> 0) - 1; }
  seal(plain, seqNo) {
    return sealPayload(this.key, seqNo === undefined ? this.nextSeq() : seqNo, plain);
  }
  open(cipher, seqNo) { return openPayload(this.key, seqNo, cipher); }
}

module.exports = {
  RSA_PADDED_SIZE, AES_KEY_LEN,
  generateServerKeyPair, rsaPublicFromDer, rsaPrivateFromDer,
  rsaWrapKey, rsaUnwrapKey,
  aesEncrypt, aesDecrypt,
  xorPoint, applyXor,
  sealPayload, openPayload,
  SessionCipher,
};
