# 鸣潮 3.8 私服服务端 · 全面检查报告

- 检查对象：`鸣潮3.8私服_服务端_2026-11-18_完整备份(1).zip`
  - SHA-256：`aeb8b1e07af67f634d0406837607ad3fbaa2d1ac33480d746347b2277f4a0224`（与提供值一致，`zipfile.testzip()` 无坏条目）
  - 解压：16,430 个文件 / 1,222.6 MB；其中 `1_服务端代码/src` 共 240 个 JS，排除 `_archive_src_src` 后约 19,815 行（service 12,080 行 / tools 5,255 行）
- 检查环境：Linux 容器，Node `v24.19.0`（包内自带的是 Windows `runtime/node.exe`，本机用系统 Node 运行同一份 JS）
- 解包审计副本：`/root/游戏/audit_38_server_20261218/鸣潮3.8私服_服务端_2026-11-18/`
- 检查方式：静态通读核心代码 → 隔离端口启动 → HTTP 冒烟 → 官方回归套件 → 编写独立 harness 逐项动态复现 → 配表/文档/测试交叉核对
- 原始 zip 未修改；审计副本里的 `data/players` 每轮实验后已从备份恢复（当前存档 43 个 `.json`，另有打包残留的嵌套目录 `data/players/players/`，内含 43 个旧副本；服务端只扫描第一层 `.json`，不会加载嵌套目录）

---

## 一、结论速览

**定位判断：这是一个“能启动、部分核心链路自测通过、但存在大量未收口逻辑和严重经济/权限漏洞”的开发/单机演示版，不是可对外开服的成品。**

| 维度 | 结论 |
|---|---|
| 包完整性 | 通过（zip 无损坏、启动依赖齐全、自带 Node 运行时与 node_modules） |
| 可启动性 | 通过（Linux 隔离端口冷启动约 2 s 就绪，5 个端口监听正常，RSS 约 0.6~1 GB） |
| 协议/编码 | 3919 个 msgId 全部载入；1324 个 handler 注册；669 个真实 handler 审计配对/解码 0 错误；repeated 守卫通过 |
| 核心链路自测 | 传输/进世界/背包/角色/商店/抽卡/大世界/副本等 17 项通过；rep-guard、audit 单独通过；full-smoke 未跑 |
| 安全（公网/多人） | **不合格**：默认明文 + 全端口 0.0.0.0 + 登录/角色归属可绕过 + 无会话上限 |
| 经济/数据一致性 | **不合格**：至少 12 处可无限刷资源；新角色可覆盖老存档（**P0 数据丢失**） |
| 文档与实测一致性 | **不合格**：入口文档仍保留 99.5% 旧口径；回归耗时/推送帧数与实际不符；部分“通过”其实是恒 exit 0 的探针 |
| 总体建议 | 先修 P0（存档覆盖、鉴权、经济漏洞）再谈局域网联机；公网部署前必须完成 P1 加固 |

**动态复现的 16 项关键缺陷（全部成功）：**

| # | 复现项 | 结果 |
|---|---|---|
| A | 103 用**无效 token** + 已知角色名登录 | 返回 `p7n=100000001`，session 绑定到该玩家 |
| B | 105 空 session + `M7n=100000002` | `Cvs=0`，绑定该玩家 |
| C | 107 空 session + `W5n=100000003` | `Q4n=0`，绑定该玩家 |
| D | 15211 使用道具 `m9n=-100` | G9n=0，50001 从 100 → 200 |
| E | 16929 物品兑换（3 次） | 50001 从 200 → 203，无任何消耗 |
| F | 29332 角色赠礼两次 + 假物品 99999999 | 50002 +2；`items["99999999"]` 被写入背包 |
| G | 17360 对未拥有角色 1512 传空材料 | 角色 1512 被自动创建并保存 |
| H | 17476 武器谐振不带材料 | reson 1 → 2，只扣贝币 4000，材料 5 → 5 |
| I | 25666 声骸升级只传 `wxu` / 传未持有材料 999999 个 | 声骸从 Lv3 直接升到 Lv15；材料从 5 扣到 0，但经验按 999999 个计算 |
| J | 21223 声骸副词条洗练 | 成功，背包完全不变（免费洗练） |
| K | 27747 对同一弃置声骸连续传 999999 | `p.refine.stacks` 0 → 1,999,998 |
| L | 19232 抽卡，`pity5=77` 时抽 1 次 | 直接出 5★（应为第 80 抽硬保底，实际第 78 抽强制） |
| M | 19232 抽常驻武器池 `poolId=31` ×10 | 出现 2 个角色、0 把武器，且扣的是 50001 角色票 |
| N | 22643 请求场景数据（玩家 sceneId=8） | 返回 `vjn=1`（`ctx.store` 未注入） |
| O | 25904 同一副本连续结算两次 | 两次均成功，掉落 5 件 + 3 件，`claimCount` 递增 |
| P | 25622 主词条洗练 `zrc=0` | Q4n=0，免费洗练 |

另有单独复现：**新进程 `Store.create()` 生成 `playerId=100000001`，把原有 29,009 字节的 `100000001.json` 覆盖成 512 字节新档**（此前 `byId.size=0`）。

---

## 二、严重问题（P0）

### P0-1 新角色直接覆盖已有存档（数据丢失）

- 位置：`src/state/player.js:54-61`
  ```js
  create({ accountId, name, sex }) {
    const id = 100000000 + this.byId.size + 1;   // ← 只看内存缓存条数
    const p = new Player({ playerId: id, accountId, name, sex });
    ...
    this.save(p);                                 // ← 覆盖同名文件
  }
  ```
