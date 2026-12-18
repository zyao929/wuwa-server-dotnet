'use strict';
// Mail system protocol-level regression against the C# server (production mode, h5n=2 AES).
// Verifies every mail semantic from MailController.js / MailModel.js:
//   20227 read, 15409 pick attachments, 20816 favorite, 23960 delete; pushes 20632/21273/29079.
const dgram = require('dgram');
const fs = require('fs');
const path = require('path');
const NODE_SRC = process.env.NODE_SRC;
const proto = require(path.join(NODE_SRC, 'proto'));
const { KCP } = require(path.join(NODE_SRC, 'transport/kcp'));
const wire = require(path.join(NODE_SRC, 'transport/wire'));
const cryptoMod = require(path.join(NODE_SRC, 'transport/crypto'));
const KCP_PORT = Number(process.env.KCP_PORT), HTTP_PORT = Number(process.env.HTTP_PORT);
const ROOT = process.env.PROJECT_ROOT, ADMIN = process.env.ADMIN_TOKEN || '';
const NETDEF = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/netdef.json'), 'utf8'));
const REQ2RSP = new Map();
for (let i = 0; i < Math.min(NETDEF.requestIds.length, NETDEF.responseIds.length); i++) REQ2RSP.set(Number(NETDEF.requestIds[i]), Number(NETDEF.responseIds[i]));
const sleep = ms => new Promise(r => setTimeout(r, ms));
let pass = 0, fail = 0;
const ok = (n, c, e = '') => { if (c) { pass++; console.log('  ok   ' + n + (e ? '  ' + e : '')); } else { fail++; console.log('  FAIL ' + n + '  ' + e); } };

async function httpJson(method, path, body, headers = {}) {
  const r = await fetch(`http://127.0.0.1:${HTTP_PORT}${path}`, {
    method, headers: { 'Content-Type': 'application/json', ...headers },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  return { status: r.status, json: await r.json() };
}
async function login(userId, userName) {
  return (await httpJson('GET', `/api/login?userId=${encodeURIComponent(userId)}&userName=${encodeURIComponent(userName)}&loginTraceId=mail`)).json;
}
async function adminSend(playerId, spec) {
  return (await httpJson('POST', '/admin/mail/send', { playerId, ...spec }, { 'X-Admin-Token': ADMIN })).json;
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
      } catch (e) { /* timeouts report */ }
    });
    this.tick = setInterval(() => this.kcp.update(Date.now() >>> 0), 10);
  }
  decodeFrame(f) {
    let plain = f.payload;
    if (this.cipher && f.msgId !== 112) plain = this.cipher.open(f.payload, f.seq);
    return proto.decode(f.msgId, plain);
  }
  async call(id, obj, timeoutMs = 6000) {
    const expect = REQ2RSP.get(id);
    if (!expect) throw new Error('no response mapping for ' + id);
    const body = proto.encode(id, obj || {});
    const seq = this.seq++;
    const payload = (id === 111 || !this.cipher) ? body : this.cipher.seal(body, seq);
    this.kcp.send(wire.encodeFrame({ type: wire.TYPE_REQUEST, seq, rpcId: this.rpc++, msgId: id, payload }));
    this.kcp.update(Date.now() >>> 0);
    const until = Date.now() + timeoutMs;
    while (Date.now() < until) {
      const idx = this.inbox.findIndex(f => f.type === wire.TYPE_RESPONSE && f.msgId === expect);
      if (idx >= 0) {
        const f = this.inbox[idx];
        const o = this.decodeFrame(f);
        if (f.msgId === 112) { this.h5n = o.h5n; this.cipher = new cryptoMod.SessionCipher(Buffer.from(o.Z4n)); }
        this.inbox.splice(0, idx + 1);
        return { o, f };
      }
      await sleep(4);
    }
    throw new Error(`timeout client=${this.tag} msgId=${id}`);
  }
  async pushWait(msgId, timeoutMs = 3000, fromIndex = 0) {
    const until = Date.now() + timeoutMs;
    while (Date.now() < until) {
      for (let i = fromIndex; i < this.inbox.length; i++) {
        const f = this.inbox[i];
        if (f.type === wire.TYPE_PUSH && f.msgId === msgId) {
          const o = this.decodeFrame(f);
          this.inbox.splice(i, 1);
          return o;
        }
      }
      await sleep(10);
    }
    return null;
  }
  pushes(msgId) {
    const out = [];
    for (let i = this.inbox.length - 1; i >= 0; i--) {
      const f = this.inbox[i];
      if (f.type === wire.TYPE_PUSH && f.msgId === msgId) { out.unshift(this.decodeFrame(f)); this.inbox.splice(i, 1); }
    }
    return out;
  }
  async loginAndEnter(token, g7n = 'mail') {
    const r112 = await this.call(111, { wVn: true, g7n });
    if (r112.o.h5n !== 2) throw new Error('h5n != 2');
    const r103 = await this.call(103, { X9n: token });
    const r105 = await this.call(105, { M7n: 0 });
    return { r103: r103.o, r105: r105.o };
  }
  close() { clearInterval(this.tick); try { this.sock.close(); } catch (e) {} }
}
const ids = o => ((o && o.Dws) || []);
function bagCount(o, id) { const e = ids(o).find(x => Number(x.s5n) === id); return e ? Number(e.m9n) : 0; }

