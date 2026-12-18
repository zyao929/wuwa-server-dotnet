'use strict';
// Quest system protocol-level regression against the C# server (production mode, h5n=2 AES).
// Drives the official flow: 105 -> 18320 list + 16786 tree create, client submits active ChildQuest nodes
// via 21759, server advances the behavior tree, pushes 23007/22070, completes quest (25205/17785/28831),
// provisions the next main quest via PreQuest, grants official reward package and persists tree state.
const dgram = require('dgram'); const fs = require('fs'); const path = require('path');
const NODE_SRC = process.env.NODE_SRC;
const proto = require(path.join(NODE_SRC, 'proto'));
const { KCP } = require(path.join(NODE_SRC, 'transport/kcp'));
const wire = require(path.join(NODE_SRC, 'transport/wire'));
const cryptoMod = require(path.join(NODE_SRC, 'transport/crypto'));
const KCP_PORT = Number(process.env.KCP_PORT), HTTP_PORT = Number(process.env.HTTP_PORT), ROOT = process.env.PROJECT_ROOT;
const NET = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/netdef.json'), 'utf8'));
const R2R = new Map(); for (let i = 0; i < Math.min(NET.requestIds.length, NET.responseIds.length); i++) R2R.set(Number(NET.requestIds[i]), Number(NET.responseIds[i]));
const sleep = ms => new Promise(r => setTimeout(r, ms));
let pass = 0, fail = 0;
const ok = (n, c, e = '') => { if (c) { pass++; console.log('  ok   ' + n + (e ? '  ' + e : '')); } else { fail++; console.log('  FAIL ' + n + '  ' + e); } };