- 问题：`byId` 只是“本进程访问过的玩家”缓存，启动时为空、`findByAccount/listByAccount` 扫目录时**未填充 `byId`**。服务重启后第一个建角请求（或登录一个没有角色的新账号后 101 建角）就会算出 `100000001`，覆盖真实玩家 `100000001.json`。`getByName` 也是先扫目录但只 `byId.set` 命中的那一个，`byId.size` 仍然远小于真实玩家数。
- 实测：复制 `100000001.json` 到隔离目录，调用 `new Store().create({accountId:'acc_new',name:'新玩家测试'})` → 返回 `playerId: 100000001`，原 29,009B 存档被 512B 新档覆盖（`overwritten: true`）。
- 修法：
  1. 启动时完整扫描 `data/players` 收集所有 playerId（或维护 `next_id.json`/原子计数器），新 ID 取 `max(playerId)+1`，并避免覆盖已存在文件；
  2. `create()` 前 `existsSync(this._file(id))` 仍冲突则继续递增；
  3. 存档写入用“临时文件 + rename”原子替换，并加 `.bak`。

### P0-2 登录鉴权形同虚设，可按角色名接管任意账号

- 位置：`src/service/login.js:64-102`（103 登录）
  ```js
  const rec = tokenStore.resolve(token);
  let accountId = rec ? rec.userId : (tokens.get(token) || token || `acc_${Date.now()}`); // 无效 token 直接当账号
  let player = store.getByName(req.J9n || '') || null;   // ← 名字命中即绑定，不检查归属
  ...
  if (player) { ctx.session.playerId = player.playerId; ... }
  ```
- 问题：
  - 传入任意 token 都能继续；`tokens` Map 从未写入，等于死代码；
  - 只要知道角色名（`J9n`），就会把该角色绑定到当前 session，不管 token 对应的是哪个账号；
  - 即使 token 合法（来自 `/api/login`），用该 token 配上别人的角色名仍会命中后者；
  - 服务重启后所有 token 失效，但旧 token/伪造 token 仍可凭名字登录，TTL 与随机 token 均被旁路。
- 实测（harness A）：`token='totally-invalid-token'`, `J9n='Amwle43fn'` → 返回 `p7n=100000001`，`session.playerId=100000001`。
- 修法：`tokenStore.resolve(token)` 返回空时必须直接返回登录失败（例如 `Cvs=7`）；去掉 `store.getByName` 的“先按名字找”分支，只按 token 解析出的 `userId` → `findByAccount(accountId)` 找角色；如必须支持名字登录，至少校验 `player.accountId === accountId`。

### P0-3 105 / 107 可凭请求里的 playerId 越权进入任意玩家

- 位置：`src/service/login.js:159-190`（105）、`:195-204`（107）
  ```js
  const pid = ctx.session.playerId || req.M7n || 0;   // 105：未绑定就信任请求
  ...
  const p = store.get(req.W5n || 0);                   // 107：完全不校验会话
  ...
  ctx.session.playerId = p.playerId;
  ```
- 实测（harness B/C）：空 session 发 `{M7n:100000002}` 返回 `Cvs=0` 并绑定 100000002；发 `{W5n:100000003}` 返回 `Q4n=0` 并绑定 100000003。
- 影响：任意未登录 UDP 客户端都可以枚举 `100000001..` 接管他人存档（100000001 开始为连续 ID），并调用全部业务接口。
- 修法：105、107 一律只允许使用登录成功时写入的 `session.playerId`，且校验 `p.accountId === session.accountId`；忽略请求里的 `M7n/W5n`；107 还必须校验 token/重连凭据。

### P0-4 经济系统多处可无限刷资源（核心状态无消耗/无归属校验）

以下均为动态复现或明确代码证据：

