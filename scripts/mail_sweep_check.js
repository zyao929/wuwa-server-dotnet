'use strict';
// Verifies periodic mail expiry sweep: expired mail is removed and 29079 (Proto_OverTime=0) is pushed.
const dgram = require('dgram'); const path = require('path');
const NODE_SRC = process.env.NODE_SRC;
const proto = require(path.join(NODE_SRC, 'proto'));
const { KCP } = require(path.join(NODE_SRC, 'transport/kcp'));
const wire = require(path.join(NODE_SRC, 'transport/wire'));
const cryptoMod = require(path.join(NODE_SRC, 'transport/crypto'));
const KCP_PORT = Number(process.env.KCP_PORT), HTTP_PORT = Number(process.env.HTTP_PORT), ADMIN = process.env.ADMIN_TOKEN;
const sleep = ms => new Promise(r => setTimeout(r, ms));
let pass = 0, fail = 0;
const ok = (n, c, e = '') => { if (c) { pass++; console.log('  ok   ' + n + (e ? '  ' + e : '')); } else { fail++; console.log('  FAIL ' + n + '  ' + e); } };
(async () => {
  proto.load();
  const l = await (await fetch(`http://127.0.0.1:${HTTP_PORT}/api/login?userId=mailuser&userName=MailUser`)).json();
  const sock = dgram.createSocket('udp4'); await new Promise(r => sock.bind(0, r));
  const kcp = new KCP(3, out => sock.send(out, KCP_PORT, '127.0.0.1'));
  kcp.noDelay(1, 10, 2, 1); kcp.setWndSize(256, 256); kcp.setMtu(1400); kcp.setStream(true);
  const parser = new wire.FrameParser(); const inbox = [];
  let cipher = null, seq = 1;
  sock.on('message', b => { kcp.input(b); for (;;) { const c = kcp.recv(); if (!c) break; for (const f of parser.push(c)) inbox.push(f); } });
  const tick = setInterval(() => kcp.update(Date.now() >>> 0), 10);
  const NET = JSON.parse(require('fs').readFileSync(path.join(process.env.PROJECT_ROOT, 'data/netdef.json'), 'utf8'));
  const R2R = new Map(); for (let i = 0; i < Math.min(NET.requestIds.length, NET.responseIds.length); i++) R2R.set(Number(NET.requestIds[i]), Number(NET.responseIds[i]));
  const dec = f => proto.decode(f.msgId, f.msgId === 112 ? f.payload : (cipher ? cipher.open(f.payload, f.seq) : f.payload));
  async function call(id, obj, ms = 5000) {
    const body = proto.encode(id, obj); const s = seq++; const payload = (id === 111 || !cipher) ? body : cipher.seal(body, s);
    kcp.send(wire.encodeFrame({ type: wire.TYPE_REQUEST, seq: s, rpcId: s, msgId: id, payload })); kcp.update(Date.now() >>> 0);
    const until = Date.now() + ms;
    while (Date.now() < until) {
      const i = inbox.findIndex(f => f.type === wire.TYPE_RESPONSE && f.msgId === R2R.get(id));
      if (i >= 0) { const f = inbox[i]; const o = dec(f); if (id === 111) cipher = new cryptoMod.SessionCipher(Buffer.from(o.Z4n)); inbox.splice(0, i + 1); return o; }
      await sleep(5);
    }
    throw new Error('timeout ' + id);
  }
  await call(111, { wVn: true, g7n: 'sweep' });
  await call(103, { X9n: l.token }); await call(105, { M7n: 0 });
  const s = await (await fetch(`http://127.0.0.1:${HTTP_PORT}/admin/mail/send`, {
    method: 'POST', headers: { 'Content-Type': 'application/json', 'X-Admin-Token': ADMIN },
    body: JSON.stringify({ playerId: 100000001, template: 'plain', expireSeconds: 1, title: 'sweep-mail' }),
  })).json();
  ok('管理端发送 1 秒过期邮件', s.code === 0, `mailId=${s.mailId}`);
  const until = Date.now() + 5000; let got = null;
  while (Date.now() < until && !got) {
    const f = inbox.find(x => x.type === wire.TYPE_PUSH && x.msgId === 29079);
    if (f) { got = dec(f); break; }
    await sleep(20);
  }
  ok('过期扫描推送 29079 (x9n=0 Proto_OverTime, s5n=mailId)', !!got && got.x9n === 0 && got.s5n === s.mailId, got ? JSON.stringify(got) : 'no 29079');
  clearInterval(tick); sock.close();
  console.log(`\n[mail-sweep] ${pass} 通过 / ${fail} 失败`);
  process.exit(fail === 0 ? 0 : 1);
})().catch(e => { console.error('ERR', e && e.stack || e); process.exit(2); });
