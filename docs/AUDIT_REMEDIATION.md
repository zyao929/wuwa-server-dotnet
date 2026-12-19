# 3.8 LIVE 审计报告（第 1–13 轮）整改记录

基线：`0a59bec48c44777ba5d9b2d13e4a610a9b3287ce`（附件 `wuwa_server_3_8_live_audit_report_rounds_01_13.docx`）。
本文件只记录**已由源码 + 本次复跑测试确认**的改动；未列出的报告问题仍处于待整改/待官方证据确认状态。官方规则仍待 3.8 客户端/数据证据，不把仓库测试记录当作官服一致性证明。

## 本轮已修复

| 问题 | 改动 | 验证 |
|---|---|---|
| NET-01 解码失败被当成空对象派发 | `GameLink.OnFrame` 解码失败发送 `TYPE_EXCEPTION` 帧（原 rpcId，message=`decode error`），不再进入 handler | `security_check.js`：畸形 protobuf 收到 Exception 帧（31 项回归新增 4 项） |
| NET-02 缺少 Seq 防重放 | `Session.AcceptSeq` 64 帧滑动窗口记录已处理 seq，拒绝重复/过旧请求（处理 int32 回绕）；`GameLink.ReplayRejected` 计数 | 同 seq 发送两次 22643 只收到 1 个响应 |
| NET-05/06 登录默认共享身份 | `/api/login` 现在要求 `userId`（缺失返回 `code=1`）；`userName` 缺省使用 `userId`，不再默认 `100000001`/`dev`。外部账号票据链仍未实现 | 安全回归新增断言 |
| NET-09 未注册 handler 无拒绝响应 | `Dispatcher` 未找到 handler 或 handler 抛异常时发送 `TYPE_EXCEPTION`（`unhandled request` / `handler error`） | 随 NET-01 验证路径 |
| NET-11 管理发信未检查保存结果 | `/admin/mail/send` 在 `Store.Save` 失败时返回 HTTP 500 + `code=500`，且不推送新邮件 | 源码检查；邮件回归通过 |
| QUEST-01/02/21 任务节点/根节点校验 | 21759/17608 校验任务状态必须为进行中、节点父节点存在且处于激活状态；`StartTree` 在 RootId 缺失时不创建任务树并记录告警 | `quest_regression.py` 17/17 + 6/6 通过 |
| QUEST-03 未知节点类型默认成功 | 未知类型节点改为失败结算并输出 WARN（不再默认 `CompleteNode(true)`） | 同上 |
| QUEST-04 存档失败仍成功（部分） | 21759/17608 在变更前快照玩家状态；`Store.Save` 失败时恢复快照、返回错误码 `BEs/Q4n=1` 且不推送 | 同上 |

## 仍未解决（报告中其余问题）

- **NET-03/04/07/08/10**：AES-ECB+XOR 无 AEAD、零 CRC 默认策略、同账号多 token/多会话、KCP 建立前认证、1324 个骨架默认响应/字段回显的假成功（骨架清单与真实业务清单分离尚未落地）。
- **QUEST-17/18/19/20**：空奖励包仍可完成任务、溢出邮件失败无补偿队列、ConditionSelector 无匹配回退首子节点、Sequence 按 NodeId 排序未证官服；其它任务接口的 Save 检查尚未统一铺开。
- **ECON/INV/MAIL/ROLE/WEAPON/ECHO/GACHA/SHOP/COMBAT/EVENT/STAMINA/ACHIEVE/COLLECTION/EXPLORE**：报告列出的成本硬编码、最终属性聚合、原子事务、抽卡规则、战斗状态机、活动/体力/成就/探索闭环等均保留为待整改。
- **配置**：运行时版本/哈希校验、重复表审计清单、严格 CSV 校验仍待做；drop 奖励专项已在本轮之前单独复核（`docs/DROP_REWARD_AUDIT.md`，40/40 测试）。
- **测试性质**：仓库脚本重跑属于本机隔离动态验证，仍非官方客户端对照，不能据此宣称 3.8 LIVE 官服一致。


## 第二轮整改（基于 `c4076ca`，2026-12-19）