| 接口 | 位置 | 缺陷 | 影响 |
|---|---|---|---|
| 15211 使用道具 | `src/service/inventory.js:167-181` | `need = count || 1` 未限制正数；`rec.count -= need`。传 `m9n=-100`，判定 `rec.count < -100` 为假，数量反而增加 | 任意持有类道具、抽卡券、货币可负数刷 |
| 16929 物品兑换 | `src/service/inventory_extra.js:95-125` | 读 `itemexchangecontent`（仅 `ItemId/Times/GainCount`），直接 `p.items[itemId].count += GainCount*times`，**没有任何消耗逻辑**，`itemexchangelimit` 加载后未使用 | 50001/50002/50003 等兑换物品反复请求无限发放 |
| 29332 角色赠礼 | `src/service/role_extra.js:186-204` | `gps` 直接当物品 ID 往 `p.items[giftId]` +1；无礼包/角色/次数/物品存在性校验，`f.gift[giftId]=1` 每次覆盖 | 任意道具 ID 无限发放（包括不存在的 99999999） |
| 25904 副本结算 | `src/service/combat.js:132-166` | 不校验是否已进入该副本（`curInstId`）、不校验冷却/次数/战斗结果，也不做幂等；每次调用都 `rollDrops(首通5/重复3)` 并直接写 `p.items` | 反复调用即可无限刷 `dropunit` 里全部物品（含高价值） |
| 25666 声骸升级 | `src/service/phantom_growth.js:173-216` | 素材循环不检查持有量：`gain += exp*i n`，扣减只 `Math.max(0, 持有 - n)`；不存在的经验材料也照样加经验；`!mats.length && itemId` 时直接 `gain = expOfItem(itemId)` 完全不扣 | 不持有/1 个材料即可把声骸升满；`wxu` 单独调用=免费经验 |
| 17476 武器谐振 | `src/service/weapon_extra.js:119-187` | `if (entries.length && paid < next.consume)`：客户端不带 `cjn/tHn` 时 `entries.length=0`，直接跳过材料校验 | 每次只扣贝币即可免费升谐振（实测 reson 1→2） |
| 27747 声骸精炼 | `src/service/phantom_growth.js:308-325` | 对同一 `uniqId` 可重复提交，`cnt` 不做 1 的限制，`consumed += cnt` 直接累加 `p.refine.stacks` | 1 个声骸 + 2 次请求 → 精炼栈 199 万 |
| 27203 批量精炼 | `src/service/phantom_extra2.js:119-143` | 注释自认“私服不强制扣稀有货币，只记录”，`cnt = Math.max(1, m9n)` 无上限，也无持有/次数限制 | `cal.refined` 无限增长 |
| 25622 主词条洗练 | `src/service/phantom_growth.js:280-306` | 消耗道具由客户端 `req.zrc` 指定，`zrc=0` 时跳过消耗；只扣 1 个，不校验应扣物品 | 免费/用任意垃圾道具无限洗主词条 |
| 21223 副词条洗练 | `src/service/phantom_growth.js:356-379` | 完全没有消耗逻辑 | 无限免费洗副词条 |
| 17121 批量洗练 | `src/service/phantom_growth.js:381-...` | 没有材料时仍洗练，`spend=Math.min(has,done)` 只扣拥有的部分 | 0 材料也可完成洗练 |
| 17360 角色升级（含 roleOf 自动创建角色） | `src/service/role.js:82-104, 166-208` | `roleOf()` 对配表中任意 roleId 自动建角色；升级材料列表对**同一物品重复条目不做累计检查**（每项单独 `bagCount < cnt`），第一项扣光后其余项的 `bagSpend` 为空操作但经验照算 | ①任意未拥有角色可白拿；②重复材料条目可拿 N 倍经验只扣 1 份 |
| 17152 角色突破 | `src/service/role.js:114-133` | 仅校验等级到顶，无任何材料/贝币消耗 | 突破全部免费 |
| 25868 技能升级 | `src/service/role.js:136-163` | 只按 `等级=技能点` 简化记账，不消耗材料、不校验 `skillId` 合法性、上限硬编码 10（注释自认占位） | 任意 skillId 可刷；升级免费 |
| 17339 共鸣链 | `src/service/role.js:211-226` | 直接 `chain += 1` 到 6，无信物/材料消耗 | 免费满命 |
| 20817 / 27489 葫芦皮肤 | `src/service/phantom_extra2.js:177-204` | 全部皮肤直接置为已拥有；穿戴只检查皮肤 ID 存在，不检查拥有权 | 全皮肤免费解锁/穿戴 |
| 22400 声骸皮肤 | `src/service/phantom_extra2.js:146-175` | 仅当皮肤在配表中且对应声骸存在时校验类型；不检查拥有权，配表中不存在的 skinId 也能写入；`iHn` 可改默认皮肤 | 任意皮肤免费使用 |

- 另有 `21385` 武器穿戴（`src/service/weapon_extra.js:189-212`）：只检查角色/武器存在，不检查同武器是否已装备到其他角色，也不限制 `slot` 范围；同一把武器可复制给多个角色。`25608` 声骸装备也不校验角色是否拥有、`pos` 是否 1..5。
- 修法（共性）：所有“发物品/加状态”路径必须在服务端锁定消耗来源与数量（正数、上限、归属、幂等键），材料校验先汇总再扣、失败整体回滚；所有洗练/精炼的消耗物品由服务端配表决定，不用请求字段；对奖励类接口加次数/冷却/副本状态校验；`p.roles` 只能通过抽卡/商店/系统发放创建，养成接口不得自动建角色。

### P0-5 抽卡核心规则错误（概率展示与实际不符）

- 位置：`src/service/gacha.js:263-325`
  1. **5★ 保底 off-by-one**：`st.pity5 += 1` 后又用 `fiveStarRate(st.pity5 + 1, ...)` 与 `st.pity5 + 1 >= hardPity`。
     - 第 78 抽进入时 pity5 由 77 变 78，查 `n=79`，`n >= SOFT.force(79)` 直接返回 1 → **第 78 抽强制 5★**（承诺 80 抽硬保底、1-65 抽 0.8% 的整条软保底曲线整体前移 1 抽）；
     - 新手池同理：`n >= 50` 使第 49 抽强制（承诺 50 抽硬保底）；
     - 4★ 的 `pity4 >= 10` 不受影响，是第 10 抽正确。
     - 实测：设 `pity5=77` 后抽 1 次直接得到 5★ 角色（harness L）。
  2. **常驻武器池被当成角色池**：`costOf()` 只认 `POOL_DEF`（12 个 3.8 限定池），否则 `poolId >= 200000` 才判武器；常驻武器池 ID 是 `31~35 / 3031~3035`（`gachaviewinfo.Type=5`），于是：
     - 扣的是角色票 50001（应为 50002）；
     - `rollOne` 的 `isWeaponPool` 同样只认 `POOL_DEF` → 5★/4★/3★ 全部按角色池抽，出角色而不是武器。
     - 实测：`poolId=31` 十连得到 2 个角色、0 把武器，扣 50001 ×10（harness M）。
  3. **任意 poolId 可抽**：19232 不校验 `poolId` 是否在下发池列表中；`costOf` 对未知池默认角色票，`poolKind` 默认 standard，可抽任何虚构池号。
  4. **没有开放时间校验**：`PITY/PHASE` 时间轴写死 2026-11-12 ~ 2026-12-21，`currentPhase()` 只用于 25069 展示；`NotInOpenTime` 常量从未使用，过期的上半期池（100088~100093）和未开放池都能抽。
  5. **抽到的武器进不了武器栏**：`applyGachaResults()`（`src/service/gacha.js:163-185`）只把“角色表里有的”写入 `p.roles`，其余一律 `addItemRaw` 进 `p.items`。整个服务端只有 `login.js:139` 和从未被调用的 `weapon_growth.grantStarterWeapon()` 会写 `p.weapons`，而 `28901` 武器列表只读 `p.weapons`。因此抽卡/商店得到的武器未进入武器列表，也未接入装备/升级/谐振链路。
  6. `25069` 的 `_9n`（今日已抽）读 `st.todayCount`，但没有任何代码更新它；`21264` 池详情恒返回空列表；`29160` 切换池空实现。
  7. `applyGachaResults` 在重复角色已达 6 链后直接丢弃（`capped:true`，不给任何补偿），代码注释承认“待官方值”。
  8. 新手/新手初始礼包数值在 `login.js:126-134` 明确标着 `TODO(对齐)：数量为开发期占位`（50001×100、50002×100、50003×1000、贝币 20000），与文档“数值全部来自官方配表”不符。
