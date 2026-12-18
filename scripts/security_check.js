'use strict';
// Security & rules regression against the C# server (plaintext test instance, production auth mode).
// Requires env: KCP_PORT, HTTP_PORT, WUWA_PROTO, WUWA_MESSAGES, NODE_SRC, PROJECT_ROOT
const dgram = require('dgram');
const fs = require('fs');
const path = require('path');
const crypto = require('crypto');
const NODE_SRC = process.env.NODE_SRC;
const proto = require(path.join(NODE_SRC, 'proto'));
const { KCP } = require(path.join(NODE_SRC, 'transport/kcp'));
const wire = require(path.join(NODE_SRC, 'transport/wire'));
const KCP_PORT = Number(process.env.KCP_PORT || 13250);
const HTTP_PORT = Number(process.env.HTTP_PORT || 15550);
const ROOT = process.env.PROJECT_ROOT;
const sleep = ms => new Promise(r => setTimeout(r, ms));
const NETDEF = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/netdef.json'), 'utf8'));
const REQ2RSP = new Map();
for (let i = 0; i < Math.min(NETDEF.requestIds.length, NETDEF.responseIds.length); i++) REQ2RSP.set(Number(NETDEF.requestIds[i]), Number(NETDEF.responseIds[i]));

let pass = 0, fail = 0;
function ok(name, cond, extra = '') {
  if (cond) { pass++; console.log('  ok   ' + name + (extra ? '  ' + extra : '')); }
  else { fail++; console.log('  FAIL ' + name + '  ' + extra); }
}

class KcpClient {
  constructor() {
    this.sock = dgram.createSocket('udp4');
    this.inbox = []; this.seq = 10; this.rpc = 10;
    this.kcp = new KCP(1, out => this.sock.send(out, KCP_PORT, '127.0.0.1'));
    this.kcp.noDelay(1, 10, 2, 1); this.kcp.setWndSize(256, 256); this.kcp.setMtu(1400); this.kcp.setStream(true);
    this.parser = new wire.FrameParser();
    this.tick = null;
  }
  async start() {
    await new Promise(r => this.sock.bind(0, r));
    this.sock.on('message', b => {
      this.kcp.input(b);
      for (;;) {
        const c = this.kcp.recv(); if (!c) break;
        for (const f of this.parser.push(c)) this.inbox.push(f);
      }
    });
    this.tick = setInterval(() => this.kcp.update(Date.now() >>> 0), 10);
  }
  async call(id, obj, wait = 500) {
    const body = proto.encode(id, obj || {});
    const before = this.inbox.length;
    const expect = REQ2RSP.get(id) || 0;
    this.kcp.send(wire.encodeFrame({ type: wire.TYPE_REQUEST, seq: this.seq++, rpcId: this.rpc++, msgId: id, payload: body }));
    this.kcp.update(Date.now() >>> 0);
    const until = Date.now() + wait;
    while (Date.now() < until) {
      const frames = this.inbox.slice(before);
      if (frames.some(f => f.type === wire.TYPE_RESPONSE && f.msgId === expect)) break;
      await sleep(15);
    }
    await sleep(30);
    return this.inbox.slice(before).map(f => {
      let o = null;
      try { o = proto.decode(f.msgId, f.payload); } catch (e) { o = null; }
      return { f, o };
    });
  }
  close() { clearInterval(this.tick); try { this.sock.close(); } catch (e) {} }
}
const resp = frames => frames.find(x => x.f.type === wire.TYPE_RESPONSE) || frames[0] || {};
const get = (frames, msgId) => (frames.find(x => x.f.msgId === msgId) || {}).o;

