# 测试结果（2026-12-18，Linux arm64 容器）

被测对象：`dist/linux-arm64/wuwa-server`（.NET 9 自包含单文件，最终构建）
说明：原 Node 版回归客户端仅作为**协议客户端**连接 C# 服务端；测试环境用 `WUWA_DEV_MODE=1 WUWA_DEV_TOKEN=tok WUWA_ENCRYPT_TYPE=0`（仅测试模式，生产默认 AES h5n=2 / 仅本机监听）。“C# 服务端”列是真实结果。

## 1. 协议/链路回归（Node 协议客户端 → C# 服务端）

| 套件 | 结果 | 备注 |
|---|---|---|
| `test_enter_world.js` | 18 / 0（16 帧，含新增 20632 邮件列表与 18320/16786/25995 任务推送） | 角色列表→BasicInfo→属性→JoinScene→AfterJoinScene 顺序与字段通过 |
| `test_inventory_chain.js` | 7 / 0 | 列表、使用扣减、推送、武器/声骸列表 |
| `test_role_chain.js` | 10 / 0 | 突破/预览/升级/材料不足/技能升级/技能点不足 |
| `test_shop_chain.js` | 9 / 0 | 商店查询、官方价购买扣 1500、发货 |
| `test_social_chain.js` | 6 / 0 | 好友、战令、礼包、聊天 |
| `test_task_chain.js` | 8 / 0 | 任务/活动/成就接口响应 |
| `test_world_chain.js` | 7 / 0 | 区域、世界状态、队伍、导航、切换角色 |
| `test_dungeon_chain.js` | 5 / 0 | 肉鸽、进副本、结算、离开、重试 |
| `test_gacha_chain.js` | 扣费正确 | 50001=100 → 99 |
| `test_core_domains.js` | 17 / 0 | 抽卡池 24、角色 1402 详情/属性（秧秧 Atk=20）、背包 4 项、兑换 6 行、39 商店/566 商品、商店 121 的 38 件 |
| `test_skeleton_payload.js` | 有内容 7 / 空包 1 / 无响应 0 | 骨架响应 payload 合法 |
| `test_handler_sweep.js` | exit 0 | 667 个 service handler 普查；无响应 3（15013、15067、25581，属于未实现且不返回的特殊接口）；编码失败 0 |
| `test_repeated_guard.js` | 666 个响应通过 | 无 repeated 字段类型错误 |
| `test_handler_audit.js` | 669 个 handler：有数据 616、空包 47、配对错误/解码失败 0 | 登录类 6 个跳过 |

> `test_gacha_chain.js` / `test_shop_chain.js` 内部直接用 Node 版 `data/players` 读文件断言，因此运行时把 `WUWA_PLAYERS_DIR` 临时指向原 Node 版存档目录；测试后原目录已恢复为原始备份（43 个 `.json` + 嵌套旧副本）。

## 2. 生产模式安全/规则回归（`scripts/security_regression.py`）

一个**非 DEV** 隔离实例（`WUWA_ENCRYPT_TYPE=0` 仅为让明文协议测试客户端可读；鉴权、绑定、经济规则均为生产逻辑），2 个预置存档：**34 通过 / 0 失败**（首轮 27 项 + 第二轮新增 7 项：登录缺 userId/userName 缺省、重复 Seq、畸形 Protobuf Exception、Seq 64 帧窗口/远跳、CRC 模式锁定）：