- 修法：强制 5★ 用 `n = st.pity5`（自增前）计算；`costOf/poolKind/武器判定` 改用 `gachaviewinfo.Type` 或统一的池类型表（Type 3/5/6/8/10/12/14 等均为武器类）；池校验白名单 + 开放时间；抽到武器同时写 `p.weapons`（分配 incrId）；重复满链给补偿；初始礼包与今日计数按需补齐。

---

## 三、高优先级问题（P1）

### P1-1 默认网络暴露与明文传输，安全加固默认未生效

- `WUWA_HTTP_BIND` 默认 `0.0.0.0`（`src/gateway/http.js:28`）；`GatewayServer/GameServer/UdpKcpServer` 全部硬编码 `0.0.0.0` 监听（`src/gateway/server.js:32`、`src/game/server.js:30,34`、`src/game/udp_kcp_server.js:33`）。
- `WUWA_ENCRYPT_TYPE` 默认 `0`（明文，`src/service/login.js:17-20`）；`http.js` 的 5500 HTTP 始终明文（token 在响应 JSON 中）；KCP 帧 CRC 只计算不校验（`src/transport/wire.js:127-133`，`game_link.js:32-62` 从不看 `crcValid`），`crc=0` 也接受。
- HTTPS 证书 `data/cert/login.pfx` 与口令 `data/cert/pass.txt`（`wuwa-local`）随包分发，CN=`login1-sh.aki-game.com`，有效期 2026-11-16 ~ 2029-11-16；私钥已公开，未提供身份保证。`src/index.js:65` 仍有 `process.env.WUWA_PFX_PASS || 'wuwa-local'` 兜底硬编码。
- `/health` 公开返回 token 表统计、bind、legacyToken、loginRpm（`src/gateway/http.js:149-159`）。
- 建议：默认绑定 `127.0.0.1` 或至少要求显式 `WUWA_BIND=0.0.0.0`；公网部署强制 `WUWA_ENCRYPT_TYPE=2` 与随机 token 校验；替换证书/口令；关闭 `/health` 或限制来源；CRC 校验失败应丢弃帧。

### P1-2 加密模式与 TCP 通道不兼容（开启 `WUWA_ENCRYPT_TYPE=2` 后 TCP 登录必坏）

- 111 handler（`src/service/login.js:43-58`）对**所有**会话都下发 `h5n=2`，但只在 `typeof ctx.session.send === 'function'` 时挂 `SessionCipher`。KCP 会话有 `send`，TCP 的 `Session`（`src/game/session.js`）没有 `send`，`GatewayServer/GameServer` 也从不加解密 TCP 帧。
- 结果：TCP 10012/30001 上的客户端收到 `h5n=2` 后按 AES 发送，服务端仍按明文解析，后续帧全部失败。
- 官方加密测试 `test_encrypt_mode.js` 只验证 KCP 路径（已实测 6/6 通过），没有覆盖 TCP。
- 修法：要么在 TCP 网关/游戏服实现与 KCP 相同的 SessionCipher 封装，要么仅对 KCP 会话下发 `h5n=2`（TCP 强制 `h5n=0`）。

### P1-3 无会话/连接上限与同步写盘导致易被 DoS

- **KCP 会话无限增长**：`UdpKcpServer.onMessage` 收到任意 UDP 包（哪怕 4 字节）就 `createSession`（`src/game/udp_kcp_server.js:49-93`），无每 IP 限制；每 10 ms 遍历全部会话，空闲 600 s 才清理（`:111-121`）。伪造大量源端口即可耗尽内存与 CPU。
- **TCP 连接无限**：`GatewayServer.onConn` / `GameServer.onConn` 无连接数上限、无读超时/空闲超时；`session.timeoutMs` 只用于 RPC 回调，与连接清理无关。
- **同步追加原始帧日志**：
  - `GatewayServer` 每个 `data` 事件都 `fs.appendFileSync('data/raw_frames.log', 完整 hex)`，未定义 msgId 还会写 `data/echo.log`（`src/gateway/server.js:57-61, 88-90`）；
  - `GameServer.onUdp` 对**每个 UDP 包**同步 `appendFileSync('data/udp_raw.log', 完整 hex)`（`src/game/server.js:56-62`）。
  - 未认证客户端持续发小包即可打满磁盘并阻塞事件循环。
