'use strict';
// Targeted save-failure rollback test for quest requests against production h5n=2 server.
// Simulates Store.Save failure by replacing the players directory with a regular file, then retries.
const dgram = require('dgram'); const fs = require('fs'); const path = require('path');
const NODE_SRC = process.env.NODE_SRC;
const proto = require(path.join(NODE_SRC, 'proto'));
const { KCP } = require(path.join(NODE_SRC, 'transport/kcp'));
const wire = require(path.join(NODE_SRC, 'transport/wire'));
const cryptoMod = require(path.join(NODE_SRC, 'transport/crypto'));
const KCP_PORT = Number(process.env.KCP_PORT), HTTP_PORT = Number(process.env.HTTP_PORT), ROOT = process.env.PROJECT_ROOT;
const PLAYERS = process.env.PLAYERS_DIR;
const NET = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/netdef.json'), 'utf8'));
const R2R = new Map(); for (let i = 0; i < Math.min(NET.requestIds.length, NET.responseIds.length); i++) R2R.set(Number(NET.requestIds[i]), Number(NET.responseIds[i]));
const sleep = ms => new Promise(r => setTimeout(r, ms));
let pass = 0, fail = 0;
const ok = (n, c, e = '') => { if (c) { pass++; console.log('  ok   ' + n + (e ? '  ' + e : '')); } else { fail++; console.log('  FAIL ' + n + '  ' + e); } };

class C {
  constructor() {
    this.seq = 1; this.rpc = 1; this.inbox = []; this.cipher = null; this.sock = dgram.createSocket('udp4');
    this.kcp = new KCP(1, out => this.sock.send(out, KCP_PORT, '127.0.0.1'));
    this.kcp.noDelay(1, 10, 2, 1); this.kcp.setWndSize(256, 256); this.kcp.setMtu(1400); this.kcp.setStream(true);
    this.parser = new wire.FrameParser();
  }
  async start() { await new Promise(r => this.sock.bind(0, r)); this.sock.on('message', b => { try { this.kcp.input(b); for (;;) { const c = this.kcp.recv(); if (!c) break; for (const f of this.parser.push(c)) this.inbox.push(f); } } catch (e) {} }); this.tick = setInterval(() => this.kcp.update(Date.now() >>> 0), 10); }
  dec(f) { return proto.decode(f.msgId, f.msgId === 112 || !this.cipher ? f.payload : this.cipher.open(f.payload, f.seq)); }
  async call(id, obj, ms = 6000) {
    const expect = R2R.get(id); const body = proto.encode(id, obj || {}); const seq = this.seq++;
    const payload = (id === 111 || !this.cipher) ? body : this.cipher.seal(body, seq);
    this.kcp.send(wire.encodeFrame({ type: wire.TYPE_REQUEST, seq, rpcId: this.rpc++, msgId: id, payload })); this.kcp.update(Date.now() >>> 0);
    const until = Date.now() + ms;
    while (Date.now() < until) {
      const idx = this.inbox.findIndex(f => f.type === wire.TYPE_RESPONSE && f.msgId === expect);
      if (idx >= 0) { const f = this.inbox[idx]; const o = this.dec(f); this.inbox.splice(idx, 1); if (id === 111) this.cipher = new cryptoMod.SessionCipher(Buffer.from(o.Z4n)); return o; }
      await sleep(4);
    }
    throw new Error('timeout ' + id);
  }
  drain() { const out = []; for (let i = 0; i < this.inbox.length;) { const f = this.inbox[i]; if (f.type === wire.TYPE_PUSH) { const o = this.dec(f); this.inbox.splice(i, 1); out.push({ id: f.msgId, o }); } else i++; } return out; }
  close() { clearInterval(this.tick); try { this.sock.close(); } catch (e) {} }
}
async function bagCount(c, itemId) {
  const o = await c.call(17423, {});
  const e = ((o && o.Dws) || []).find(x => Number(x.s5n) === itemId); return e ? Number(e.m9n) : 0;
}
(async () => {
  proto.load();
  const login = await (await fetch(`http://127.0.0.1:${HTTP_PORT}/api/login?userId=questuser&userName=QuestUser`)).json();
  const c = new C(); await c.start();
  await c.call(111, { wVn: true, g7n: 'quest-save-fail' }); await c.call(103, { X9n: login.token }); await c.call(105, { M7n: 0 });
  await sleep(800);
  let ps = c.drain();
  const ce = ((ps.find(p => p.id === 16786) || {}).o?.cEs || []).find(x => Number(x.sEs) === 139000025);
  ok('进世界收到主线 139000025 行为树', !!ce, ce ? `treeId=${ce.C9n}` : 'no tree');
  const treeId = Number(ce.C9n), owner = Number(ce.d9n);
  const active = Object.entries(ce.aEs || {}).find(([, q]) => Number(q.H6n) === 2 && q.nEs && Number(q.nEs.H6n) === 3);
  ok('找到初始活动 ChildQuest 节点', !!active, active ? `node=${active[0]}` : 'none');
  const nodeId = Number(active[0]);

  // Break Store.Save: players dir replaced by a regular file
  const bak = PLAYERS + '.bak';
  fs.renameSync(PLAYERS, bak);
  fs.writeFileSync(PLAYERS, 'occupied');
  try {
    const rFail = await c.call(21759, { d9n: owner, C9n: treeId, b5n: nodeId });
    ok('21759 存档失败返回非 0 错误码', rFail.BEs !== 0, 'BEs=' + rFail.BEs);
  } finally {
    fs.unlinkSync(PLAYERS); fs.renameSync(bak, PLAYERS);
  }
  await sleep(40); c.drain();
  const rRetry = await c.call(21759, { d9n: owner, C9n: treeId, b5n: nodeId });
  await sleep(80);
  const ps2 = c.drain();
  const progressPush = ps2.some(p => p.id === 22070 && Number(p.o.b5n) === nodeId && Number(p.o.H6n) === 4);
  ok('存档失败回滚后同一节点可重试完成并推进', rRetry.BEs === 0 && progressPush, `BEs=${rRetry.BEs} push=${progressPush}`);

  // Focus handler save failure rollback
  fs.renameSync(PLAYERS, bak);
  fs.writeFileSync(PLAYERS, 'occupied');
  let fFail;
  try { fFail = await c.call(16174, { B5n: 139000025 }); }
  finally { fs.unlinkSync(PLAYERS); fs.renameSync(bak, PLAYERS); }
  ok('16174 存档失败返回非 0 (Q4n=1)', fFail.Q4n !== 0, 'Q4n=' + fFail.Q4n);
  const fOk = await c.call(16174, { B5n: 139000025 });
  ok('存档恢复后 16174 可成功', fOk.Q4n === 0, 'Q4n=' + fOk.Q4n);
  const bag1 = await bagCount(c, 1);
  ok('存档失败重试过程中未重复发放奖励（item 1 = 0，任务尚未完成）', bag1 === 0, 'count=' + bag1);
  c.close();
  console.log(`\n[quest-save-failure] ${pass} 通过 / ${fail} 失败`);
  process.exit(fail === 0 ? 0 : 1);
})().catch(e => { console.error('ERR', e && e.stack || e); process.exit(2); });