(async () => {
  proto.load();
  // ---------- user 1 (seeded by regression python) ----------
  const l1 = await login('mailuser', 'MailUser');
  const c1 = new SecureClient('mailuser'); await c1.start();
  const { r103, r105 } = await c1.loginAndEnter(l1.token);
  ok('登录+进游戏成功', r103.Cvs === 0 && r105.Cvs === 0, `p7n=${r103.p7n}`);
  const list0 = await c1.pushWait(20632, 4000);
  ok('进世界收到 20632 邮件列表推送（初始为空）', !!list0 && Array.isArray(list0.sbs) && list0.sbs.length === 0, list0 ? `mails=${list0.sbs.length}` : 'no push');

  // ---------- admin auth ----------
  const noAuth = await (await fetch(`http://127.0.0.1:${HTTP_PORT}/admin/mail/send`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{}' })).json();
  ok('管理发件无 token 被拒', noAuth.code === 403, JSON.stringify(noAuth));
  const unknownPlayer = await adminSend(999999999, { template: 'compensation' });
  ok('管理发件未知玩家 → 404', unknownPlayer.code === 404, JSON.stringify(unknownPlayer));

  // ---------- send via official text template (configId 400037) ----------
  const s1 = await adminSend(100000001, { template: 'compensation' });
  ok('管理发件 compensation 成功并推送', s1.code === 0 && typeof s1.mailId === 'string' && /^\d+$/.test(s1.mailId) && s1.pushed === 1, `mailId=${s1.mailId} pushed=${s1.pushed}`);
  const mailA = s1.mailId;
  const p21273 = await c1.pushWait(21273, 2500);
  const mA = p21273 && p21273.hbs;
  ok('21273 新邮件推送字段正确（官服文案/附件/状态）',
    !!p21273 && p21273.x9n === 2 && mA && mA.s5n === mailA && mA.tbs === '未領取獎勵補發' && mA.ibs === '《鳴潮》項目組' &&
    mA.P8n.length > 0 && Number(mA.Y4n) === 0 && Number(mA.F6n) === 1 && (mA.nbs || []).length === 1 &&
    Number(mA.nbs[0].s5n) === 50003 && Number(mA.nbs[0].m9n) === 100 && Number(mA.Zxs) > 0 && Number(mA.jb_) > 0 && mA.Rsy === false,
    mA ? `title=${mA.tbs} sender=${mA.ibs} state=${mA.Y4n} att=${JSON.stringify(mA.nbs)}` : 'no push');

  // ---------- read ----------
  const before50003 = bagCount((await c1.call(17423, {})).o, 50003);
  const rRead = await c1.call(20227, { s5n: mailA });
  const oRead = rRead.o;
  ok('20227 阅读成功（Q4n=0, Y4n=1, ebs>0, jb_保留）', oRead.Q4n === 0 && oRead.s5n === mailA && Number(oRead.Y4n) === 1 && Number(oRead.ebs) > 0 && Number(oRead.jb_) === Number(mA.jb_), JSON.stringify(oRead));
  const rRead2 = await c1.call(20227, { s5n: mailA });
  ok('20227 重复阅读 → 400005 (MailAlreadyRead)', rRead2.o.Q4n === 400005, 'Q4n=' + rRead2.o.Q4n);

  // ---------- pick attachments ----------
  const rPick = await c1.call(15409, { I7n: [mailA] });
  ok('15409 领取附件成功（lbs map = 状态位 3）', rPick.o.Q4n === 0 && rPick.o.lbs && Number(rPick.o.lbs[mailA]) === 3, JSON.stringify(rPick.o));
  const after50003 = bagCount((await c1.call(17423, {})).o, 50003);
  ok('附件 50003×100 已入账', after50003 === before50003 + 100, `${before50003} → ${after50003}`);
  const rPick2 = await c1.call(15409, { I7n: [mailA] });
  ok('15409 重复领取 → 400008 (MailAttachmentIsGet)', rPick2.o.Q4n === 400008, 'Q4n=' + rPick2.o.Q4n);

  // ---------- pick before read ----------
  const sB = await adminSend(100000001, { template: 'compensation' });
  const mailB = sB.mailId;
  await c1.pushWait(21273, 2000);
  const rPickUnread = await c1.call(15409, { I7n: [mailB] });
  ok('15409 未读领附件 → 400010 (MailNotRead)', rPickUnread.o.Q4n === 400010, 'Q4n=' + rPickUnread.o.Q4n);
  await c1.call(20227, { s5n: mailB });

  // ---------- no attachment ----------
  const sPlain = await adminSend(100000001, { template: 'plain' });
  const mailP = sPlain.mailId;
  await c1.pushWait(21273, 2000);
  await c1.call(20227, { s5n: mailP });
  const rNoAtt = await c1.call(15409, { I7n: [mailP] });
  ok('15409 无附件邮件 → 400007 (MailNoAttachment)', rNoAtt.o.Q4n === 400007, 'Q4n=' + rNoAtt.o.Q4n);

  // ---------- favorite toggle ----------
  const rFavOn = await c1.call(20816, { s5n: mailB, wsy: true });
  ok('20816 收藏成功（Y4n bit2=4, 保留已读位=5）', rFavOn.o.Q4n === 0 && Number(rFavOn.o.Y4n) === 5 && Number(rFavOn.o.jb_) > 0, JSON.stringify(rFavOn.o));
  const rDelFav = await c1.call(23960, { I7n: [mailB] });
  ok('23960 收藏邮件不可删除 → 400011 (NoMailCanDelete)', rDelFav.o.Q4n === 400011, 'Q4n=' + rDelFav.o.Q4n);
  const rFavOff = await c1.call(20816, { s5n: mailB, wsy: false });
  ok('20816 取消收藏成功（Y4n=1）', rFavOff.o.Q4n === 0 && Number(rFavOff.o.Y4n) === 1, JSON.stringify(rFavOff.o));

  // ---------- delete rules ----------
  const rDelUnclaimed = await c1.call(23960, { I7n: [mailB] });
  ok('23960 未领附件删除 → 400009 (MailAttachmentNotGet)', rDelUnclaimed.o.Q4n === 400009, 'Q4n=' + rDelUnclaimed.o.Q4n);
  const sU = await adminSend(100000001, { template: 'compensation' });
  const mailU = sU.mailId;
  await c1.pushWait(21273, 2000);
  const rDelUnread = await c1.call(23960, { I7n: [mailU] });
  ok('23960 未读删除 → 400010 (MailNotRead)', rDelUnread.o.Q4n === 400010, 'Q4n=' + rDelUnread.o.Q4n);
  await c1.call(20227, { s5n: mailB });
  await c1.call(15409, { I7n: [mailB] });
  const rDelOK = await c1.call(23960, { I7n: [mailB] });
  ok('23960 已读+已领+非收藏删除成功并回 _bs', rDelOK.o.Q4n === 0 && Array.isArray(rDelOK.o._bs) && rDelOK.o._bs.includes(mailB), JSON.stringify(rDelOK.o));
  const rReadGone = await c1.call(20227, { s5n: mailB });
  ok('删除后邮件不存在 → 400004', rReadGone.o.Q4n === 400004, 'Q4n=' + rReadGone.o.Q4n);

  // ---------- batch pick (all-or-nothing) ----------
  const sX1 = await adminSend(100000001, { template: 'compensation' });
  const sX2 = await adminSend(100000001, { template: 'plain', attachments: [{ itemId: 50003, count: 5 }, { itemId: 50003, count: 7 }] });
  await c1.pushWait(21273, 2000); await c1.pushWait(21273, 2000);
  await c1.call(20227, { s5n: sX1.mailId });
  await c1.call(20227, { s5n: sX2.mailId });
  const beforeX = bagCount((await c1.call(17423, {})).o, 50003);
  const rPickBoth = await c1.call(15409, { I7n: [sX1.mailId, sX2.mailId] });
  const afterX = bagCount((await c1.call(17423, {})).o, 50003);
  ok('15409 批量领取 2 封（含同物品合并堆叠）', rPickBoth.o.Q4n === 0 && Number(rPickBoth.o.lbs[sX1.mailId]) === 3 && Number(rPickBoth.o.lbs[sX2.mailId]) === 3 && afterX === beforeX + 112,
    `Q4n=${rPickBoth.o.Q4n} delta=${afterX - beforeX}`);

  // ---------- unknown id / other player's mail ----------
  const rBadRead = await c1.call(20227, { s5n: '987654321' });
  ok('20227 未知邮件 → 400004', rBadRead.o.Q4n === 400004);
  const l2 = await login('otheruser', 'OtherUser');
  const c2 = new SecureClient('otheruser'); await c2.start();
  await c2.loginAndEnter(l2.token);
  await c2.pushWait(20632, 3000);
  const sOther = await adminSend(100000002, { template: 'compensation' });
  const otherMail = sOther.mailId;
  await c2.pushWait(21273, 2000);
  const rCross = await c1.call(20227, { s5n: otherMail });
  ok('玩家 1 访问玩家 2 的邮件 → 400004', rCross.o.Q4n === 400004, `otherMail=${otherMail} Q4n=${rCross.o.Q4n}`);

  // ---------- take limit ----------
  const manyIds = Array.from({ length: 101 }, () => otherMail);
  const rLimit = await c1.call(15409, { I7n: manyIds });
  ok('15409 超过批量上限(100) → 400015 (MailTakeLimit)', rLimit.o.Q4n === 400015, 'Q4n=' + rLimit.o.Q4n);

  // ---------- bag stack full (item 41100011 MaxStackableNum=999, seeded 999) ----------
  const sFull = await adminSend(100000001, { template: 'plain', attachments: [{ itemId: 41100011, count: 1 }] });
  await c1.pushWait(21273, 2000);
  await c1.call(20227, { s5n: sFull.mailId });
  const beforeFull = bagCount((await c1.call(17423, {})).o, 41100011);
  const rFull = await c1.call(15409, { I7n: [sFull.mailId] });
  const afterFull = bagCount((await c1.call(17423, {})).o, 41100011);
  ok('15409 背包堆叠已满 → 400012 且物品/邮件状态不变', rFull.o.Q4n === 400012 && beforeFull === 999 && afterFull === 999, `Q4n=${rFull.o.Q4n} count=${afterFull}`);
  const rDelFull = await c1.call(23960, { I7n: [sFull.mailId] });
  ok('领取失败后附件仍未领，删除 → 400009', rDelFull.o.Q4n === 400009, 'Q4n=' + rDelFull.o.Q4n);

  // ---------- expiry -> 10000 ----------
  const sExp1 = await adminSend(100000001, { template: 'plain', expireSeconds: 1 });
  const sExp2 = await adminSend(100000001, { template: 'compensation', expireSeconds: 1 });
  await c1.pushWait(21273, 2000); await c1.pushWait(21273, 2000);
  await sleep(1300);
  const rExpRead = await c1.call(20227, { s5n: sExp1.mailId });
  ok('过期邮件阅读 → 10000 (MailOutOfDate)', rExpRead.o.Q4n === 10000, 'Q4n=' + rExpRead.o.Q4n);
  const rExpPick = await c1.call(15409, { I7n: [sExp2.mailId] });
  ok('过期邮件领附件 → 10000 (MailOutOfDate)', rExpPick.o.Q4n === 10000, 'Q4n=' + rExpPick.o.Q4n);

  // ---------- favorite limit (config: favoriteSize=100; mailSize=1000) ----------
  const favIds = [];
  for (let i = 0; i < 101; i++) {
    const s = await adminSend(100000001, { template: 'plain' });
    if (s.code !== 0) { ok('批量发信用于收藏上限测试', false, `i=${i} code=${s.code}`); break; }
    favIds.push(s.mailId);
  }
  let favOk = 0, favLimit = 0;
  for (const id of favIds) {
    const r = await c1.call(20816, { s5n: id, wsy: true });
    if (r.o.Q4n === 0) favOk++;
    else if (r.o.Q4n === 400014) { favLimit++; break; }
  }
  ok('20816 收藏达到上限后 → 400014 (MailOverSize)', favOk === 100 && favLimit === 1, `favOk=${favOk} limitCode=${favLimit}`);

  // ---------- autoSendOnCreate: new character receives welcome mail ----------
  const l3 = await login('newmailuser', 'NewMailUser');
  const c3 = new SecureClient('newmailuser'); await c3.start();
  await c3.call(111, { wVn: true, g7n: 'mailnew' });
  await c3.call(103, { X9n: l3.token });
  const r101 = await c3.call(101, { v7n: 1, H8n: 'MailNewbie' });
  await c3.call(105, { M7n: 0 });
  const list3 = await c3.pushWait(20632, 5000);
  const welcome = list3 && list3.sbs && list3.sbs.find(m => m.tbs === '欢迎来到鸣潮');
  ok('新角色自动收到 welcome 邮件（20632 含附件 2×20000）', r101.o.Cvs === 0 && !!welcome && Number(welcome.Y4n) === 0 && (welcome.nbs || []).some(a => Number(a.s5n) === 2 && Number(a.m9n) === 20000),
    welcome ? `id=${welcome.s5n} att=${JSON.stringify(welcome.nbs)}` : `list=${JSON.stringify(list3 && list3.sbs)}`);

  c1.close(); c2.close(); c3.close();
  console.log(`\n[mail] ${pass} 通过 / ${fail} 失败`);
  process.exit(fail === 0 ? 0 : 1);
})().catch(e => { console.error('ERR', e && e.stack || e); process.exit(2); });