- **日志放大**：`GameLink.onFrame` 对每个帧 `log.info`（`src/game/game_link.js:34`）；没有任何速率限制。
- **内存泄漏**：`pendingKey` Map 在 111 每调用一次 `set`（KCP 会话 `ctx.session.id` 为 `undefined`，全部互相覆盖；TCP 会话每次连接新增且永不删除，`src/service/login.js:40,47`）；`http.js` 的 `rl` Map 只增不删（`:31-40`）；`tokenStore` 最多 5000 条但每次淘汰时全量排序 O(n log n)（`token_store.js:32-35`）。
- 建议：按源 IP 限制会话数/连接数并设置空闲回收；日志改为异步/采样/滚动并默认关闭 raw dump；会话表做 LRU；不要对每帧打印 info。

### P1-4 配表加载器：CSV 解析不支持引号/换行，重名表选择不确定

- `src/config.js:25-51` 使用 `lines = text.split(/\r?\n/)` + `line.split(',')`，不支持 RFC4180 引号、转义引号、字段内逗号/换行。
- 实测 2,353 张 CSV 中：
  - **120 张表含引号**；**42 张表存在引号内换行**（`damage.csv` 实际 11,228 条记录被切成 12,915 行、`passiveskill.csv` 2,425 条被切成 12,007 行，`prefabrichtextdata.csv` 101k 行）；
  - 当前被代码引用的 168 张表中 **6 张受影响**：`aistatemachineconfig`、`dropcatchgameplay`、`levelentityconfig`、`levelplaydata`、`musicgamedata`、`teleporter`（目前代码只取它们第一列 `Id`，暂未错位，但任何后续读取尾部字段都会取错）；
  - `buff` 表在启动日志里被 `count()` 成 27,980 行，同样受切行影响。
- **重名表选择不确定**：296 个表名在多个目录重复，`buildIndex()` 把目录按 `readdirSync` 顺序 push，`load()` 只取 `dirs[0]`。`readdirSync` 顺序依赖文件系统，跨平台不保证。实测 Linux 下 `activitysign` 选中 `db_SevenDaySign`（27 行）而非 `db_activity`（21 行），而 `task.js:22-24` 注释写的是 21 行；另有多组非语言同名表内容不同（`directtrainactivity` 5/3、`longshanstage` 109/85、`towerdefenceinstance` 50/35 等），存在选错活动表的风险。
- 其他：`load(table)` 用传入大小写拼文件名（Linux 大小写敏感，当前调用全小写）；`byId` 对 20 万行 `levelentityconfig` 线性扫描；全量表常驻内存约 0.6~1 GB。
- 建议：换用标准 CSV 解析（如 `csv-parse` 或自写引号感知解析器），在 `buildIndex` 建立“表名→规范路径”白名单并优先 `db_*`/显式清单，路径用索引中保存的真实文件名；对 `levelentityconfig` 建主键索引。

### P1-5 部署产物写死开发者本机地址，换机后客户端连不上

- 解包后发现 `data/index_encrypted.b64`（客户端首跳 CDN 配置）解密后内容是写死的：
  - `LoginServers[0].LoginUrl = ["http://10.110.3.108:5500"]`，`ip/PingUrl` 也是 `10.110.3.108`；
  - `CdnUrl`、`ResUri` 同 IP；`UdpPort=[13100]`。
- `src/gateway/http.js:100-111` 对所有 `/<urlPath>/index.json` 请求优先返回这个静态文件，**不读取 `WUWA_HOST`/端口环境变量**；服务端启动时未自动重生成。`src/tools/build_index.js:27,35-36` 默认 IP 同样是 `10.110.3.108`，且文档没有说明“换机必须重跑 build_index”。
- `启动服务端.cmd:29` 在未设置 `WUWA_HOST` 时默认写死 `10.110.3.108`；而 `启动服务端_记日志.cmd` 又不设该变量（默认 127.0.0.1）——两个启动脚本行为不一致。
- `deploy.sh:95` 把 systemd 的 `WUWA_HOST` 写死为 `127.0.0.1`：云服务器远程部署时 `/api/login` 会下发 127.0.0.1，手机/远程客户端必然连不上；脚本也没设置 `WUWA_ENCRYPT_TYPE=2`，且末尾提示只让开 `443/13100`，漏了 `5500`、`10012`、`30001`、`30002`。此外部署脚本以 root 运行（无 `User=`）、日志路径 `/opt/wuwa-node/logs` 与 `WorkingDirectory=$HERE` 脱节，自动装 Node 20 而文档/运行时是 Node 24。
- 修法：`http.js` 返回 index 时按当前请求 Host 或 `WUWA_HOST/WUWA_HTTP_PORT` 动态生成/启动时生成；把 `10.110.3.108` 全部改占位符；启动脚本统一；`deploy.sh` 参数化公网 IP/域名并补齐端口与加固变量。

### P1-6 22643 场景数据接口永远返回 sceneId=1（上下文缺 store）

- 位置：`src/handlers/index.js:147-153`
  ```js
  const p = c.session.playerId ? c.store?.get?.(c.session.playerId) : null;   // dispatch ctx 上没有 c.store
  c.respond({ vjn: (p && p.sceneId) || 1, ... });
  ```
- `GameLink`/`GameServer`/`GatewayServer` 构造的 ctx 都没有 `store` 字段，因此 `p` 恒为 null，`vjn` 恒为 1。玩家 `sceneId` 默认是 8，进世界推送的 `JoinScene` 也用 `d5n=8`，两者不一致。
- 实测（harness N）：玩家 sceneId=8，请求 22643 返回 `vjn=1`。
- 修法：在 dispatcher ctx 注入共享 `store`（或直接 `require('../state/player').Store` 单例），并让 `0_先读我` 的客户端接入在真机阶段重点验证本接口。

### P1-7 初始 `npm start` / 无环境变量启动直接崩溃

