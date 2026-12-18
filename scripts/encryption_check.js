'use strict';
// Verifies the production default: h5n=2 handshake + AES-256-ECB/xor encrypted KCP frames both ways.
const dgram = require('dgram');
const path = require('path');
const NODE_SRC = process.env.NODE_SRC;
const proto = require(path.join(NODE_SRC, 'proto'));
const { KCP } = require(path.join(NODE_SRC, 'transport/kcp'));
const wire = require(path.join(NODE_SRC, 'transport/wire'));
const cryptoMod = require(path.join(NODE_SRC, 'transport/crypto'));
const KCP_PORT = Number(process.env.KCP_PORT), HTTP_PORT = Number(process.env.HTTP_PORT);
const sleep = ms => new Promise(r => setTimeout(r, ms));
let pass = 0, fail = 0;
const ok = (n, c, e = '') => { if (c) { pass++; console.log('  ok   ' + n + (e ? '  ' + e : '')); } else { fail++; console.log('  FAIL ' + n + '  ' + e); } };

(async () => {
  proto.load();
  const login = await (await fetch(`http://127.0.0.1:${HTTP_PORT}/api/login?userId=secuser&userName=SecUser`)).json();
  const sock = dgram.createSocket('udp4');
  await new Promise(r => sock.bind(0, r));
  const kcp = new KCP(7, out => sock.send(out, KCP_PORT, '127.0.0.1'));
  kcp.noDelay(1, 10, 2, 1); kcp.setWndSize(256, 256); kcp.setMtu(1400); kcp.setStream(true);
  const parser = new wire.FrameParser();
  const inbox = [];
  sock.on('message', b => {
    kcp.input(b);
    for (;;) {
      const c = kcp.recv(); if (!c) break;
      for (const f of parser.push(c)) inbox.push(f);
    }
  });
  const tick = setInterval(() => kcp.update(Date.now() >>> 0), 10);
  let seq = 10;
  const sendPlain = (id, obj) => {
    const body = proto.encode(id, obj || {});
    kcp.send(wire.encodeFrame({ type: wire.TYPE_REQUEST, seq: seq++, rpcId: seq, msgId: id, payload: body }));
    kcp.update(Date.now() >>> 0);
  };
  // 111 in plaintext
  sendPlain(111, { wVn: true, g7n: 'enc-check' });
  let until = Date.now() + 2000;
  while (Date.now() < until && !inbox.some(f => f.msgId === 112)) await sleep(15);
  const f112 = inbox.find(f => f.msgId === 112);
  const o112 = f112 ? proto.decode(112, f112.payload) : null;
  ok('112 明文返回 h5n=2', !!o112 && o112.h5n === 2, o112 ? `h5n=${o112.h5n}` : 'no 112');
  const key = o112 && Buffer.from(o112.Z4n);
  ok('112 Z4n 为 32 字节 key', !!key && key.length === 32, key ? `len=${key.length}` : '');
  const cipher = new cryptoMod.SessionCipher(key);
  // 103 encrypted with the negotiated key; server response must come back encrypted with its seq
  {
    const body = proto.encode(103, { X9n: login.token });
    const fseq = seq++;
    const enc = cipher.seal(body, fseq);
    kcp.send(wire.encodeFrame({ type: wire.TYPE_REQUEST, seq: fseq, rpcId: seq, msgId: 103, payload: enc }));
    kcp.update(Date.now() >>> 0);
    until = Date.now() + 2500;
    while (Date.now() < until && !inbox.some(f => f.msgId === 104)) await sleep(15);
    const f104 = inbox.find(f => f.msgId === 104);
    ok('收到 104 响应', !!f104, f104 ? `len=${f104.payload.length}` : 'none');
    if (f104) {
      let plain = null;
      try { plain = cipher.open(f104.payload, f104.seq); } catch (e) { plain = null; }
      const o104 = plain ? proto.decode(104, plain) : null;
      ok('104 用 AES 会话密钥解密成功', !!o104, plain ? `plain=${plain.length}B` : 'decrypt fail');
      ok('104 Cvs=0 且绑定账号角色', !!o104 && o104.Cvs === 0 && o104.p7n === '100000001', o104 ? `Cvs=${o104.Cvs} p7n=${o104.p7n}` : '');
    }
  }
  clearInterval(tick); sock.close();
  console.log(`\n[encryption] ${pass} 通过 / ${fail} 失败`);
  process.exit(fail === 0 ? 0 : 1);
})().catch(e => { console.error('ERR', e); process.exit(2); });