### 1. NET-02 Seq 防重放复核与修复
- 原实现缺陷：回绕条件为 `RecvSeqMax > 0x7FFFFFFF && cur < 10000`，任意较大 Seq（或伪造到最大值的 Seq）可使 `cur<10000` 的帧重置窗口；`seq=0` 也接受；窗口边界 `diff>=64` 正确但缺少前向跳变上限。
- 新实现（`src/Net.cs`）：`seq=0` 拒绝；首帧接受非 0；`RecvSeqMax==0x7FFFFFFF` 才允许按客户端 `OX()` 回绕；前向跳变 >1,000,000 拒绝（安全上限，待官方验证）；64 帧窗口保留乱序/重发容忍。
- 协议依据：3.8 客户端 `Net.js OX()`：Seq 从 1 开始递增，到 `Int32Max` 回 1；KCP stream 有序。真实服务端边界仍标记待验证。
- 并发：`UdpKcpServer.OnDatagram/ReceiveLoop/Tick` 均在 `_gate` 锁下串行调用 `Drain→OnFrame`，`AcceptSeq` 目前无并发竞争；若未来引入其他调用通道需补锁。
- 回归：`WUWA_SELFTEST_SEQ=1` 自测 23/23（首帧、0、重复、64 边界、回绕、伪造远跳）；`security_check.js` 增加窗口边界与远端跳变实测（仅 150/87/151 被处理）。

### 2. QUEST-01/02/03 节点校验
- `21759`/`17608`：校验任务状态必须 `Q_PROGRESS`、节点必须在当前任务定义中、状态必须 `N_ACTIVE`、节点类型必须 `ChildQuest`、非根节点父节点必须存在且 `N_ACTIVE`；不能跳过快照外的节点直接完成后续节点。
- `17608` 增加 `ChildQuest` 类型校验；客户端只在 `AwakeAndLoadEntity` 条件节点调用 17608（`AwakeAndLoadEntityNode.js`），但服务端是否进一步限制 `Condition.Type` 仍待官方验证（当前测试使用 ReachArea 节点验证 17608 路径，未强制 CondType）。
- 重复提交：节点进入 `N_SUCCESS` 后再次提交返回 `500033`；任务树完成后移除，再提交返回 `600067`；奖励只在 `FinishQuest` 发放一次。
- 未知节点类型：`ActivateNode` 默认分支由成功改为失败并 WARN。
- `StartTree`：RootId 缺失时不再创建任务树/标记进行中。

### 3. QUEST-04 存档失败回滚（全部任务接口）
- `21759/17608` 使用完整玩家快照，`Store.Save` 失败恢复快照并返回非 0，且不发送推送。
- 其余所有会改状态的 quest 请求（`26774/25878/16174/15853/25258/23749/28280/27030/15909`）也统一快照 + `Commit`（Save 失败恢复并返回 1），成功后才响应/推送。
- 目标：奖励/状态/追踪/专注/放弃均具备“保存成功才确认”语义。`17217/19428/23000/29936/18051` 仍为固定成功无状态（待实现/待验证）。
- 回归：`scripts/quest_save_failure_regression.py`（新增 7/7）：将 players 目录替换为普通文件模拟 Save 失败，21759 返回错误、状态回滚、恢复后同节点重试成功推进；16174 同样失败不生效、恢复后成功；失败重试未重复发奖。

### 4. 安全与协议骨架
- AES/CRC 评估见 `docs/SECURITY_AES_ASSESSMENT.md`：不改动客户端 AES/XOR/帧格式；会话首帧锁定 CRC 模式（空 payload CRC=0 合法）；`WUWA_ALLOW_ZERO_CRC=1` 可回退。未改协议部分标记待验证。
- HTTP 登录：仍保留默认 launcher 的 userId 提交模式（官方账号票据不在本仓库）；新增可选 `WUWA_LOGIN_SECRET` 模式：要求 `userId|ts` 的 HMAC-SHA256 `sign`、ts 在 ±300s 内，错误/过期/篡改返回 code=401。`login_hmac_regression.py` 5/5。默认模式信用问题仍待官方登录协议/账号系统验证。
- 协议骨架：默认改为**严格模式**，只剩骨架的请求返回 `TYPE_EXCEPTION`（`not implemented: reqId`），不再用默认值/同名回显制造假成功；设置 `WUWA_LEGACY_SKELETON=1` 可恢复旧行为（兼容风险：部分依赖假成功的界面会显示网络异常）。
- 持久化审计：本轮覆盖任务全接口（见上）；其余关键系统（角色/武器/声骸/背包/邮件/抽卡/商店/世界副本）中大量 `rt.Store.Save(p)` 仍忽略返回值，需要后续统一快照/事务改造。

### 5. 本轮实际运行（新构建 DLL / 最终发布产物）
- `python3 scripts/security_regression.py` → **34/34**
- `python3 scripts/quest_regression.py` → **17/17 + 6/6**
- `python3 scripts/quest_save_failure_regression.py` → **7/7**
- `python3 scripts/login_hmac_regression.py` → **5/5**
- `python3 scripts/encryption_regression.py` → **5/5**
- `python3 scripts/mail_regression.py` → **30/30 + 2/2**
- `python3 scripts/e2e_stress.py` → **7/7 + 6/6**
- `WUWA_SELFTEST_SEQ=1 dotnet bin/Release/net9.0/wuwa-server.dll` → **23/23**
- `python3 scripts/test_drop_rewards.py` → **40/40**
- 默认严格骨架下原协议链路（exit 0）：enter-world 18/0、inventory 7/0、role 10/0、shop 9/0、social 6/0、task 8/0、world 7/0、dungeon 5/0、core-domains 17/0。