- `src/proto.js:7-10`、`src/config.js:6-7` 的默认路径指向 `../../protocol/`、`../../out_tables/`，这些目录在交付包中不存在（实际是 `../2_协议数据`、`../3_配表数据`）。
- 实测不带环境变量执行 `node src/index.js` 立即 `ENOENT .../protocol/protocol_final.proto`，exit 1；`package.json` 的 `"start": "node src/index.js"`、`test` 等均未设置环境变量，因此 `npm start` 不可用（只能用 `启动服务端.cmd` 或 `deploy.sh` 注入）。
- 修法：默认路径改为 `path.resolve(__dirname, '../../2_协议数据/...')` 与 `../../3_配表数据`，环境变量只作覆盖；或者在 `package.json` 脚本里加 cross-env 配置真实路径。

### P1-8 稳定性/资源问题

- 启动失败未处理：`GatewayServer/GameServer` 的 `net.createServer` 无 `error` 监听，端口占用会抛未捕获异常使进程退出；`UdpKcpServer` 的 socket error 只 warn 不退出，可能打印“就绪”但实际未监听；HTTPS 降级时 `httpsPort` 赋值与异步错误回调存在竞态（日志可能先打印 443 再降级）。
- 无 SIGTERM/SIGINT 优雅关闭；systemd 停止时可能正好在 `writeFileSync` 写盘。
- `Store.save` 同步写整份 JSON（非原子）；`getByName` / `listByAccount` 每次未命中都同步读并解析全部存档（44 个测试档≈1.2MB，真实玩家上千后每次登录几十 MB），且无缓存淘汰，所有访问过的玩家常驻内存。
- KCP 同源 IP:port 的会话一旦建立，conv 固定（`udp_kcp_server.js:52-58`）；客户端快速重连换了 conv 时 `kcp.input` 返回 -3 被丢弃，服务端不新建会话，只能等 600s 超时——局域网手机重连可能长时间连不上。
- 多个只读 handler 无意义地 `store.save(p)`（如 21662/20333/29643/18178/27699/23537/28824），造成额外磁盘 IO。

### P1-9 文档与测试可信度

- 入口 `0_先读我.md` 开头与 §五 互相矛盾：开头写“552/996 有真实 handler，444 骨架”，§五（`:119-137`）仍写“已实现 491 + 确认型 500 = 991/996 = 99.5%”；`5_文档/服务端接口补全_最终验收报告.md` 才修正为 552/444。`接口进度总表.csv` 实测 996 行：已注册 552/否 444，确认口径本身自洽，但入口文档仍保留过时总账。
- 运行时实测：1324 个 handler 中 **640 个是自动骨架**（函数体 `return { skeleton: true }`），684 个被覆盖（审计脚本按 `dispatcher.register(` 字面量统计为 669 个，差异来自循环注册/内联注册；两者都远非“全部真实业务”）；这 684 个里 **399 个是 <300 字符、不读写存档/不读配表的状态码/回显/默认值实现**（例如大量“语义未确证 → 返回默认值”）。所以“有真实 handler”的数字未达到业务完备；与文档自述“真值缺失 122 个”也不在同一维度。
- 回归“全绿”含水：
  - `test_gacha_chain.js:90` 无论成功失败都 `process.exit(0)`，控制台即使打 ❌ 也计通过；
  - `test_handler_sweep.js:99`、`test_full_smoke.js:131` 恒 `exit(0)`（探针/普查性质）；
  - `test_gacha_rules.js` 只测 `applyGachaResults` 的入账/共鸣链，未测 `fiveStarRate` 实际调用路径，因此 80 保底 off-by-one 与常驻武器池错误都漏过；
  - 实测 `enter-world` 输出“共收到 12 帧”，与验收报告 §十二声称修复后“12 帧变为 28 帧”不符；
  - 文档称 quick 19 项约 165s。但仅 `test_repeated_guard.js`（666 请求×400ms）与 `test_handler_audit.js`（669 请求×400ms）按代码固定等待就各需约 4.5 分钟，两套 ≈ 9 分钟；本机 quick 跑到第 17 项（handler-sweep 单项 181.8s）已超过 420s 超时，剩余两项单独跑才通过。文档耗时与代码不符。
- 文档宣称“0 非 UTF-8 源文件”文字上成立（文件是合法 UTF-8），但 `role.js` 有 250 个 U+FFFD、`dispatcher.js` 156 个、`proto.js` 76 个（历史转码损坏的注释/中文提示），可读性差。
- `pnpm-lock.yaml` 与 `package.json` 不一致：lock 里列 `kcp@1.0.8`（含原生 `nan` 依赖），`node_modules/kcp` 也存在（75KB，含 C 源码），但 `package.json` 只声明 `protobufjs`，代码未引用 `kcp` 包（用自写 `src/transport/kcp.js`）；`node_modules` 还存在 pnpm 残留目录结构。
- 交付包含 43 个测试存档（`data/players/*.json`，多为 `accountId:"tok"` 的测试号），以及 `data/players/players/` 下另一份 43 个旧存档副本（打包多嵌套了一层，服务端不加载但会在包里）；`_archive_src_src` 还留有 93 个未被 require 的旧代码文件。建议发布前清空存档与归档、补 `.gitignore`/`.dockerignore`。

---

## 四、其他发现（P2 / 备注）