class QClient {
  constructor(tag) {
    this.tag = tag; this.seq = 1; this.rpc = 1; this.inbox = []; this.cipher = null;
    this.sock = dgram.createSocket('udp4');
    this.kcp = new KCP(7, out => this.sock.send(out, KCP_PORT, '127.0.0.1'));
    this.kcp.noDelay(1, 10, 2, 1); this.kcp.setWndSize(256, 256); this.kcp.setMtu(1400); this.kcp.setStream(true);
    this.parser = new wire.FrameParser(); this.tick = null;
  }
  async start() {
    await new Promise(r => this.sock.bind(0, r));
    this.sock.on('message', b => { try { this.kcp.input(b); for (;;) { const c = this.kcp.recv(); if (!c) break; for (const f of this.parser.push(c)) this.inbox.push(f); } } catch (e) {} });
    this.tick = setInterval(() => this.kcp.update(Date.now() >>> 0), 10);
  }
  dec(f) { const p = f.msgId === 112 || !this.cipher ? f.payload : this.cipher.open(f.payload, f.seq); return proto.decode(f.msgId, p); }
  async call(id, obj, ms = 6000) {
    const expect = R2R.get(id);
    const body = proto.encode(id, obj || {}); const seq = this.seq++;
    const payload = (id === 111 || !this.cipher) ? body : this.cipher.seal(body, seq);
    this.kcp.send(wire.encodeFrame({ type: wire.TYPE_REQUEST, seq, rpcId: this.rpc++, msgId: id, payload })); this.kcp.update(Date.now() >>> 0);
    const until = Date.now() + ms;
    while (Date.now() < until) {
      const idx = this.inbox.findIndex(f => f.type === wire.TYPE_RESPONSE && f.msgId === expect);
      if (idx >= 0) {
        const f = this.inbox[idx]; const o = this.dec(f); this.inbox.splice(idx, 1);
        if (id === 111) this.cipher = new cryptoMod.SessionCipher(Buffer.from(o.Z4n));
        return o;
      }
      await sleep(4);
    }
    throw new Error(`timeout ${id}`);
  }
  drain() {
    const out = [];
    for (let i = 0; i < this.inbox.length;) {
      const f = this.inbox[i];
      if (f.type === wire.TYPE_PUSH) { const o = this.dec(f); this.inbox.splice(i, 1); out.push({ id: f.msgId, o }); }
      else i++;
    }
    return out;
  }
  async loginEnter(token) {
    await this.call(111, { wVn: true, g7n: 'quest' });
    const r = await this.call(103, { X9n: token });
    await this.call(105, { M7n: 0 });
    return r;
  }
  close() { clearInterval(this.tick); try { this.sock.close(); } catch (e) {} }
}
async function httpJson(method, p, body) {
  const r = await fetch(`http://127.0.0.1:${HTTP_PORT}${p}`, { method, headers: { 'Content-Type': 'application/json' }, body: body === undefined ? undefined : JSON.stringify(body) });
  return { status: r.status, json: await r.json() };
}
async function bagCount(c, itemId) {
  const o = await c.call(17423, {});
  const e = ((o && o.Dws) || []).find(x => Number(x.s5n) === itemId); return e ? Number(e.m9n) : 0;
}
(async () => {
  proto.load();
  const l = await httpJson('GET', '/api/login?userId=questuser&userName=QuestUser'); const login = l.json;
  const c = new QClient('questuser'); await c.start();
  await c.loginEnter(login.token);
  await sleep(700);
  let pushes = c.drain();
  const list18320 = pushes.find(p => p.id === 18320);
  const trees = {}; const pending = []; let nextTree02 = null;
  function ingest(ps) {
    for (const p of ps) {
      if (p.id === 16786) for (const ce of (p.o.cEs || [])) {
        trees[Number(ce.C9n)] = { questId: Number(ce.sEs), owner: Number(ce.d9n) };
        if (Number(ce.sEs) === 139000026) nextTree02 = ce;
        for (const [nid, qns] of Object.entries(ce.aEs || {})) {
          if (Number(qns.H6n) === 2 && qns.nEs && Number(qns.nEs.H6n) === 3) pending.push({ treeId: Number(ce.C9n), nodeId: Number(nid) });
        }
      } else if (p.id === 22070) {
        const tid = Number(p.o.C9n), nid = Number(p.o.b5n);
        if (Number(p.o.H6n) === 3 && trees[tid]) pending.push({ treeId: tid, nodeId: nid });
      }
    }
  }
  ingest(pushes);
  const jb0 = list18320 && list18320.o.JBs ? list18320.o.JBs : [];
  const q25 = jb0.find(x => Number(x.B5n) === 139000025);
  ok('进世界收到 18320 任务列表，起始主线 139000025 进行中', !!q25 && Number(q25.H6n) === 2, `JBs=${jb0.length} q25=${q25 && q25.H6n}`);
  const t25 = Object.entries(trees).find(([, v]) => v.questId === 139000025);
  ok('收到 16786 创建行为树（hps=1, sEs=139000025）', !!t25, t25 ? `treeId=${t25[0]}` : 'no tree');
  ok('初始活动节点包含根 Sequence 与首个 ChildQuest', (() => {
    const ce = (pushes.find(p => p.id === 16786)?.o.cEs || []).find(x => Number(x.sEs) === 139000025);
    if (!ce) return false;
    const a = ce.aEs || {};
    const root = a['1']; const activeChild = Object.entries(a).find(([k, q]) => Number(q.H6n) === 2 && q.nEs && Number(q.nEs.H6n) === 3);
    return !!root && Number(root.H6n) === 2 && !!activeChild;
  })());
  ok('自动追踪推送 25995 指向 139000025', pushes.some(p => p.id === 25995 && Number(p.o.B5n) === 139000025));

  const tree25Id = Number(t25[0]);
  // invalid requests
  let bad = await c.call(21759, { d9n: 8, C9n: 999999999, b5n: 1 });
  ok('21759 未知树 → 600067', bad.BEs === 600067, 'BEs=' + bad.BEs);
  bad = await c.call(21759, { d9n: 8, C9n: tree25Id, b5n: 1 });
  ok('21759 非 ChildQuest 节点 → 500032', bad.BEs === 500032, 'BEs=' + bad.BEs);

  // submit loop until quest 139000025 finishes
  let finished25 = false, submits = 0, stepErrors = 0, finishPushSeen = null;
  const maxSteps = 400; const completed = [];
  while (submits < maxSteps && !finished25) {
    let idx = pending.findIndex(x => x.treeId === tree25Id);
    if (idx < 0) {
      await sleep(50);
      const more = c.drain();
      for (const p of more) {
        completed.push(p);
        if (p.id === 25205 && Number(p.o.B5n) === 139000025 && Number(p.o.Y4n) === 3) { finished25 = true; finishPushSeen = p.o; }
      }
      ingest(more);
      idx = pending.findIndex(x => x.treeId === tree25Id);
      if (idx < 0) break;
    }
    const item = pending.splice(idx, 1)[0];
    const resp = await c.call(21759, { d9n: trees[item.treeId]?.owner ?? 0, C9n: item.treeId, b5n: item.nodeId });
    submits++;
    if (resp.BEs !== 0) stepErrors++;
    await sleep(15);
    const ps = c.drain(); completed.push(...ps);
    for (const p of ps) {
      if (p.id === 25205 && Number(p.o.B5n) === 139000025 && Number(p.o.Y4n) === 3) { finished25 = true; finishPushSeen = p.o; }
      if (p.id === 16786) for (const ce of (p.o.cEs || [])) if (Number(ce.sEs) === 139000026) nextTree02 = ce;
    }
    ingest(ps);
  }
  // Push delivery can lag behind the final submit response; poll before asserting final pushes.
  for (let i = 0; i < 60 && !finished25; i++) {
    await sleep(25);
    const more = c.drain(); completed.push(...more);
    for (const p of more) {
      if (p.id === 25205 && Number(p.o.B5n) === 139000025 && Number(p.o.Y4n) === 3) { finished25 = true; finishPushSeen = p.o; }
      if (p.id === 16786) for (const ce of (p.o.cEs || [])) if (Number(ce.sEs) === 139000026) nextTree02 = ce;
    }
    ingest(more);
  }
  ok('21759 提交驱动主线 139000025 完成', finished25, `submits=${submits} errors=${stepErrors}${finished25 ? '' : ' pending=' + JSON.stringify(pending.slice(0, 3))}`);
  ok('完成推送 25205(Y4n=3) / 17785 完成列表 / 28831 删除行为树',
    completed.some(p => p.id === 25205 && Number(p.o.B5n) === 139000025 && Number(p.o.Y4n) === 3) &&
    completed.some(p => p.id === 17785 && (p.o.B5n || []).map(Number).includes(139000025)) &&
    completed.some(p => p.id === 28831 && (p.o.dEs || []).map(Number).includes(tree25Id)),
    JSON.stringify(finishPushSeen));
  await sleep(150); const tail = c.drain(); completed.push(...tail); ingest(tail);
  ok('下一主线 139000026 由 PreQuest 自动接取（25205 Y4n=2）', completed.some(p => p.id === 25205 && Number(p.o.B5n) === 139000026 && Number(p.o.Y4n) === 2));
  ok('下一主线 139000026 创建行为树（16786）', !!nextTree02, nextTree02 ? `treeId=${nextTree02.C9n}` : 'missing');
  await sleep(80); const tail2 = c.drain(); completed.push(...tail2); ingest(tail2);
  const rw = { 1: 1000, 3: 100, 43010002: 10, 43020002: 7, 2: 40000 };
  let rwOk = true; const detail = [];
  for (const [id, n] of Object.entries(rw)) { const got = await bagCount(c, Number(id)); detail.push(`${id}=${got}`); if (got !== n) rwOk = false; }
  ok('官方奖励包 20110 按表精确入包（5 种物品）', rwOk, detail.join(' '));

  // tracking
  let tr = await c.call(26774, { B5n: 139000026, fHn: 1, gHn: 2 });
  ok('26774 追踪任务成功', tr.BEs === 0, 'BEs=' + tr.BEs);
  tr = await c.call(26774, { B5n: 139000026, fHn: 2, gHn: 2 });
  ok('26774 取消追踪成功', tr.BEs === 0, 'BEs=' + tr.BEs);
  // focus
  let f = await c.call(16174, { B5n: 139000026 });
  await sleep(60);
  const focusPush = c.drain().some(p => p.id === 28873 && Number(p.o.eH1) === 139000026);
  ok('16174 设置专注任务成功并推送 28873', f.Q4n === 0 && focusPush, 'Q4n=' + f.Q4n + ' push=' + focusPush);
  f = await c.call(15853, { B5n: 139000026 });
  ok('15853 取消专注任务成功', f.Q4n === 0, 'Q4n=' + f.Q4n);
  f = await c.call(23749, { p6u: true });
  ok('23749 设置专注条件成功', f.Q4n === 0, 'Q4n=' + f.Q4n);
  f = await c.call(28280, { B5n: 139000026, gHn: 1 });
  ok('28280 红点请求成功', f.BEs === 0, 'BEs=' + f.BEs);

  // restart persistence: phase marker in a file consumed by python? Instead client exits, python restarts and runs phase 2.
  c.close();
  console.log(`\n[quest-phase1] ${pass} 通过 / ${fail} 失败`);
  process.exit(fail === 0 ? 0 : 1);
})().catch(e => { console.error('ERR', e && e.stack || e); process.exit(2); });
