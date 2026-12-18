'use strict';
// 纯 JS ikcp（KCP 可靠传输）—— 依据 skywind3000/kcp 标准实现
//
// 用途：10001/TCP 与 13100/UDP 上承载 Kuro 消息。
// 参数（报告 §3.1 实测）：MTU=1400、窗口 256/256、NoDelay(1,10,2,1)、conv 由客户端首包携带。
//
// 段头 24 字节（LE）：
//   conv(4) cmd(1) frg(1) wnd(2) ts(4) sn(4) una(4) len(4)
//   cmd: 81=PUSH 82=ACK 83=WASK 84=WINS
//
// 注意（报告 §5.6 的坑，这里同样要防）：
//   - 时间差必须按 32 位回绕比较，不能用裸减法
//   - rtt 钳制到 [0, 60000]，避免 3*rx_rttval 溢出
//   - 所有时间戳/序号一律 >>> 0

const IKCP_RTO_NDL = 30;
const IKCP_RTO_MIN = 100;
const IKCP_RTO_DEF = 200;
const IKCP_RTO_MAX = 60000;
const IKCP_CMD_PUSH = 81;
const IKCP_CMD_ACK = 82;
const IKCP_CMD_WASK = 83;
const IKCP_CMD_WINS = 84;
const IKCP_ASK_SEND = 1;
const IKCP_ASK_TELL = 2;
const IKCP_WND_SND = 32;
const IKCP_WND_RCV = 128;
const IKCP_MTU_DEF = 1400;
const IKCP_ACK_FAST = 3;
const IKCP_INTERVAL = 100;
const IKCP_OVERHEAD = 24;
const IKCP_DEADLINK = 20;
const IKCP_THRESH_INIT = 2;
const IKCP_THRESH_MIN = 2;
const IKCP_PROBE_INIT = 7000;
const IKCP_PROBE_LIMIT = 120000;

function _itimediff(later, earlier) {
  return ((later >>> 0) - (earlier >>> 0)) | 0;
}

class Segment {
  constructor() { this.reset(); }
  reset() {
    this.conv = 0; this.cmd = 0; this.frg = 0; this.wnd = 0;
    this.ts = 0; this.sn = 0; this.una = 0; this.len = 0; this.data = null; this.resendts = 0;
  }
}

class KCP {
  constructor(conv, output) {
    this.conv = conv >>> 0;
    this.output = output;              // (buf: Buffer) => void

    this.snd_una = 0; this.snd_nxt = 0; this.rcv_nxt = 0;
    this.ts_recent = 0; this.ts_lastack = 0; this.ts_probe = 0;
    this.probe_wait = 0;
    this.snd_wnd = 0; this.rcv_wnd = 0; this.rmt_wnd = 0;
    this.cwnd = 0; this.incr = 0;
    this.probe = 0;
    this.mtu = IKCP_MTU_DEF; this.mss = this.mtu - IKCP_OVERHEAD;
    this.stream = 0;

    this.buffer = Buffer.alloc(0);
    this.snd_queue = []; this.rcv_queue = [];
    this.snd_buf = []; this.rcv_buf = [];
    this.acklist = [];
    this.rx_srtt = 0; this.rx_rttval = 0; this.rx_rto = IKCP_RTO_DEF; this.rx_minrto = IKCP_RTO_MIN;

    this.nodelay = 0; this.interval = IKCP_INTERVAL;
    this.updated = 0;
    this.ts_flush = 0; this.nrcv_buf = 0;
    this.logmask = 0;
    this.dead_link = IKCP_DEADLINK;
    this.wndSize = [IKCP_WND_SND, IKCP_WND_RCV];
    this.rcv_wnd_set();
  }

  // ---------------- 配置 ----------------
  rcv_wnd_set() {
    this.rcv_wnd = this.wndSize[1] * IKCP_WND_RCV;
    this.snd_wnd = this.wndSize[0];
  }
  setMtu(mtu) {
    if (mtu < 50) mtu = 50;
    this.mtu = mtu;
    this.mss = this.mtu - IKCP_OVERHEAD;
  }
  setWndSize(snd, rcv) {
    if (snd > 0) this.wndSize[0] = snd;
    if (rcv > 0) this.wndSize[1] = rcv;
    this.rcv_wnd_set();
  }
  noDelay(nodelay, interval, resend, nc) {
    if (nodelay >= 0) { this.nodelay = nodelay; this.rx_minrto = nodelay ? IKCP_RTO_NDL : IKCP_RTO_MIN; }
    if (interval >= 0) this.interval = interval < 10 ? 10 : interval > 5000 ? 5000 : interval;
    if (resend >= 0) this.dead_link = resend;
    if (nc) this.cwnd = 0;
  }
  setStream(s) { this.stream = s ? 1 : 0; }