1. `src/service/login.js:50`（111）日志打印 AES key 前 16 个 hex（8 字节）；`login.js:81`（103）日志打印 token 前 16 字符；`http.js:64` 把完整 query（含 userId/userName 等）写日志——敏感信息落日志。
2. `http.js` 的 `/api/login` 不校验 `userId` 长度/字符；token = `p${userId}-${hex}` 可被构造为超长字符串并进入存档的 `accountId`（101 建角后保存），存在存档膨胀/日志注入面。
3. `src/service/login.js:72-80` 的 `getByName` 在冷启动会遍历全部存档文件，配合未认证 103 可被刷成 IO/CPU 放大。
4. `src/service/inventory.js:17570` 销毁接口忽略请求数量、整条删除物品，不校验可销毁性；`26576` 预览只汇总数量，二者语义不一致。
5. `src/service/inventory.js:80-90` 的 `addItem` 有堆叠上限，但 `shop.js` 的 `bagAdd`/`gacha.js` 的 `addItemRaw` 均无上限；同一存档结构有多套不一致的增减函数。
6. `src/service/phantom_growth.js:204-208` 的升级 `while` 只使用循环外算出的 `nextExp`，未随等级更新（实测 60000013 从 Lv3 按 100 经验/级一直升到 Lv15），且 `maxLv` 取等级表最大值，未应用 `phantomquality.LevelLimit` 品质上限——即使无免费漏洞，经验曲线也是错的。
7. `phantom_growth` 的 25666/25622/26204 等响应只返回 `toT5s(ph)`，其中 `jws/Wws/bNg` 为 `null`、主词条/副词条多数未填充；`inventory.js` 24954 声骸列表也只返回硬编码等级/经验/稀有度。客户端若解引用这些对象可能异常（rep-guard 只保证 repeated 为数组，管不到对象 null）。
8. `src/service/phantom_manage.js:64-88`（20767）按注释与客户端期望的响应字段 `G9n` 不一致，只发 `Q4n`；且 `op=1` 永远锁定、`op=2` 永远弃置，没有解锁/取消弃置分支；21039 批量接口只锁不弃，响应 `ids.slice(0, hit)` 可能回显错误的 ID。
9. `src/service/role.js:258-284` 的 `29283` 角色属性：查不到 `(propertyId, level)` 时回退到该 propertyId 的**最高等级行**（sort 降序取 `[0]`），1 级角色会显示满级基础属性；且未叠加突破/武器/声骸加成。`22639` 的字段映射也明显是占位（`F6n` 放 level、`U8n` 恒 0）。
10. `src/service/weapon_extra.js:119-187` 的 17476 如果 `cjn` 中给 `m9n=0`，`num(it.m9n) || next.consume` 会按完整 `consume` 扣；给负数则 `itemSpend` 可能返回负/零，配合 `entries.length && paid < consume` 仍整体返回失败——此处不算漏洞，但与空 entries 的放行形成不一致。`weapon_growth.js:169` 的 `req.wxu` 分支依赖 19242 协议中不存在的字段（proto `R0s` 只有 `w5n/tHn`），是不可达代码/死逻辑。
11. `src/handlers/index.js:147-153` 的 22643 之外，1650 心跳注册正常返回无响应；6 个 action-fallback 接口在 netdef 中都有响应配对（29434/22307/21536/29374/27761/16765），响应用 `responseOf` 发送，路径本身没问题。
12. `src/service/login.js` 的 101 建角没有每账号角色上限、也没有频率限制；同一 token/会话可无限建角写文件，叠加 P0-1 的 ID 分配问题风险更高。`103` 不重置旧 `session.playerId`（新账号无角色时会保留上一个绑定）。
13. `src/transport/wire.js:117` 的帧长度下限是 10，但 Push 头最小是 14，长度 10~13 的帧会进入 `decodeFrame` 抛错后再丢 1 字节重同步（被 catch，性能略损）；`FrameParser` 对非法长度逐字节丢弃，恶意流下同步开销 O(n²) 级别（每帧最大 1MB，影响有限）。
14. `src/game/udp_kcp_server.js` 会话对象没有 `id` 字段（KCP），与 `login.js:47,56` 使用 `ctx.session.id` 的写法不一致：`pendingKey.set(undefined, ...)` 所有 KCP 会话共享一个键，`session.id` 日志为 undefined。
15. `src/service/gacha.js` 的 `st.todayCount` 永不更新，每日计数未实现；`costOf` 的 `Number(poolId) >= 200000` 默认规则与真实卡池 ID 段（100xxx 角色、200xxx 武器）只对限定武器池碰巧一致，对常驻池错误（见 P0-5）。
16. 文档中的“一键切换 hosts/还原”脚本（`5_文档/一键_切换到私服.cmd`）与 `dns_hijack.js` 会修改系统 hosts/53 端口 DNS；属于交付工具，未在本次运行，使用时需单独确认权限与回滚路径（脚本很小，为 142B 包装）。
17. `src/tools/build_index.js` 从官方 URL 下载 index 并重加密；离线部署时依赖 `data/cdn_cache/index_official.b64`，不依赖外网则没问题，但其默认 IP 写死问题见 P1-5。
18. `4_工具脚本` 中混有 613MB 客户端裸 DB、43MB 客户端 JS 与大量探测脚本，夹带若干开发者内网/公网 IP（如 `10.110.3.108`、`8.138.243.190` 等，主要在文档/工具/配置中）；这些不影响服务端运行，但属于交付物信息暴露，建议发布到公网前清理/改为占位符。
19. `node_modules/kcp` 为未使用原生包（含 `.c`/`.h`/gyp 文件），不影响运行；`protobufjs@8.8.1` 运行时可加载（`long` 位于 pnpm 虚拟存储中），本机 Node 24 实测正常。
20. 证书有效至 2029-11-16；PFX 口令 `wuwa-local` 在 `data/cert/pass.txt` 中明文保存，文档也公开了该口令——仅可作本地测试证书。

---

## 五、验证记录（可复现）

### 5.1 包与启动

