'use strict';
// Phase 2: restart persistence check for quest state/tree + 17608 submit + 27030 give-up.
const dgram = require('dgram'); const fs = require('fs'); const path = require('path');
const NODE_SRC = process.env.NODE_SRC;
const proto = require(path.join(NODE_SRC, 'proto'));
const { KCP } = require(path.join(NODE_SRC, 'transport/kcp'));
const wire = require(path.join(NODE_SRC, 'transport/wire'));
const cryptoMod = require(path.join(NODE_SRC, 'transport/crypto'));
const KCP_PORT = Number(process.env.KCP_PORT), HTTP_PORT = Number(process.env.HTTP_PORT), ROOT = process.env.PROJECT_ROOT;
const EXPECT_TREE = Number(process.env.EXPECTED_TREE_ID), EXPECT_NODE = Number(process.env.EXPECTED_NODE_ID);
const NET = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/netdef.json'), 'utf8'));
const R2R = new Map(); for (let i = 0; i < Math.min(NET.requestIds.length, NET.responseIds.length); i++) R2R.set(Number(NET.requestIds[i]), Number(NET.responseIds[i]));
const sleep = ms => new Promise(r => setTimeout(r, ms));
let pass = 0, fail = 0;
const ok = (n, c, e = '') => { if (c) { pass++; console.log('  ok   ' + n + (e ? '  ' + e : '')); } else { fail++; console.log('  FAIL ' + n + '  ' + e); } };
class QClient {
  constructor() {
    this.seq = 1; this.rpc = 1; this.inbox = []; this.cipher = null; this.sock = dgram.createSocket('udp4');
    this.kcp = new KCP(7, out => this.sock.send(out, KCP_PORT, '127.0.0.1'));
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
(async () => {
  proto.load();
  const l = await (await fetch(`http://127.0.0.1:${HTTP_PORT}/api/login?userId=questuser&userName=QuestUser`)).json();
  const c = new QClient(); await c.start();
  await c.call(111, { wVn: true, g7n: 'quest' }); await c.call(103, { X9n: l.token }); await c.call(105, { M7n: 0 });
  await sleep(800); const ps = c.drain();
  const lb = ps.find(p => p.id === 18320); const j = (lb?.o.JBs || []).map(x => ({ id: Number(x.B5n), st: Number(x.H6n) }));
  ok('重启后 18320 恢复进行中的主线 139000026', j.some(x => x.id === 139000026 && x.st === 2), JSON.stringify(j));
  const fl = ps.find(p => p.id === 17785); ok('重启后 17785 恢复完成列表含 139000025', !!fl && (fl.o.B5n || []).map(Number).includes(139000025));
  const tp = ps.find(p => p.id === 16786); const ce = (tp?.o.cEs || []).find(x => Number(x.sEs) === 139000026);
  ok('重启后 16786 恢复同一棵行为树（treeId 与活动节点一致）', !!ce && Number(ce.C9n) === EXPECT_TREE && ce.aEs && Number(ce.aEs[String(EXPECT_NODE)]?.H6n) === 2 && Number(ce.aEs[String(EXPECT_NODE)]?.nEs?.H6n) === 3,
    ce ? `treeId=${ce.C9n} node=${EXPECT_NODE} active=${ce.aEs[String(EXPECT_NODE)]?.H6n}` : 'no tree');
  // 17608 submit awake/load entity node on restored active child quest
  const r17608 = await c.call(17608, { d9n: 8, C9n: EXPECT_TREE, b5n: EXPECT_NODE });
  await sleep(80); const p2 = c.drain();
  ok('17608 提交活动节点成功并推进（Q4n=0 + 22070 Finished）', r17608.Q4n === 0 && p2.some(p => p.id === 22070 && Number(p.o.b5n) === EXPECT_NODE && Number(p.o.H6n) === 4), 'Q4n=' + r17608.Q4n);
  // give up 139000026
  const g = await c.call(27030, { B5n: 139000026 });
  await sleep(80); const p3 = c.drain();
  ok('27030 放弃任务成功（25205 Y4n=4 + 28831 移除行为树）', g.Q4n === 0 && p3.some(p => p.id === 25205 && Number(p.o.B5n) === 139000026 && Number(p.o.Y4n) === 4) && p3.some(p => p.id === 28831 && (p.o.dEs || []).map(Number).includes(EXPECT_TREE)),
    'Q4n=' + g.Q4n);
  const again = await c.call(21759, { d9n: 8, C9n: EXPECT_TREE, b5n: EXPECT_NODE });
  ok('放弃后提交旧树节点 → 600067', again.BEs === 600067, 'BEs=' + again.BEs);
  c.close();
  console.log(`\n[quest-phase2] ${pass} 通过 / ${fail} 失败`);
  process.exit(fail === 0 ? 0 : 1);
})().catch(e => { console.error('ERR', e && e.stack || e); process.exit(2); });
