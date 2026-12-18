'use strict';
// End-to-end production-mode test (HTTP login -> KCP h5n=2/AES -> table reads -> 9-way concurrent economy -> restart check).
// Env: KCP_PORT, HTTP_PORT, NODE_SRC, PROJECT_ROOT, PHASE(1|2), STATE_FILE
const dgram = require('dgram');
const fs = require('fs');
const path = require('path');
const NODE_SRC = process.env.NODE_SRC;
const proto = require(path.join(NODE_SRC, 'proto'));
const { KCP } = require(path.join(NODE_SRC, 'transport/kcp'));
const wire = require(path.join(NODE_SRC, 'transport/wire'));
const cryptoMod = require(path.join(NODE_SRC, 'transport/crypto'));
const KCP_PORT = Number(process.env.KCP_PORT), HTTP_PORT = Number(process.env.HTTP_PORT);
const ROOT = process.env.PROJECT_ROOT, PHASE = process.env.PHASE || '1', STATE_FILE = process.env.STATE_FILE;
const NETDEF = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/netdef.json'), 'utf8'));
const REQ2RSP = new Map();
for (let i = 0; i < Math.min(NETDEF.requestIds.length, NETDEF.responseIds.length); i++) REQ2RSP.set(Number(NETDEF.requestIds[i]), Number(NETDEF.responseIds[i]));
const sleep = ms => new Promise(r => setTimeout(r, ms));
let pass = 0, fail = 0;
const ok = (n, c, e = '') => { if (c) { pass++; console.log('  ok   ' + n + (e ? '  ' + e : '')); } else { fail++; console.log('  FAIL ' + n + '  ' + e); } };

async function httpLogin(userId, userName) {
  const r = await fetch(`http://127.0.0.1:${HTTP_PORT}/api/login?userId=${encodeURIComponent(userId)}&userName=${encodeURIComponent(userName)}&loginTraceId=e2e`);
  return await r.json();
}

class SecureClient {
  constructor(tag) {
    this.tag = tag; this.seq = 1; this.rpc = 1; this.inbox = []; this.cipher = null; this.h5n = 0;
    this.sock = dgram.createSocket('udp4');
    this.kcp = new KCP(1, out => this.sock.send(out, KCP_PORT, '127.0.0.1'));
    this.kcp.noDelay(1, 10, 2, 1); this.kcp.setWndSize(256, 256); this.kcp.setMtu(1400); this.kcp.setStream(true);
    this.parser = new wire.FrameParser(); this.tick = null;
  }
  async start() {
    await new Promise(r => this.sock.bind(0, r));
    this.sock.on('message', b => {
      try {
        this.kcp.input(b);
        for (;;) { const c = this.kcp.recv(); if (!c) break; for (const f of this.parser.push(c)) this.inbox.push(f); }
      } catch (e) { /* logged by caller timeouts */ }
    });
    this.tick = setInterval(() => this.kcp.update(Date.now() >>> 0), 10);
  }
  async call(id, obj, timeoutMs = 8000) {
    const t0 = Date.now();
    const expect = REQ2RSP.get(id);
    if (!expect) throw new Error('no rsp mapping for ' + id);
    const body = proto.encode(id, obj || {});
    const seq = this.seq++;
    let payload;
    if (id === 111 || !this.cipher) payload = body;
    else payload = this.cipher.seal(body, seq);
    this.kcp.send(wire.encodeFrame({ type: wire.TYPE_REQUEST, seq, rpcId: this.rpc++, msgId: id, payload }));
    this.kcp.update(Date.now() >>> 0);
    const until = Date.now() + timeoutMs;
    while (Date.now() < until) {
      const idx = this.inbox.findIndex(f => f.type === wire.TYPE_RESPONSE && f.msgId === expect);
      if (idx >= 0) {
        const f = this.inbox[idx];
        let plain = f.payload;
        if (this.cipher && f.msgId !== 112) plain = this.cipher.open(f.payload, f.seq);
        const o = proto.decode(f.msgId, plain);
        if (f.msgId === 112) { this.h5n = o.h5n; this.cipher = new cryptoMod.SessionCipher(Buffer.from(o.Z4n)); }
        // drop everything received before this response to keep later calls unambiguous
        this.inbox.splice(0, idx + 1);
        return { o, ms: Date.now() - t0 };
      }
      await sleep(4);
    }
    throw new Error(`timeout client=${this.tag} msgId=${id}`);
  }
  async loginFlow(token, opts = {}) {
    const r112 = await this.call(111, { wVn: true, g7n: 'e2e-' + this.tag });
    if (r112.o.h5n !== 2) throw new Error('expected h5n=2, got ' + r112.o.h5n);
    const r104 = await this.call(103, { X9n: token, J9n: opts.j9n || 'StressUser' });
    if (opts.expectInvalid) return { r104: r104.o };
    if (r104.o.Cvs !== 0) throw new Error('login failed Cvs=' + r104.o.Cvs);
    const r106 = await this.call(105, { M7n: 0 });
    if (r106.o.Cvs !== 0) throw new Error('enter failed Cvs=' + r106.o.Cvs);
    return { r112: r112.o, r104: r104.o, r106: r106.o };
  }
  readCount(o, id) {
    const list = (o && o.Dws) || [];
    const e = list.find(x => Number(x.s5n) === id);
    return e ? Number(e.m9n) : 0;
  }
  close() { clearInterval(this.tick); try { this.sock.close(); } catch (e) {} }
}