- zip SHA-256 与 `testzip()` 校验通过；解压 16,430 文件 / 1,222.6 MB。
- `node --check` 扫描全部非归档 JS：0 语法错误。
- 隔离端口启动（`WUWA_KCP_PORT=23200` 等）冷启动日志：
  ```
  proto: {"ids":3919,"types":3919}
  config: {"tables":2054}
  [skeletons] 已注册 1324 个兜底 handler（字段名修正 2323 处，回显 135 组）
  [handlers] 注册总数 1324
  [http] listen 0.0.0.0:25500
  ```
  `/api/ping` → `{"code":0,"msg":"ok",...}`；两次 `/api/login` 返回不同随机 token（`p424242-...`）；`/health` 返回 `bind:"0.0.0.0", legacyToken:false, loginRpm:30`。

### 5.2 官方回归（本机 Linux / Node 24）

- `node src/tools/run_all_tests.js 13100 --quick`：
  - 通过：kcp 4、wire 16、crypto 18、udp-e2e 7、enter-world 18（**收到 12 帧**）、inventory 7、role 10、shop 9、social 6、task 8、world 7、dungeon 5、gacha-rules 8、gacha-chain（仅打印“扣费正确”）、handler-sweep（181.8s，普查）、skel-payload、core-domains 17/17；
  - 因总耗时超过 420s 超时被中断（未跑完 quick 的 rep-guard/audit）。
- 单独补跑：
  - `test_repeated_guard.js 13100`：检查 666 个响应，未发现 repeated 类型错误（exit 0）；
  - `test_handler_audit.js 13100`：669 个真实 handler，378 有数据、285 空包、0 配对错误/解码失败（exit 0）；
  - `test_encrypt_mode.js`：KCP 加密模式 6 通过 / 0 失败（exit 0）。
- 未执行：`full-smoke`（文档称 1072 协议，耗时较长）。所有测试后 `data/players` 已从原始备份恢复。

### 5.3 独立漏洞复现脚本

- 脚本：`/tmp/vuln_harness.js`（动态调用已注册 handler；不在交付包内）
- 关键结果已列在 §一 表格（A~P）。复现方法（在 `1_服务端代码` 目录设置 `WUWA_PROTO/WUWA_MESSAGES/WUWA_TABLES` 后运行）：
  - 无效 token 登录：`103 {X9n:"任意串", J9n:"已有角色名"}`
  - 越权进游戏：`105 {M7n:目标playerId}` / `107 {W5n:目标playerId}`
  - 负数道具：`15211 {L8n:50001, m9n:-100}`
  - 免费兑换：`16929 {L8n:50001, n9n:1}` 重复
  - 任意发物品：`29332 {gps:任意ID}`
  - 免费声骸升级：`25666 {w5n:声骸uniqId, wxu:36000001, tHn:[]}` 或 `tHn:[{L8n:36000001,m9n:999999}]`
  - 空材料谐振：`17476 {w5n:武器incrId}`
  - 免费洗练：`21223 {b9n:声骸id}` / `25622 {b9n:声骸id, zrc:0}` / `17121 {}`
  - 精炼放大：`27747 {dtS:[{b9n:声骸id,m9n:999999}]}` 重复
  - 副本无限刷：`25904 {Cal:有效副本id}` 重复
  - 抽卡保底：把玩家 `gacha.byPool["100088"].pity5` 设为 77 后调用 `19232 {t9n:100088,i9n:1}` → 出 5★
  - 常驻武器池：`19232 {t9n:31,i9n:10}` → 结果为角色且扣 50001
  - 新角色覆盖存档：复制 `player.js` + `data/players` 到临时目录，`new Store().create({accountId:'acc_new',name:'新玩家测试'})` → playerId=100000001，原档被覆盖。

---

## 六、修复优先级建议

1. **立刻（阻断数据丢失/越权）**
   - 修 `Store.create` ID 分配（原子、防覆盖、启动扫描）与原子写盘；
   - 103 去掉无效 token 回退与按名字无条件绑定，统一走 token→userId→角色归属校验；
   - 105/107 只接受已验证的 `session.playerId`，校验账号归属；
   - 修 15211 负数、25666 无持有检查、17476 空材料放行、16929 无消耗兑换、29332 任意物品、25904 无条件结算 —— 这些可被一条请求反复刷满。
2. **尽快（影响开服/多人）**
   - 全量接入“消耗由服务端配表决定 + 正数/上限/归属/幂等”的统一经济层；角色养成（突破/技能/共鸣链）不得免费、不得自动创建角色；
   - 修抽卡 5★ off-by-one、常驻武器池类型/扣费、池白名单与时间窗；抽到武器写入 `p.weapons`；
   - 修 22643 的 `ctx.store`；默认只监听 127.0.0.1/局域网，默认鼓励 AES，TCP 加密兼容或强制明文；校验 CRC。
3. **稳定化**
   - 会话/连接上限与清理、关闭同步 raw 日志、日志限流与轮转、启动失败错误处理与优雅退出、异步/原子存档、缓存索引与存档索引；
   - 修 CSV 解析器与重名表选择；生成动态 index；修正 `deploy.sh`/启动脚本的 IP、端口与 Node 版本。
4. **交付清理**
   - 清空测试存档与 `_archive_src_src`，删除未使用的 `node_modules/kcp` 并同步 lockfile，补默认环境变量，修文档口径（99.5%、28 帧、165s、20/20）与测试退出码。

---

*本报告基于 2026-12-18 的解压副本与 Linux/Node v24.19.0 实测；Windows 专用 `runtime/node.exe` 与真实客户端真机联调未在本次验证（服务端自认的 P0 “客户端接入”仍待真机验证）。*
