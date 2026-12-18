# 端到端 + 9 路并发 + 重启恢复实测报告

> 测试对象：`dist/linux-arm64/wuwa-server`（生产模式，非 DEV：`WUWA_DEV_MODE` 未设，`WUWA_ENCRYPT_TYPE` 未设 → 使用实现默认 `h5n=2` AES 会话）。
> 测试脚本：`scripts/e2e_stress.py`（编排、重启服务器）+ `scripts/e2e_stress.js`（9 个加密 KCP 客户端）；测试存档为隔离临时目录（`account=stressuser, player=100000001, 50001=100, 贝币=20000`）。

## 1. 实测输出

### Phase 1：登录 → KCP 握手/AES → 拉表 → 9 路并发经济

```
=== Phase 1: login -> h5n=2 -> tables -> 9-way concurrent economy ===
    ok   9 路并发各自 HTTP 登录拿到 token
    ok   9 路 KCP 握手 h5n=2 + 加密 103/105 全部成功  9/9
    ok   拉表：25069 卡池 / 29540 商店 / 17423 背包（加密通道）  pools=24 shops=39 goods=566 50001=100 coin=20000
    ok   并发经济：18 次购买恰好成功 13 次（20000/1500）  ok=13 fail=5
    ok   并发经济：18 次十连恰好成功 10 次（100/10）  ok=10 fail=8
    ok   并发读 180 次全部成功  ok=180
    ok   并发后余额精确：50001=0, 贝币=500+抽卡三星贝币, 商品=13  50001=0 coin=500(gachaCoin=0) item41100011=13
  E2E_SUMMARY {"clients":9,"totalRequests":247,"economyRequests":216,"wallMs":531,"reqPerSec":407,
    "p50":15,"p95":61,"p99":101,"max":108,
    "counts":{"buyOk":13,"buyFail":5,"gachaOk":10,"gachaFail":8,"readOk":180,"readFail":0,"coinFromGacha":0},
    "final":{"50001":0,"41100011":13,"coin":500}}
  [e2e-phase1] 7 通过 / 0 失败
```

> 备注：抽卡 3★ 物品池含贝币（itemId=2, QualityId=3），单抽最多 +1 贝币，因此测试把抽卡产出的贝币（`coinFromGacha`）从期望里单列；本次 100 抽产出 0 个贝币。购买 13 次花费 13×1500=19500，余额 500 精确闭合。

### Phase 2：杀进程重启（同一存档目录）→ 旧 token/新登录/存档/新角色 ID

```
=== Phase 2: server restart -> restore token/session/save checks ===
    ok   重启后旧 token 失效 (Cvs=7)  Cvs=7
    ok   重启后重新登录并进入世界  p7n=100000001
    ok   重启后存档恢复：50001=0, 贝币与重启前一致, 商品=13  50001=0 coin=500(before=500) item=13
    ok   重启后配表仍可读：卡池 24  pools=24
    ok   重启后新账号 103 无角色  Cvs=0
    ok   重启后新角色 ID=100000002（旧档 100000001 未覆盖）  Cvs=0 W5n=100000002
  [e2e-phase2] 6 通过 / 0 失败
```

## 2. 真实服务端日志（`/tmp/wuwa_e2e_server.log`，两次启动）

```
08:24:24 [store] loaded 1 players, nextId=100000002
08:24:24 [boot] proto 3919 messages / config 2054 tables / players 1
08:24:24 [skeletons] registered 1324 fallback handlers (echo groups 135)
08:24:24 [role] names preloaded: 90 in 615ms
08:24:25 [boot] handlers registered: 1324
08:24:25 [kcp] game link ready on 13270/udp (bind 127.0.0.1, maxSessions=2000, perIp=16, idle=600000ms)
08:24:25 [boot] mode=prod encryption=AES-256-ECB host=127.0.0.1 http(local)=15570 fetchHost=127.0.0.1 legacyPorts=False
08:24:26 [http] listen 127.0.0.1:15570（/api/ping, /api/login, /health, CDN index）
08:24:27 [udp] new session conv=1 from 127.0.0.1:48429
...（共 9 个新会话）
08:24:27 [103] login account=stressuser -> player 100000001   ×9
08:24:29 [store] loaded 1 players, nextId=100000002
08:24:30 [boot] ... / [kcp] game link ready on 13270/udp / [http] listen ...
08:24:32 [udp] new session conv=1 from 127.0.0.1:34043
08:24:32 [103] login account=stressuser -> player 100000001
08:24:32 [udp] new session conv=1 from 127.0.0.1:46164
08:24:32 [101] created account=newuser2 player=100000002 name=AfterRestart
```

## 3. 统一调度锁：正确性、死锁与性能

**锁序**（全项目唯一的跨锁嵌套顺序）：

```
UdpKcpServer._gate (收包/KCP tick/推送)
  └─> GameRuntime.Gate (Dispatcher.Dispatch，经济操作串行)
        └─> PlayerStore._gate / GameConfig._gate / TokenStore._gate
```

- 定时推送（`EnterWorld` 的 `Task.Delay` 回调）只拿 `Kcp.Sync`，不拿 `GameRuntime.Gate`；
- HTTP 登录（`TokenStore` / 限频器）只拿各自锁，不进入 `Gate`；
- 没有反向顺序（`Gate` 内不会再拿 `Kcp._gate`），因此不构成环，测试期间无卡死/超时。
- **代价**：所有 handler 执行与响应编码在 `GameRuntime.Gate` 内串行。实测 9 个加密 KCP 客户端并发 216 个混合请求（36 次扣费 + 180 次读）：耗时 **531 ms**，约 **407 req/s**，p50 **15 ms**、p95 **61 ms**、p99 **101 ms**、max **108 ms**；扣费结果精确（13/18 购买成功、10/18 十连成功），无超扣/超发/负余额。
- 该锁粒度对 9 人级别的私服足够；如果扩到几十人且都在高频读表，可把只读 handler 与解码/编码移出 `Gate`、按账号分段锁（需要同时保留同账号经济操作的原子性）。当前实现优先保证经济正确性。

## 4. 备注

- 若把 `WUWA_DEV_MODE` 打开，9 个测试连接会绕过 HTTP token；本测试**未开启** DEV 模式，全部使用 `/api/login` token + `h5n=2` + AES。
- 服务端本次日志中也验证了重启时的 `store loaded 1 players`（ID 计数延续 `100000002`），以及旧 token 在重启后失效（TokenStore 仅进程内保存；重启后需重新 `/api/login`）。