(async () => {
  proto.load();
  // 1) HTTP login
  const loginRes = await fetch(`http://127.0.0.1:${HTTP_PORT}/api/login?userId=secuser&userName=SecUser&loginTraceId=sec-check`);
  const login = await loginRes.json();
  ok('HTTP /api/login 返回随机 token', login.code === 0 && typeof login.token === 'string' && login.token.startsWith('psecuser-'), String(login.token || '').slice(0, 12) + '...');
  const login2 = await (await fetch(`http://127.0.0.1:${HTTP_PORT}/api/login?userId=secuser`)).json();
  ok('两次登录 token 不同', login.token !== login2.token);
  ok('伪造 userId 被拒', (await (await fetch(`http://127.0.0.1:${HTTP_PORT}/api/login?userId=${encodeURIComponent('../../x')}`)).json()).code !== 0);

  // 2) 103 invalid token rejected
  const b = new KcpClient(); await b.start();
  await b.call(111, { wVn: true, g7n: 'sec-b' }, 250);
  const r103bad = await b.call(103, { X9n: 'not-a-valid-token' }, 350);
  ok('103 无效 token 被拒 (Cvs=7)', get(r103bad, 104) && get(r103bad, 104).Cvs === 7, JSON.stringify(get(r103bad, 104) || {}).slice(0, 80));
  const r105anon = await b.call(105, { M7n: 100000002 }, 350);
  ok('105 未登录进游戏被拒 (Cvs=32)', get(r105anon, 106) && get(r105anon, 106).Cvs === 32, JSON.stringify(get(r105anon, 106) || {}).slice(0, 80));
  const r107anon = await b.call(107, { W5n: 100000002 }, 350);
  ok('107 未登录重连被拒 (Q4n=26)', get(r107anon, 108) && get(r107anon, 108).Q4n === 26, JSON.stringify(get(r107anon, 108) || {}).slice(0, 80));
  b.close();

  // 3) valid token but with another player's character name: must bind own account role
  const a = new KcpClient(); await a.start();
  await a.call(111, { wVn: true, g7n: 'sec-a' }, 250);
  const r103 = await a.call(103, { X9n: login.token, J9n: 'VictimName' }, 350);
  const o103 = get(r103, 104) || {};
  ok('103 有效 token 绑定本账号角色 (忽略他人角色名)', o103.Cvs === 0 && o103.p7n === '100000001', `Cvs=${o103.Cvs} p7n=${o103.p7n}`);
  const r105 = await a.call(105, { M7n: 100000002 }, 500);
  ok('105 进游戏使用会话绑定玩家', get(r105, 106) && get(r105, 106).Cvs === 0);

  // 4) economy fixes
  const rNeg = await a.call(15211, { L8n: 50001, m9n: -100 }, 300);
  const oNeg = get(rNeg, 21049) || {};
  ok('15211 负数量被拒', oNeg.G9n !== 0, 'G9n=' + oNeg.G9n);
  const inv1 = get(await a.call(17423, {}, 300), 22771) || {};
  const bagCount = (o, id) => { const e = (o.Dws || []).find(x => Number(x.s5n) === id); return e ? Number(e.m9n) : 0; };
  ok('15211 负数量未改变 50001', bagCount(inv1, 50001) === 100, 'count=' + bagCount(inv1, 50001));

  const rEx = await a.call(16929, { L8n: 50001, n9n: 1, m9n: 1 }, 300);
  ok('16929 无消耗规则时兑换关闭', (resp(rEx).o || {}).Q4n === 2, JSON.stringify(resp(rEx).o || {}).slice(0, 80));
  const rGift = await a.call(29332, { gps: 50002 }, 300);
  ok('29332 任意赠礼已关闭', (resp(rGift).o || {}).Q4n === 1, JSON.stringify(resp(rGift).o || {}).slice(0, 80));

  const rRes = await a.call(17476, { w5n: 902413 }, 300);
  const oRes = resp(rRes).o || {};
  ok('17476 无材料谐振被拒', oRes.Q4n === 4 && Number(oRes.hOs) === 1, JSON.stringify(oRes).slice(0, 80));

  const rPhBad = await a.call(25666, { w5n: 1001, tHn: [{ L8n: 36000001, m9n: 999999 }] }, 300);
  ok('25666 超持有材料被拒', (resp(rPhBad).o || {}).Q4n !== 0, JSON.stringify(resp(rPhBad).o || {}).slice(0, 80));
  const rPhOk = await a.call(25666, { w5n: 1001, wxu: 36000001, tHn: [] }, 300);
  const oPh = resp(rPhOk).o || {};
  ok('25666 单次 wxu 正确扣 1 个并升级', oPh.Q4n === 0 && oPh.xPs && Number(oPh.xPs.Vws) === 3, JSON.stringify({ Q4n: oPh.Q4n, lv: oPh.xPs && oPh.xPs.Vws }));

  // 5) gacha fixes
  const rOld = await a.call(19232, { t9n: 100088, i9n: 1 }, 300);
  ok('19232 过期限定池被拒 (Q4n=40)', (resp(rOld).o || {}).Q4n === 40, JSON.stringify(resp(rOld).o || {}).slice(0, 60));
  const rArb = await a.call(19232, { t9n: 999999, i9n: 1 }, 300);
  ok('19232 任意池号被拒 (Q4n=1)', (resp(rArb).o || {}).Q4n === 1);
  const rW = await a.call(19232, { t9n: 31, i9n: 10 }, 350);
  const oW = resp(rW).o || {};
  const items = ((oW.tws && oW.tws[0] && oW.tws[0].a9n) || []).map(x => Number(x.L8n));
  const weaponIds = new Set(fs.readFileSync(path.join(ROOT, 'Tables/db_weapon/weaponconf.csv'), 'utf8').split(/\r?\n/).slice(1).map(l => l.split(',')).filter(a => a.length > 1 && a[1]).map(a => Number(a[1])));
  ok('19232 常驻武器池出武器且扣 50002', oW.Q4n === 0 && items.length === 10 && items.every(id => weaponIds.has(id)), 'items=' + items.join(','));

  // 6) dungeon/combat + scene + attributes
  const rD = await a.call(25904, { Cal: 1 }, 300);
  ok('25904 未进入副本不可结算', (resp(rD).o || {}).Q4n !== 0, JSON.stringify(resp(rD).o || {}).slice(0, 60));
  const rScene = await a.call(22643, { brl: 0 }, 300);
  ok('22643 返回真实场景 id (8)', (resp(rScene).o || {}).vjn === 8, 'vjn=' + (resp(rScene).o || {}).vjn);
  const rRole = await a.call(29438, { Q6n: 1402 }, 800);
  const oRole = resp(rRole).o || {};
  const j6 = oRole.J6n || {};
  const atk = (j6.bws || []).find(x => Number(x.Z4n) === 7);
  ok('29438 角色详情+属性正确', oRole.Q4n === 0 && Number(j6.Q6n) === 1402 && !!j6.H8n && atk && Number(atk.e5n) > 0, `Q6n=${j6.Q6n} name=${j6.H8n} atk=${atk && atk.e5n}`);
  const rRe = await a.call(107, { W5n: 100000001 }, 300);
  ok('107 已登录玩家重连成功', get(rRe, 108) && get(rRe, 108).Q4n === 0);
  a.close();

  // 7) store ID allocation must not overwrite existing saves + one-role-per-account in production
  const c = new KcpClient(); await c.start();
  await c.call(111, { wVn: true, g7n: 'sec-c' }, 250);
  const loginNew = await (await fetch(`http://127.0.0.1:${HTTP_PORT}/api/login?userId=newuser&userName=NewUser`)).json();
  const r103new = await c.call(103, { X9n: loginNew.token }, 350);
  ok('新账号 103 无角色 p7n 为空', get(r103new, 104) && get(r103new, 104).Cvs === 0 && get(r103new, 104).p7n === '');
  const r101new = await c.call(101, { v7n: 1, H8n: 'NewSecUser' }, 350);
  const o101new = get(r101new, 102) || {};
  ok('新角色分配 ID=100000003（不覆盖旧档）', o101new.Cvs === 0 && Number(o101new.W5n) === 100000003, `Cvs=${o101new.Cvs} W5n=${o101new.W5n}`);
  const r101again = await c.call(101, { v7n: 1, H8n: 'AnotherSec' }, 350);
  ok('生产模式同账号不可创建第二角色', (get(r101again, 102) || {}).Cvs === 28, 'Cvs=' + (get(r101again, 102) || {}).Cvs);
  c.close();

  // 8) dynamic encrypted CDN index points at the configured host/ports (no stale 10.110.3.108)
  {
    const idxRes = await fetch(`http://127.0.0.1:${HTTP_PORT}/prod/client/abcdefgh/index.json`);
    const b64 = (await idxRes.text()).trim();
    const KEY = Buffer.from('b7e004bb9486769cf4eada26a276a32cc6aef402609b24ef561cfd56d19fd7ed', 'hex');
    const IV = Buffer.from('7e9adce65056003401eed8a6d11d89c5', 'hex');
    const d = crypto.createDecipheriv('aes-256-cbc', KEY, IV); d.setAutoPadding(true);
    const plain = Buffer.concat([d.update(Buffer.from(b64, 'base64')), d.final()]).toString('utf8');
    const doc = JSON.parse(plain); const dd = doc.default || doc;
    const base = `http://127.0.0.1:${HTTP_PORT}`;
    ok('index.json 动态指向配置 HTTP 地址', dd.LoginServers && dd.LoginServers[0] && dd.LoginServers[0].LoginUrl[0] === base, (dd.LoginServers || [{}])[0].LoginUrl);
    ok('index.json 动态写入 KCP 端口且无旧 IP', Array.isArray(dd.UdpPort) && Number(dd.UdpPort[0]) === KCP_PORT && !plain.includes('10.110.3.108'), 'UdpPort=' + JSON.stringify(dd.UdpPort));
  }

  // 9) protocol guard: login requires userId, duplicate Seq rejected, malformed protobuf returns Exception frame
  {
    const noUser = await (await fetch(`http://127.0.0.1:${HTTP_PORT}/api/login`)).json();
    ok('login 缺少 userId 被拒（不共享默认身份）', noUser.code !== 0, JSON.stringify(noUser).slice(0, 80));
    const named = await (await fetch(`http://127.0.0.1:${HTTP_PORT}/api/login?userId=defaultnameuser`)).json();
    ok('login 未传 userName 时使用 userId 而非 dev', named.code === 0 && named.userName === 'defaultnameuser', String(named.userName));

    const g = new KcpClient(); await g.start();
    await g.call(111, { wVn: true, g7n: 'sec-guard' }, 250);
    const raw = (seq, rpc, id, obj) => wire.encodeFrame({ type: wire.TYPE_REQUEST, seq, rpcId: rpc, msgId: id, payload: proto.encode(id, obj || {}) });
    const before = g.inbox.length;
    const dupSeq = g.seq++;
    const rspId = REQ2RSP.get(22643) || 0;
    g.kcp.send(raw(dupSeq, 9001, 22643, { brl: 0 }));
    g.kcp.send(raw(dupSeq, 9002, 22643, { brl: 0 }));
    g.kcp.update(Date.now() >>> 0);
    await sleep(180);
    const dupResp = g.inbox.slice(before).filter(f => f.type === wire.TYPE_RESPONSE && f.msgId === rspId);
    ok('重复 Seq 请求只处理一次（防重放）', dupResp.length === 1, `responses=${dupResp.length}`);

    const beforeBad = g.inbox.length;
    const badSeq = g.seq++;
    g.kcp.send(wire.encodeFrame({ type: wire.TYPE_REQUEST, seq: badSeq, rpcId: 9101, msgId: 22643, payload: Buffer.from([0xff, 0xff, 0xff]) }));
    g.kcp.update(Date.now() >>> 0);
    await sleep(120);
    const exc = g.inbox.slice(beforeBad).find(f => f.type === 3 && f.rpcId === 9101);
    ok('Protobuf 解码失败返回 Exception 帧而非空对象派发', !!exc && Buffer.from(exc.payload).toString('utf8') === 'decode error', exc ? Buffer.from(exc.payload).toString('utf8') : 'no exception');
    g.close();

    // Seq 64-frame window boundaries + old seq + far-future jump cap
    const h = new KcpClient(); await h.start();
    h.seq = 100; // first frame at seq 100
    await h.call(111, { wVn: true, g7n: 'sec-window' }, 250);
    const beforeH = h.inbox.length;
    const sendRaw = (seq, rpc) => {
      h.kcp.send(wire.encodeFrame({ type: wire.TYPE_REQUEST, seq, rpcId: rpc, msgId: 22643, payload: proto.encode(22643, { brl: 0 }) }));
      h.kcp.update(Date.now() >>> 0);
    };
    sendRaw(150, 9201);      // accepted (gap 50)
    sendRaw(85, 9202);       // rejected (diff 65)
    sendRaw(86, 9203);       // rejected (diff 64, window boundary)
    sendRaw(87, 9204);       // accepted (diff 63)
    sendRaw(87, 9205);       // rejected (duplicate 63-behind)
    sendRaw(100, 9206);      // rejected (duplicate handshake seq)
    sendRaw(1500150, 9207);  // rejected (forward gap > 1,000,000 cap)
    sendRaw(151, 9208);      // accepted (next normal)
    await sleep(300);
    const winResp = h.inbox.slice(beforeH).filter(f => f.type === wire.TYPE_RESPONSE && f.msgId === rspId);
    ok('Seq 窗口：64 帧边界/重复/旧帧/远跳重置均正确（仅 150/87/151 被处理）', winResp.length === 3, `responses=${winResp.length}`);
    h.close();

    // Per-session CRC mode: non-empty zero-CRC request is dropped after a CRC-enabled first frame.
    const k = new KcpClient(); await k.start();
    await k.call(111, { wVn: true, g7n: 'sec-crc' }, 250);
    const beforeK = k.inbox.length;
    const zeroSeq = k.seq++;
    k.kcp.send(wire.encodeFrame({ type: wire.TYPE_REQUEST, seq: zeroSeq, rpcId: 9301, msgId: 103, payload: proto.encode(103, { X9n: login.token }), crcForce: 0 }));
    k.kcp.update(Date.now() >>> 0);
    await sleep(100);
    const r0 = k.inbox.slice(beforeK).filter(f => f.type === wire.TYPE_RESPONSE);
    ok('CRC 已启用会话拒绝非空零 CRC 帧', r0.length === 0, `responses=${r0.length}`);
    k.seq = zeroSeq + 1;
    const rNormal = await k.call(103, { X9n: login.token }, 300);
    ok('CRC 已启用会话正常非空 CRC 帧仍可登录', (get(rNormal, 104) || {}).Cvs === 0, JSON.stringify(get(rNormal, 104) || {}).slice(0, 60));
    k.close();
  }

  console.log(`\n[security] ${pass} 通过 / ${fail} 失败`);
  process.exit(fail === 0 ? 0 : 1);
})().catch(e => { console.error('ERR', e); process.exit(2); });