function pct(arr, p) { if (!arr.length) return 0; const a = arr.slice().sort((x, y) => x - y); return a[Math.min(a.length - 1, Math.floor((a.length - 1) * p))]; }

(async () => {
  proto.load();
  if (PHASE === '1') {
    const N = 9;
    const logins = await Promise.all(Array.from({ length: N }, (_, i) => httpLogin('stressuser', 'StressUser')));
    ok('9 路并发各自 HTTP 登录拿到 token', logins.every(l => l.code === 0 && l.token));
    const clients = logins.map((_, i) => new SecureClient('c' + i));
    await Promise.all(clients.map(c => c.start()));
    await Promise.all(clients.map(async (c, i) => { await c.loginFlow(logins[i].token); }));
    ok('9 路 KCP 握手 h5n=2 + 加密 103/105 全部成功', true, '9/9');

    // table reads via encrypted KCP
    const c0 = clients[0];
    const pools = await c0.call(25069, {});
    const shops = await c0.call(29540, { ejn: 'e2e' });
    const inv0 = await c0.call(17423, { page: 0 });
    const nPools = ((pools.o.zUs) || []).length;
    const shopsArr = shops.o.tGs || [];
    const nGoods = shopsArr.reduce((s, x) => s + ((x.eGs || []).length), 0);
    ok('拉表：25069 卡池 / 29540 商店 / 17423 背包（加密通道）', nPools === 24 && shopsArr.length === 39 && nGoods === 566 && c0.readCount(inv0.o, 50001) === 100 && c0.readCount(inv0.o, 2) === 20000,
      `pools=${nPools} shops=${shopsArr.length} goods=${nGoods} 50001=${c0.readCount(inv0.o, 50001)} coin=${c0.readCount(inv0.o, 2)}`);

    // 9-way concurrent mixed economy: each client 2 buys (1500 coin each), 2 ten-pulls (10 tickets each), 20 inventory reads
    const latencies = []; const counts = { buyOk: 0, buyFail: 0, gachaOk: 0, gachaFail: 0, readOk: 0, readFail: 0, coinFromGacha: 0 };
    const t0 = Date.now();
    await Promise.all(clients.map(async (c) => {
      for (let round = 0; round < 2; round++) {
        const b = await c.call(28078, { s5n: 10101, tjn: 101, ijn: 1 }); latencies.push(b.ms);
        if (b.o.Q4n === 0) counts.buyOk++; else counts.buyFail++;
        const g = await c.call(19232, { t9n: 2, i9n: 10 }); latencies.push(g.ms);
        if (g.o.Q4n === 0) { counts.gachaOk++; const won = (g.o.tws && g.o.tws[0] && g.o.tws[0].a9n) || []; for (const it of won) if (Number(it.L8n) === 2) counts.coinFromGacha += Number(it.n9n || 0); } else counts.gachaFail++;
        for (let k = 0; k < 10; k++) {
          const r = await c.call(17423, { page: 0 }); latencies.push(r.ms);
          if (Array.isArray(r.o.Dws)) counts.readOk++; else counts.readFail++;
        }
      }
    }));
    const wallMs = Date.now() - t0;
    ok('并发经济：18 次购买恰好成功 13 次（20000/1500）', counts.buyOk === 13 && counts.buyFail === 5, `ok=${counts.buyOk} fail=${counts.buyFail}`);
    ok('并发经济：18 次十连恰好成功 10 次（100/10）', counts.gachaOk === 10 && counts.gachaFail === 8, `ok=${counts.gachaOk} fail=${counts.gachaFail}`);
    ok('并发读 180 次全部成功', counts.readOk === 180 && counts.readFail === 0, `ok=${counts.readOk}`);

    const finalInv = await c0.call(17423, { page: 0 });
    const f50001 = c0.readCount(finalInv.o, 50001), coin = c0.readCount(finalInv.o, 2), item = c0.readCount(finalInv.o, 41100011);
    ok('并发后余额精确：50001=0, 贝币=500+抽卡三星贝币, 商品=13', f50001 === 0 && coin === 500 + counts.coinFromGacha && item === 13, `50001=${f50001} coin=${coin}(gachaCoin=${counts.coinFromGacha}) item41100011=${item}`);
    const summary = {
      clients: N, totalRequests: latencies.length + 3 + 27 + 1, economyRequests: latencies.length,
      wallMs, reqPerSec: Math.round(latencies.length * 1000 / Math.max(1, wallMs)),
      p50: pct(latencies, 0.5), p95: pct(latencies, 0.95), p99: pct(latencies, 0.99), max: Math.max(...latencies),
      counts, final: { '50001': f50001, coin, '41100011': item },
    };
    console.log('E2E_SUMMARY ' + JSON.stringify(summary));
    fs.writeFileSync(STATE_FILE, JSON.stringify({ oldToken: logins[0].token, final: summary.final }));
    clients.forEach(c => c.close());
    console.log(`\n[e2e-phase1] ${pass} 通过 / ${fail} 失败`);
    process.exit(fail === 0 ? 0 : 1);
  }

  // PHASE 2: after server restart, using the same players directory
  const state = JSON.parse(fs.readFileSync(STATE_FILE, 'utf8'));
  const cOld = new SecureClient('oldtoken'); await cOld.start();
  const ro = await cOld.loginFlow(state.oldToken, { expectInvalid: true });
  ok('重启后旧 token 失效 (Cvs=7)', ro.r104.Cvs === 7, 'Cvs=' + ro.r104.Cvs);
  cOld.close();

  const l2 = await httpLogin('stressuser', 'StressUser');
  const c1 = new SecureClient('after-restart'); await c1.start();
  const flow = await c1.loginFlow(l2.token);
  ok('重启后重新登录并进入世界', flow.r104.p7n === '100000001' && flow.r106.Cvs === 0, `p7n=${flow.r104.p7n}`);
  const inv = await c1.call(17423, { page: 0 });
  const a = c1.readCount(inv.o, 50001), b = c1.readCount(inv.o, 2), it = c1.readCount(inv.o, 41100011);
  ok('重启后存档恢复：50001=0, 贝币与重启前一致, 商品=13', a === 0 && b === Number(state.final.coin) && it === 13 && it === Number(state.final['41100011']), `50001=${a} coin=${b}(before=${state.final.coin}) item=${it}`);
  const pools = await c1.call(25069, {});
  ok('重启后配表仍可读：卡池 24', ((pools.o.zUs) || []).length === 24, 'pools=' + ((pools.o.zUs) || []).length);

  const lNew = await httpLogin('newuser2', 'NewUser2');
  const c2 = new SecureClient('new-account'); await c2.start();
  await c2.call(111, { wVn: true, g7n: 'newacc' });
  const r103 = await c2.call(103, { X9n: lNew.token });
  ok('重启后新账号 103 无角色', r103.o.Cvs === 0 && r103.o.p7n === '', 'Cvs=' + r103.o.Cvs);
  const r101 = await c2.call(101, { v7n: 1, H8n: 'AfterRestart' });
  ok('重启后新角色 ID=100000002（旧档 100000001 未覆盖）', r101.o.Cvs === 0 && Number(r101.o.W5n) === 100000002, `Cvs=${r101.o.Cvs} W5n=${r101.o.W5n}`);
  c1.close(); c2.close();
  console.log(`\n[e2e-phase2] ${pass} 通过 / ${fail} 失败`);
  process.exit(fail === 0 ? 0 : 1);
})().catch(e => { console.error('ERR', e && e.stack || e); process.exit(2); });
