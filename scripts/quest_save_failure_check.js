'use strict';
// Save-failure rollback regression for ALL state-mutating quest handlers.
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
async function withBrokenSave(fn) {
  const bak = PLAYERS + '.bak';
  fs.renameSync(PLAYERS, bak);
  fs.writeFileSync(PLAYERS, 'occupied');
  try { return await fn(); }
  finally { fs.unlinkSync(PLAYERS); fs.renameSync(bak, PLAYERS); }
}
(async () => {
  proto.load();
  const login = await (await fetch(`http://127.0.0.1:${HTTP_PORT}/api/login?userId=questuser&userName=QuestUser`)).json();
  const c = new C(); await c.start();
  await c.call(111, { wVn: true, g7n: 'quest-save-fail' }); await c.call(103, { X9n: login.token }); await c.call(105, { M7n: 0 });
  await sleep(800);
  let ps = c.drain();
  const ce26 = ((ps.find(p => p.id === 16786) || {}).o?.cEs || []).find(x => Number(x.sEs) === 139000026);
  ok('进世界收到预置 139000026 行为树(treeId=2001)', !!ce26 && Number(ce26.C9n) === 2001);

  // 25258 focus-wait accept of Q_READY quest 139000025 (starts tree) — save failure then success
  let r = await withBrokenSave(() => c.call(25258, { B5n: 139000025 }));
  ok('25258 存档失败返回 Q4n=1', r.Q4n !== 0, 'Q4n=' + r.Q4n);
  r = await c.call(25258, { B5n: 139000025 });
  await sleep(120); ps = c.drain();
  let ce25 = (ps.find(p => p.id === 16786)?.o?.cEs || []).find(x => Number(x.sEs) === 139000025);
  ok('25258 恢复后成功并创建 139000025 行为树', r.Q4n === 0 && !!ce25, ce25 ? 'treeId=' + ce25.C9n : 'no push');
  // If tree push was not in drain (already in earlier inbox), fall back to replay snapshot? It is expected here.
  const treeId = Number(ce25.C9n), owner = Number(ce25.d9n || 0);
  const active = Object.entries(ce25.aEs || {}).find(([, q]) => Number(q.H6n) === 2 && q.nEs && Number(q.nEs.H6n) === 3);
  ok('找到 139000025 初始活动 ChildQuest 节点', !!active, active ? 'node=' + active[0] : 'none');
  const nodeId = Number(active[0]);

  // 21759 submit node — failure then retry
  r = await withBrokenSave(() => c.call(21759, { d9n: owner, C9n: treeId, b5n: nodeId }));
  ok('21759 存档失败返回非 0', r.BEs !== 0, 'BEs=' + r.BEs);
  await sleep(30); c.drain();
  r = await c.call(21759, { d9n: owner, C9n: treeId, b5n: nodeId });
  await sleep(100); ps = c.drain();
  ok('21759 回滚后同节点重试成功并推进', r.BEs === 0 && ps.some(p => p.id === 22070 && Number(p.o.b5n) === nodeId && Number(p.o.H6n) === 4), 'BEs=' + r.BEs);

  // Find next active ChildQuest from pushes (or current snapshot via 22070 progress)
  let nextNode = 0;
  for (const p of ps) if (p.id === 22070 && Number(p.o.H6n) === 3) nextNode = Number(p.o.b5n);
  if (!nextNode) {
    await sleep(80); ps = ps.concat(c.drain());
    for (const p of ps) if (p.id === 22070 && Number(p.o.H6n) === 3) nextNode = Number(p.o.b5n);
  }
  // 17608 submit awake-child path — failure then retry
  if (nextNode) {
    r = await withBrokenSave(() => c.call(17608, { d9n: owner, C9n: treeId, b5n: nextNode }));
    ok('17608 存档失败返回非 0', r.Q4n !== 0, 'Q4n=' + r.Q4n);
    r = await c.call(17608, { d9n: owner, C9n: treeId, b5n: nextNode });
    await sleep(80); ps = c.drain();
    ok('17608 回滚后重试成功且子节点完成', r.Q4n === 0 && ps.some(p => p.id === 22070 && Number(p.o.b5n) === nextNode && Number(p.o.H6n) === 4), 'Q4n=' + r.Q4n);
  } else {
    // fallback: 17608 on a still-active ChildQuest (if any); otherwise report.
    const act2 = Object.entries(ce25.aEs || {}).find(([k, q]) => Number(k) !== nodeId && Number(q.H6n) === 2 && q.nEs && Number(q.nEs.H6n) === 3);
    ok('找到 17608 测试用活动 ChildQuest 节点', !!act2, act2 ? 'node=' + act2[0] : 'none');
  }

  // 15909 QuestFailed node (tree 2001, node 181, parent 163 active)
  r = await withBrokenSave(() => c.call(15909, { d9n: 0, C9n: 2001, b5n: 181, g9n: true }));
  ok('15909 存档失败返回 BEs=1', r.BEs === 1, 'BEs=' + r.BEs);
  r = await c.call(15909, { d9n: 0, C9n: 2001, b5n: 181, g9n: true });
  ok('15909 恢复后重试成功 BEs=0', r.BEs === 0, 'BEs=' + r.BEs);
  r = await c.call(15909, { d9n: 0, C9n: 2001, b5n: 163, g9n: true });
  ok('15909 非 QuestFailed 节点 -> 1000050', r.BEs === 1000050, 'BEs=' + r.BEs);
  r = await c.call(15909, { d9n: 0, C9n: 2001, b5n: 99999, g9n: true });
  ok('15909 节点不存在 -> 1000049', r.BEs === 1000049, 'BEs=' + r.BEs);
  r = await c.call(15909, { d9n: 0, C9n: 999999, b5n: 181, g9n: true });
  ok('15909 行为树不存在 -> 600067', r.BEs === 600067, 'BEs=' + r.BEs);

  // track / untrack 26774 & 25878
  for (const [id, name] of [[26774, '26774'], [25878, '25878']]) {
    const body = id === 26774 ? { B5n: 139000025, fHn: 1, gHn: 7 } : { LM0: 139000025, fHn: 2, gHn: 8 };
    r = await withBrokenSave(() => c.call(id, body));
    ok(name + ' 存档失败返回非 0', r.BEs !== 0, 'BEs=' + r.BEs);
    r = await c.call(id, body);
    ok(name + ' 恢复后成功', r.BEs === 0, 'BEs=' + r.BEs);
  }
  // focus / cancel
  r = await withBrokenSave(() => c.call(16174, { B5n: 139000025 }));
  ok('16174 存档失败返回 Q4n=1', r.Q4n !== 0, 'Q4n=' + r.Q4n);
  r = await c.call(16174, { B5n: 139000025 });
  ok('16174 恢复后成功', r.Q4n === 0, 'Q4n=' + r.Q4n);
  r = await withBrokenSave(() => c.call(15853, { B5n: 139000025 }));
  ok('15853 存档失败返回 Q4n=1', r.Q4n !== 0, 'Q4n=' + r.Q4n);
  r = await c.call(15853, { B5n: 139000025 });
  ok('15853 恢复后成功', r.Q4n === 0, 'Q4n=' + r.Q4n);
  // deter
  r = await withBrokenSave(() => c.call(23749, { p6u: true }));
  ok('23749 存档失败返回 Q4n=1', r.Q4n !== 0, 'Q4n=' + r.Q4n);
  r = await c.call(23749, { p6u: true });
  ok('23749 恢复后成功', r.Q4n === 0, 'Q4n=' + r.Q4n);
  // red dot
  r = await withBrokenSave(() => c.call(28280, { B5n: 139000025, gHn: 1 }));
  ok('28280 存档失败返回非 0', r.BEs !== 0, 'BEs=' + r.BEs);
  r = await c.call(28280, { B5n: 139000025, gHn: 1 });
  ok('28280 恢复后成功', r.BEs === 0, 'BEs=' + r.BEs);
  // give up 139000026 (tree 2001) — failure then retry
  r = await withBrokenSave(() => c.call(27030, { B5n: 139000026 }));
  ok('27030 存档失败返回 Q4n=1', r.Q4n !== 0, 'Q4n=' + r.Q4n);
  await sleep(30); c.drain();
  r = await c.call(27030, { B5n: 139000026 });
  await sleep(100); ps = c.drain();
  ok('27030 回滚后重试成功并推送 25205(Y4n=4)/28831', r.Q4n === 0 && ps.some(p => p.id === 25205 && Number(p.o.B5n) === 139000026 && Number(p.o.Y4n) === 4) && ps.some(p => p.id === 28831), 'Q4n=' + r.Q4n);

  c.close();
  console.log(`\n[quest-save-failure] ${pass} 通过 / ${fail} 失败`);
  process.exit(fail === 0 ? 0 : 1);
})().catch(e => { console.error('ERR', e && e.stack || e); process.exit(2); });