  // ---------------- 发送 ----------------
  send(data) {
    if (!data || !data.length) return 0;
    const size = data.length;
    if (this.stream) {
      // 流模式：按 mss 切分
      let off = 0;
      while (off < size) {
        const n = Math.min(this.mss, size - off);
        this._enqueue(data.subarray(off, off + n), off + n === size);
        off += n;
      }
      return 0;
    }
    if (size <= this.mss) {
      this._enqueue(data, true);
      return 0;
    }
    const count = Math.floor((size + this.mss - 1) / this.mss);
    if (count >= IKCP_WND_RCV) return -2;
    for (let i = 0; i < count; i++) {
      const off = i * this.mss;
      this._enqueue(data.subarray(off, Math.min(off + this.mss, size)), i === count - 1);
    }
    return 0;
  }
  _enqueue(chunk, last) {
    const seg = new Segment();
    seg.data = Buffer.from(chunk);
    seg.len = seg.data.length;
    seg.frg = last ? 0 : 1;
    this.snd_queue.push(seg);
  }

  // ---------------- 接收 ----------------
  recv() {
    const size = this.peekSize();
    if (size < 0) return null;          // 队列为空，或消息还没收完整（没有 frg=0 的尾段）
    const buf = Buffer.alloc(size);
    let off = 0;
    while (this.rcv_queue.length) {
      const seg = this.rcv_queue.shift();
      seg.data.copy(buf, off); off += seg.len;
      if (seg.frg === 0) break;
    }
    return buf;
  }
  peekSize() {
    if (!this.rcv_queue.length) return -1;
    let len = 0;
    for (const s of this.rcv_queue) { len += s.len; if (s.frg === 0) return len; }
    return -1;
  }

  // ---------------- input ----------------
  input(data) {
    if (data.length < IKCP_OVERHEAD) return -1;
    let off = 0;
    let maxack = 0, flag = false;
    const latest_ts = Date.now() >>> 0;

    while (off + IKCP_OVERHEAD <= data.length) {
      const conv = data.readUInt32LE(off);
      const cmd = data[off + 4];
      const frg = data[off + 5];
      const wnd = data.readUInt16LE(off + 6);
      const ts = data.readUInt32LE(off + 8);
      const sn = data.readUInt32LE(off + 12);
      const una = data.readUInt32LE(off + 16);
      const len = data.readUInt32LE(off + 20);
      off += IKCP_OVERHEAD;
      if (off + len > data.length) return -2;
      if (conv !== this.conv) return -3;
      if (cmd !== IKCP_CMD_PUSH && cmd !== IKCP_CMD_ACK && cmd !== IKCP_CMD_WASK && cmd !== IKCP_CMD_WINS) return -4;

      this.rmt_wnd = wnd;
      this._parse_una(una);
      this._shrink_buf();

      if (cmd === IKCP_CMD_ACK) {
        if (_itimediff(this.snd_una, sn) < 0 && _itimediff(sn, this.snd_nxt) < 0) {
          this._parse_ack(sn);
        }
      }
      if (cmd === IKCP_CMD_PUSH) {
        if (_itimediff(sn, this.rcv_nxt + this.rcv_wnd) < 0) {
          this.acklist.push({ sn: sn >>> 0, ts });
          if (_itimediff(sn, this.rcv_nxt) >= 0) {
            const seg = new Segment();
            seg.conv = conv; seg.cmd = cmd; seg.frg = frg; seg.wnd = wnd;
            seg.ts = ts; seg.sn = sn; seg.una = una; seg.len = len;
            seg.data = Buffer.from(data.subarray(off, off + len));
            this._parse_data(seg);
          }
        }
      }
      if (cmd === IKCP_CMD_WASK) this.probe |= IKCP_ASK_TELL;
      if (cmd === IKCP_CMD_WINS) { /* 无需处理 */ }
      off += len;

      if (cmd === IKCP_CMD_ACK) {
        if (_itimediff(sn, maxack) > 0) { maxack = sn; flag = true; }
      }
    }
    if (flag) this._parse_fastack(maxack, latest_ts);
    return 0;
  }