- HTTP `/api/login`：随机且互异 token；非法 userId（`../../x`）被拒。
- 103 无效 token → `Cvs=7`。
- 105 未登录 → `Cvs=32`；107 未登录 → `Q4n=26`；已登录 107 他人 ID 被拒；已登录本人重连成功。
- 103 有效 token + 他人角色名 `VictimName` → 仍绑定本人账号 `100000001`。
- 15211 `m9n=-100` → `G9n=1`，50001 保持 100。
- 16929 无消耗规则 → `Q4n=2`；29332 → `Q4n=1`。
- 17476 无材料谐振 → `Q4n=4`，`hOs=1` 未升级。
- 25666 超额材料 → 拒绝；单次 `wxu` → `Q4n=0` 且 60000012 按官方曲线升到 Lv3（不是旧代码的错误 Lv2/满级）。
- 19232 过期限定池 100088 → `Q4n=40`；任意池 999999 → `Q4n=1`；常驻武器池 31 十连 → 10 件全部是 `weaponconf` 武器。
- 25904 未进入副本结算 → `Q4n=3`。
- 22643 → `vjn=8`；29438 → `Q4n=0`，Q6n=1402，秧秧，Atk=20。
- 新账号 101 → 新角色 ID `100000003`（预置 100000001/2 未被覆盖）；生产模式同账号第二角色 → `Cvs=28`。
- 动态 `index.json`：解密后 LoginUrl=`http://127.0.0.1:15550`，UdpPort=13250，明文不含 `10.110.3.108`。

脚本输出：`/tmp/wuwa_security_regression.log`；服务端日志：`/tmp/wuwa_security_server.log`。

## 3. 默认加密模式验证（`scripts/encryption_regression.py`）

不设置 `WUWA_ENCRYPT_TYPE`、`WUWA_DEV_MODE`（生产默认），**5 通过 / 0 失败**：

- 112 明文返回 `h5n=2` 与 32 字节 `Z4n`；
- 客户端用会话密钥加密 103 → 服务端解密并返回加密的 104；客户端解密成功，`Cvs=0`、`p7n=100000001`。

脚本输出：`/tmp/wuwa_encryption_regression.log`。

## 4. 独立产物验证

- `dist/linux-arm64/wuwa-server` 在不设任何 `DOTNET_*` 环境变量的情况下启动成功：`proto 3919 messages / config 2054 tables`、1324 handler、角色名预加载 90 条（620ms）、HTTP `/api/ping` 返回 `{"code":0,"msg":"ok"}`。
- 默认监听日志：`[kcp] ... bind 127.0.0.1`、`[http] ... 127.0.0.1:15564`（隔离端口测试）。

## 5. 未执行/未验证

- 原版 `test_full_smoke.js`（1072 接口全量冒烟）未在新服务端重跑；当前已完成 core-domains、链路与 handler 审计。
- 真实 Android/PC 客户端联调与 `pakchunk999` 注入未进行（环境无真机；与上一轮审计一致）。
- 旧 TCP 10012/30001/30002 通道未实现（已按安全策略默认移除）。


## 6. 端到端 + 9 路加密并发 + 重启恢复（`scripts/e2e_stress.py`）

生产默认模式（无 DEV、`h5n=2` AES）下 **13 通过 / 0 失败**（Phase1 7 + Phase2 6）：

- 9 个独立 KCP 会话完成加密握手与 103/105；
- 拉表：24 卡池 / 39 商店 566 商品 / 背包；
- 9 路并发 216 个混合请求：18 次购买成功 13 次、18 次十连成功 10 次、180 次读全部成功；请求耗时 p50=15ms、p95=61ms、p99=101ms、max=108ms，531ms 完成，约 407 req/s；
- 余额精确：50001=0、贝币=500+抽卡三星贝币、商品 41100011=13；
- 杀进程重启同一存档目录：旧 token → Cvs=7；重新登录恢复 50001=0/贝币一致/商品 13；卡池仍 24；新账号新角色 ID=100000002（未覆盖 100000001）。

真实日志与锁分析见 `docs/E2E_STRESS_REPORT.md`。


## 7. 邮件系统回归（`scripts/mail_regression.py`，2026-12-18）

生产默认模式（h5n=2 AES，HTTP 管理发件），`scripts/mail_check.js` **30 / 30** + `scripts/mail_sweep_check.js` **2 / 2**：