## 第二轮复审整改（基于提交 `24e4f6d`，2026-12-19）

### 1. CRC 首帧锁定与 FrameParser 批量解析时序（修复）
- 问题：原实现在 `GameLink.OnFrame` 用 `s.FramesIn==1` 设置 `Parser.AcceptZeroCrc`，但 `FrameParser.Push(chunk)` 会在同一个 chunk 中先按旧状态解析/校验多帧，后续帧可绕过首帧锁定。
- 修复：删除 OnFrame 锁定；`FrameParser.Push` 在逐帧循环内用 `CrcMode{UNKNOWN,REQUIRED,ZERO_MODE}` 判定。首个**非空 payload**帧决定模式；空 payload 的 CRC32(empty)=0 合法，不锁定模式；同批后续帧按已确定模式校验；`WUWA_ALLOW_ZERO_CRC=1` 仍可回退。
- 证据：`WUWA_SELFTEST_WIRE=1` 4/4（批量 chunk 首帧 Required + 次帧零 CRC 被拒、空 payload 不锁定后进入 ZeroMode、Required 接受空 payload 与合法帧、坏 CRC 丢弃、legacy 模式）。

### 2. HMAC 登录重放（修复）
- 原实现签名只绑定 `userId|ts`，300 秒内可重放同签名。
- 现要求 `nonce`（8..64 位字母数字/`_`/`-`），签名绑定 `userId|ts|nonce`；验签成功后记录 `(userId,nonce)`，记录到期清理由 `LoginNonceGate` 锁定执行；重复 nonce/过期 ts/错签/篡改均返回 401。`WUWA_LOGIN_SECRET` 仍为可选自定义登录，非官方账号认证。
- 回归 `login_hmac_regression.py`：8/8（缺签、nonce 过短、过期、正确、重放、篡改 userId、新 nonce）。
- 注意：共享密钥（含 111/112 下发的 AES `Z4n` 客户端可见密钥）只用于加密/签名，不当作可信身份认证。

### 3. Quest 15909 语义与校验（修复）
- 原实现把 15909 当作“激活节点”（`ActivateNode`），与官方客户端 `QuestFailedBehaviorNode.js` 不符：客户端只对 `QuestFailed` 节点上报 `g9n`（sneak/found 状态），错误码包含 `Proto_ErrBehaviorTreeNotFound=600067`、`Sneak...=1000049/1000050`。
- 现实现：校验树存在、任务 `Q_PROGRESS`、节点存在且 `Type == QuestFailed`、节点激活、父节点存在且激活；保存 `tree.sneak[nodeId] = g9n`；失败时不改状态。错误码：树不存在 600067、节点不存在 1000049、非 QuestFailed/状态或父节点非法 1000050。
- 新增/扩展测试：`quest_save_failure_regression.py` 27/27 逐项测试 25258/21759/17608/15909/26774/25878/16174/15853/23749/28280/27030 的 Save 失败回滚与重试；15909 缺失树/节点/非 QuestFailed 错误码。
- 额外修正：25878 请求字段按官方 proto 使用 `LM0`（此前误读 `B5n`）。

### 4. 任务写接口存档失败逐项测试
- `quest_save_failure_regression.py` 现覆盖全部有状态任务写接口（见上），模拟 players 目录不可写；断言失败返回非 0、恢复后重试成功、无重复发奖；重启/保存文件核对 states/trees。
- 仍未实现状态：17217/19428/23000/29936/18051（固定 OK，D 级）。

### 5. Seq 防重放边界/回绕/并发
- `AcceptSeq`：拒绝 0；首帧非 0；64 帧窗口；仅 `RecvSeqMax==0x7FFFFFFF` 允许回绕；前向跳变 >1,000,000 拒绝；`UdpKcpServer` 全部 OnFrame 在 `_gate` 下串行，无并发竞争。
- `WUWA_SELFTEST_SEQ=1` 23/23；`security_check.js` 新增窗口边界/旧帧/远跳/重复断言（security 34/34）。
- 官服边界/重连缓存重发仍待真实 3.8 LIVE 抓包验证。

### 6. 全项目审计
- 见 `docs/FEATURE_AUDIT_3_8.md`、`data/feature_audit_3_8.json`、`scripts/feature_audit.py`：1324 协议映射、102 dedicated（A0/B33/C51/D18/E0）、1222 skeleton D；官服一致比例 0.00%（A/102 与 A/1324 均为 0），B 部分一致 32.35%（dedicated）。