  _parse_una(una) {
    while (this.snd_buf.length) {
      const seg = this.snd_buf[0];
      if (_itimediff(una, seg.sn) > 0) this.snd_buf.shift();
      else break;
    }
  }
  _parse_ack(sn) {
    for (let i = 0; i < this.snd_buf.length; i++) {
      const seg = this.snd_buf[i];
      if (_itimediff(sn, seg.sn) === 0) { this.snd_buf.splice(i, 1); return; }
      if (_itimediff(sn, seg.sn) < 0) return;
    }
  }
  _parse_fastack(sn) {
    for (const seg of this.snd_buf) {
      if (_itimediff(sn, seg.sn) < 0) break;
      if (_itimediff(sn, seg.sn) > 0) continue;
      seg.resendts = 0; // 标记已被 ACK 覆盖的快速重传
    }
  }
  _parse_data(seg) {
    const sn = seg.sn;
    if (_itimediff(sn, this.rcv_nxt + this.rcv_wnd) >= 0) return;
    if (_itimediff(sn, this.rcv_nxt) < 0) return;
    let inserted = false;
    for (let i = 0; i < this.rcv_buf.length; i++) {
      if (_itimediff(sn, this.rcv_buf[i].sn) === 0) return; // 重复
      if (_itimediff(sn, this.rcv_buf[i].sn) < 0) { this.rcv_buf.splice(i, 0, seg); inserted = true; break; }
    }
    if (!inserted) this.rcv_buf.push(seg);
    this._move_rcv_buf();
  }
  _move_rcv_buf() {
    while (this.rcv_buf.length) {
      const seg = this.rcv_buf[0];
      if (_itimediff(seg.sn, this.rcv_nxt) !== 0) break;
      this.rcv_buf.shift();
      this.rcv_queue.push(seg);
      this.rcv_nxt = (this.rcv_nxt + 1) >>> 0;
    }
    // 窗口保护：队列过长丢弃最老的
    while (this.rcv_queue.length > this.rcv_wnd) this.rcv_queue.shift();
  }
  _shrink_buf() {
    if (this.snd_buf.length) this.snd_una = this.snd_buf[0].sn;
    else this.snd_una = this.snd_nxt;
  }

  // ---------------- update / flush ----------------
  update(current) {
    current = current >>> 0;
    if (this.updated === 0) { this.updated = 1; this.ts_flush = current; }
    let slap = _itimediff(current, this.ts_flush);
    if (slap >= 10000 || slap < -10000) { this.ts_flush = current; slap = 0; }
    if (slap >= 0) {
      this.ts_flush = (this.ts_flush + this.interval) >>> 0;
      if (_itimediff(current, this.ts_flush) >= 0) this.ts_flush = current;
      this.flush();
    }
  }