- 进世界收到 20632 邮件列表；管理端 `POST /admin/mail/send` 发件并推送 21273（字段逐项核对：官服文案`未領取獎勵補發`/`《鳴潮》項目組`、附件 `50003×100`、状态 0、过期时间等）。
- 20227 阅读成功（Y4n=1、ebs>0、jb_保留），重复阅读 → 400005。
- 15409：重复领取 → 400008；未读领取 → 400010；无附件 → 400007；批量 2 封合堆 +112 → 成功；超过批量上限 101 → 400015；背包堆叠满 → 400012 且物品/状态不变；过期 → 10000；他人邮件 ID → 400004。
- 20816 收藏/取消收藏（Y4n bit2 正确，FIFO? 状态位 5→1）；收藏上限 100 后 → 400014。
- 23960：未读删除 → 400010；未领附件删除 → 400009；收藏不可删 → 400011；条件满足删除成功并回 `_bs`，之后读取 → 400004。
- 过期定时扫描：发送 1 秒过期邮件，重启实例（`WUWA_MAIL_SWEEP_MS=300`）后收到 29079 推送 `{"x9n":0,"s5n":"<mailId>"}`。
- 存档核对：临时存档内 `mails=107`，状态位持久化（`[3,1,0,3,3,1]`）。


## 8. 任务系统回归（`scripts/quest_regression.py`，2026-12-18）

生产默认模式（h5n=2 AES，隔离存档），`scripts/quest_check.js` **17 / 17** + `scripts/quest_restart_check.js` **6 / 6**：

- 进世界 18320 仅含起始主线 `139000025`（state=2），16786 含 treeId=1001、根 Sequence 与首个活动 ChildQuest（子状态 3 Progress），25995 自动追踪。
- 21759 未知树 → 600067；非 ChildQuest 节点 → 500032。
- 通过 21759 提交 46 个活动 ChildQuest 节点走完官方主线树（89 节点）；完成推送 25205(Y4n=3)、17785([139000025])、28831(dEs=[1001])。
- 同一响应中 Provision 按 PreQuest 自动接取 `139000026`（25205 Y4n=2）并创建行为树（16786 treeId=1002）。
- 官方奖励包 20110 精确入包：`1×1000、3×100、43010002×10、43020002×7、2×40000`。
- 26774 追踪/取消、16174 专注 + 28873 推送、15853 取消、23749 专注条件、28280 红点全部成功。
- 杀进程重启：18320 恢复 139000026(state 2)、17785 恢复 139000025、16786 恢复相同 treeId=1002 与活动节点 82；17608 提交成功推进；27030 放弃成功（25205 Y4n=4 + 28831）；旧树提交 → 600067。
- 存档核对：`states={139000025:3, 139000026:4}`、`trees=[]`、`tracked=0`。


## 9. 掉落奖励审计回归（2026-12-19）

- `python3 scripts/test_drop_rewards.py`：**40 通过 / 0 失败**（`data/drop_rewards.json` 静态核查 + 重跑 `scripts/export_drop_rewards.py` 与官方 3.8 `db_drop.db` 逐包比对 + 可选 3.7 官方 BinData JSON 交叉样本）。
- 结论与边界见 `docs/DROP_REWARD_AUDIT.md`：7511 包（6192 固定预览 / 1319 预览为空）、4869 vs 6192 差异（1323 个包含缺失 value 字段，官方默认 0）、DropPlan 表只有 Id、DropGroup.UnitId→dropunit.Id 仅 29/13348、111 个空包有同号 DropGroup 候选（10 候选解析 / 101 未解析）、57 条循环、解析失败 0。
- 174 个空预览任务实际只引用 14 个包（1001 等），未定性为绝对空奖励。
- `python3 scripts/quest_regression.py` 仍为 **17/17 + 6/6**（QuestService 兼容 audit v2 并跳过 value=0 条目）。


## 10. 第 1–13 轮审计报告首轮整改（2026-12-19）

- 修复并回归：NET-01 解码失败改发 Exception 帧；NET-02 Session Seq 64 帧滑动窗口防重放；NET-05/06 `/api/login` 要求 userId、userName 缺省=userId；NET-09 未注册/异常 handler 发 Exception；NET-11 管理发信 Save 失败返回 500；QUEST-01/02/03/04/21 节点校验、未知类型失败、RootId 缺失不启动、21759/17608 存档失败回滚。
- 回归结果：security **31/31**、quest **17/17 + 6/6**、encryption **5/5**、mail **30/30 + 2/2**、drop audit **40/40**。
- 详细逐项状态与仍待整改项见 `docs/AUDIT_REMEDIATION.md`。


## 11. 第二轮审计整改回归（2026-12-19，基线 c4076ca）

- `python3 scripts/security_regression.py` → **34/34**（负责人独立运行最终发布产物；退出码 0）
- `python3 scripts/quest_regression.py` → **17/17 + 6/6**（退出码 0）
- `python3 scripts/quest_save_failure_regression.py` → **7/7**（新增存档失败回滚：players 目录模拟不可写、21759/16174 失败回滚、重试不重复发奖）
- `python3 scripts/login_hmac_regression.py` → **5/5**（WUWA_LOGIN_SECRET 模式：缺签/错签/过期/篡改 401、正确签名成功）
- `python3 scripts/encryption_regression.py` → **5/5**
- `python3 scripts/mail_regression.py` → **30/30 + 2/2**
- `python3 scripts/e2e_stress.py` → **7/7 + 6/6**
- `WUWA_SELFTEST_SEQ=1 dotnet bin/Release/net9.0/wuwa-server.dll` → **23/23**（Seq 0/首帧/重复/64 边界/回绕/远跳）
- `python3 scripts/test_drop_rewards.py` → **40/40**
- 默认严格骨架模式已启用（未实现请求返回 Exception 帧）；`WUWA_LEGACY_SKELETON=1` 可回退。
- 默认严格骨架下复跑原协议链路（Node 协议客户端 → dev 模式 C# 服务端，`WUWA_DEV_MODE=1 WUWA_DEV_TOKEN=tok WUWA_ENCRYPT_TYPE=0`）：enter-world 18/0、inventory 7/0、role 10/0、shop 9/0、social 6/0、task 8/0、world 7/0、dungeon 5/0、core-domains 17/0（全部退出码 0）。


## 12. 第二轮复审整改实际运行（基于 24e4f6d 之后，2026-12-19）

环境：Linux arm64 容器；构建 `DOTNET_gcServer=0 DOTNET_GCHeapHardLimit=0x40000000 /root/.dotnet/dotnet build -c Release --nologo` 退出码 0；最终发布产物 `./scripts/package_dist.sh` 退出码 0；以下均在最终 `dist/linux-arm64/wuwa-server` 上执行（`test_drop_rewards.py`/`feature_audit.py` 为文件/DB 审计脚本）。

| 命令 | 退出码 | 实际结果 |
|---|---:|---|
| `WUWA_SELFTEST_SEQ=1 ./dist/linux-arm64/wuwa-server` | 0 | **23/23** |
| `WUWA_SELFTEST_WIRE=1 ./dist/linux-arm64/wuwa-server` | 0 | **4/4**（批量 CRC 模式/空 payload/坏 CRC/legacy） |
| `python3 scripts/security_regression.py` | 0 | **34/34** |
| `python3 scripts/login_hmac_regression.py` | 0 | **8/8**（含 nonce 重放） |
| `python3 scripts/quest_regression.py` | 0 | **17/17 + 6/6** |
| `python3 scripts/quest_save_failure_regression.py` | 0 | **27/27**（覆盖 25258/21759/17608/15909/26774/25878/16174/15853/23749/28280/27030 的 Save 失败/重试与 15909 错误码） |
| `python3 scripts/encryption_regression.py` | 0 | **5/5** |
| `python3 scripts/mail_regression.py` | 0 | **30/30 + 2/2** |
| `python3 scripts/e2e_stress.py` | 0 | **7/7 + 6/6** |
| `python3 scripts/test_drop_rewards.py` | 0 | **40/40** |
| `python3 scripts/feature_audit.py` | 0 | 口径校验通过：102 dedicated / 1222 skeleton；A0 B33 C51 D18 E0 |
| 原协议链路 9 套（dev 模式，默认严格骨架） | 全 0 | enter-world 18/0、inventory 7/0、role 10/0、shop 9/0、social 6/0、task 8/0、world 7/0、dungeon 5/0、core-domains 17/0 |

以上为本次实际运行结果；历史段落记录保留为仓库历史材料，不混入本次统计。