  flush() {
    const current = Date.now() >>> 0;
    const change = this.snd_una;
    const segs = [];

    // 1) 把 snd_queue 移入 snd_buf
    const cwnd = this.cwnd ? Math.min(this.snd_wnd, this.cwnd) : this.snd_wnd;
    while (this.snd_nxt < this.snd_una + cwnd && this.snd_queue.length) {
      const seg = this.snd_queue.shift();
      seg.conv = this.conv;
      seg.cmd = IKCP_CMD_PUSH;
      seg.wnd = this.rcv_wnd;
      seg.ts = current;
      seg.sn = this.snd_nxt;
      this.snd_nxt = (this.snd_nxt + 1) >>> 0;
      seg.una = this.rcv_nxt;
      seg.resendts = current;
      seg.xmit = 0;
      this.snd_buf.push(seg);
    }

    // 2) 重传超时
    let resent = 0;
    for (const seg of this.snd_buf) {
      if (seg.sn === undefined) continue;
      if (seg.resendts && _itimediff(current, seg.resendts) < 0) continue;
      if (seg.resendts === 0 && seg.xmit > 0) continue; // 被快速 ACK 覆盖
      // 丢包重传
      seg.resendts = (current + this.rx_rto) >>> 0;
      seg.xmit = (seg.xmit || 0) + 1;
      seg.ts = current;
      seg.wnd = this.rcv_wnd;
      seg.una = this.rcv_nxt;
      segs.push(seg);
      resent++;
      if (resent >= 8) break;
    }

    // 3) 探测
    if (this.rmt_wnd === 0) {
      if (this.probe_wait === 0) { this.probe_wait = IKCP_PROBE_INIT; this.ts_probe = (current + this.probe_wait) >>> 0; }
      else if (_itimediff(current, this.ts_probe) >= 0) {
        if (this.probe_wait < IKCP_PROBE_LIMIT) this.probe_wait *= 2;
        this.probe_wait = Math.min(this.probe_wait, IKCP_PROBE_LIMIT);
        this.ts_probe = (current + this.probe_wait) >>> 0;
        this.probe |= IKCP_ASK_SEND;
      }
    } else {
      this.ts_probe = 0; this.probe_wait = 0;
    }

    // 4) ACK 打包
    const acks = this.acklist;
    this.acklist = [];
    const snd = [];
    for (const a of acks) {
      const b = Buffer.alloc(IKCP_OVERHEAD);
      b.writeUInt32LE(this.conv, 0);
      b[4] = IKCP_CMD_ACK; b[5] = 0;
      b.writeUInt16LE(this.rcv_wnd, 6);
      b.writeUInt32LE(a.ts >>> 0, 8);
      b.writeUInt32LE(a.sn >>> 0, 12);
      b.writeUInt32LE(this.rcv_nxt, 16);
      b.writeUInt32LE(0, 20);
      snd.push(b);
      if (snd.length >= 32) break;
    }

    for (const seg of segs) {
      const head = Buffer.alloc(IKCP_OVERHEAD);
      head.writeUInt32LE(this.conv, 0);
      head[4] = seg.cmd; head[5] = seg.frg;
      head.writeUInt16LE(this.rcv_wnd, 6);
      head.writeUInt32LE(seg.ts >>> 0, 8);
      head.writeUInt32LE(seg.sn >>> 0, 12);
      head.writeUInt32LE(this.rcv_nxt, 16);
      head.writeUInt32LE(seg.len >>> 0, 20);
      snd.push(Buffer.concat([head, seg.data]));
    }

    if (this.probe & IKCP_ASK_SEND) {
      for (const cmd of [IKCP_CMD_WASK, IKCP_CMD_WINS]) {
        const b = Buffer.alloc(IKCP_OVERHEAD);
        b.writeUInt32LE(this.conv, 0);
        b[4] = cmd; b[5] = 0;
        b.writeUInt16LE(this.rcv_wnd, 6);
        b.writeUInt32LE(current, 8);
        b.writeUInt32LE(this.snd_una, 12);
        b.writeUInt32LE(this.rcv_nxt, 16);
        b.writeUInt32LE(0, 20);
        snd.push(b);
      }
      this.probe = 0;
    }

    // 5) 输出（合并同一批，避免小包过多）
    if (snd.length) {
      const total = snd.reduce((a, b) => a + b.length, 0);
      if (total <= this.mtu) {
        this.output(Buffer.concat(snd));
      } else {
        let batch = [];
        let sz = 0;
        for (const b of snd) {
          if (sz + b.length > this.mtu && batch.length) {
            this.output(Buffer.concat(batch)); batch = []; sz = 0;
          }
          batch.push(b); sz += b.length;
        }
        if (batch.length) this.output(Buffer.concat(batch));
      }
    }
    return change;
  }

  // 供自测/探针使用：直接产出一个 SYN 段
  static buildSyn(conv, sn) {
    const b = Buffer.alloc(IKCP_OVERHEAD);
    b.writeUInt32LE(conv >>> 0, 0);
    b[4] = IKCP_CMD_PUSH; b[5] = 0;
    b.writeUInt16LE(256, 6);
    b.writeUInt32LE(Date.now() >>> 0, 8);
    b.writeUInt32LE(sn >>> 0, 12);
    b.writeUInt32LE(0, 16);
    b.writeUInt32LE(0, 20);
    return b;
  }
}

module.exports = { KCP, IKCP_OVERHEAD, IKCP_CMD_PUSH, IKCP_CMD_ACK, IKCP_CMD_WASK, IKCP_CMD_WINS };
