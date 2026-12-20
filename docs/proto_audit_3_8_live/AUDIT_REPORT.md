# wuwa-server-dotnet 3.8 LIVE 主线纠偏与 Proto 全量还原准备审计

> 审计基准：`main` 分支 `413e2df137677ab26b96f22f197a65d85777a3a5`（`Fix APK 3.8.1 pak extraction...`）。本轮只做审计与文档清单，不修改业务代码。
>
> 标注约定：**已确认**＝本轮从实际文件/命令得到直接证据；**部分确认**＝有代码或单一来源证据，但缺少独立验证；**待验证**＝尚未完成确认；**未实现**＝当前代码没有该行为或结构。

## 0. 审计范围与执行记录

### 0.1 本轮实际执行的检查 [已确认]

- 检查 `main` 分支、HEAD、工作区状态、目录树、`ProtocolData/`、`src/`、`scripts/`、`tools/`、`docs/`、`data/`。
- 检查并解析真实 3.8.1 APK 提取目录中的客户端文件：
  - `apk38_20261219/paks/pakchunk3-Android_ASTC/Client/Content/Aki/JavaScript/Core/Define/Net/Protocol.js`
    - SHA-256 `3356189638b3c531a2ff3b249dc2b07f1fbc0943f4b2ca9674d5bcb0790eed31`
  - 同目录 `NetDefine.js`
    - SHA-256 `41b6e24268a9917bca8bfae43dea453a4ce3112278024b456a004009f49d15b8`
  - 上述两个 hash 与 `data/official_baseline_3_8.json` 的 `clientOriginal.keyFilesSha256` 一致。[已确认]
- 直接加载 `Protocol.js`：得到 5854 个命名空间键、5528 个带 `encode` 的消息类；解析 `NetDefine.js` 的 `messageDefine` 得到 3951 个 MsgID 映射。[已确认]
- 用原提取器的 `$` 字段兼容修正副本对真实 `Protocol.js` 再提取字段：得到 13546 行、199 个未解析字段、13347 个有效 wire 字段；用于与仓库 schema 对照。[部分确认：提取器仍有 199 个 unresolved]
- 检查 Zigrika 本地镜像并 `git fetch` 到 `lts` 分支，核对两分支 README、commit、`pb.zig`/`aki_generated.zig`。[已确认]
- 实际运行 `python3 scripts/feature_audit.py`：退出码 0，输出 1324 映射 / 102 dedicated / 1222 skeleton。[已确认]
- 实际运行 `python3 scripts/verify_official_baseline.py`：退出码 0，`checks pass=659 fail=0`。[已确认]
- 清理上一任务分支遗留的、被 `.gitignore` 忽略的 `tools/UnrealPackageAudit/obj` 与 `tests/UnrealPackageTests/obj` 后，在 main 执行 `.NET` 构建：退出码 0，9 warnings / 0 errors。[已确认；首次构建因遗留 obj 的重复 AssemblyInfo 报错，清理后通过]
- 实际运行内建自测：
  - `WUWA_SELFTEST_SEQ=1`：23 通过 / 0 失败，退出码 0。
  - `WUWA_SELFTEST_WIRE=1`：4 通过 / 0 失败，退出码 0。
  - 说明：这是 C# 服务端自测，不代表官服行为已确认。[已确认]
- 本轮**未重新执行** `security_regression.py`、`encryption_regression.py`、`e2e_stress.py`、`mail_regression.py`、`quest_regression.py` 等服务端回归；其历史结果见 `docs/TEST_RESULTS.md`，仅作为历史记录，未标为本轮实测。[待验证]
- 未连接 3.8 LIVE 官服或真实游戏客户端；没有 A 级官服运行时协议抓包。[待验证]

### 0.2 基线关键事实总表

| 项目 | 实测值 | 状态 |
|---|---|---:|
| main HEAD | `413e2df137677ab26b96f22f197a65d85777a3a5` | 已确认 |
| `ProtocolData/protocol_final.proto` SHA-256 | `4abe1aec5426799764aaa50d3c3c2436ed3693551cf47862efa7099d76c91ce1` | 已确认 |
| `ProtocolData/protocol_final.tsv` SHA-256 | `1167efd25c1e12723327051e26ad7735aa67c71e0b801fba4ff18ca523bee5d6` | 已确认 |
| `ProtocolData/protocol_schema.json` SHA-256 | `2f9b318e1f0ba5b1ae86b2011915c17613df98f1e1312c7d2547c546efc788bb` | 已确认 |
| `data/netdef.json` 的 4 组 MsgID 数组 | 与真实 `NetDefine.js` 的数组逐项、顺序一致 | 已确认 |
| `netdef` 消息 ID 并集 | 3951（Request 1324 / Response 1324 / Notify 1192 / Push 111） | 已确认 |
| `protocol_final.tsv` 行数 | 3919 | 已确认 |
| `protocol_schema.json` `messages` | 3919 个 MsgID；仅 3789 个唯一目标类型 | 已确认 |
| 与真实客户端相比缺少 schema 的 MsgID | 32（6 Request / 6 Response / 16 Notify / 4 Push） | 已确认 |
| 协议服务端代码规模 | `src/` 18 个 C# 文件，约 7518 行（含主要服务） | 已确认 |
| 实际带专用业务代码的请求 | 102 个（B 33 / C 51 / D 18；A=0） | 部分确认：`feature_audit.py` 源码扫描口径 |
| 通用 skeleton 请求 | 1222 个；默认严格模式返回 Exception 帧 | 已确认（代码静态审计） |

## 1. main 分支现状审计

### 1.1 目录结构与主要模块 [已确认]

| 路径 | 内容 | 与本任务关系 |
|---|---|---|
| `Program.cs` | 入口；支持 `WUWA_SELFTEST_SEQ`、`WUWA_SELFTEST_WIRE` | 启动、自测 |
| `src/Pb.cs` | 约 630 行动态 protobuf 编解码；读取 `protocol_schema.json` | 协议编解码核心 |
| `src/Net.cs` | Session、Dispatcher、`handler_plan` skeleton、GameLink、UDP KCP 服务 | 消息分发/网络 |
| `src/Wire.cs` | 帧格式、CRC32、FrameParser、AES-256-ECB/xor 会话加密 | 帧级协议 |
| `src/Kcp.cs` | KCP 移植 | 传输 |
| `src/HttpServer.cs` | `/api/ping`、`/api/login`、`/api/CopyUserLogin`、`/health`、`/config.json`、`/api/getResourcePackageInfo`、动态 CDN index | 登录/入口 |
| `src/Runtime.cs` | 加载 PbSchema、Config、Store、Dispatcher、服务和 KCP/HTTP | 装配 |
| `src/Services/LoginRole.cs` | 111/103/101/105/107/1650、EnterWorld 推送、角色基础逻辑 | 登录、进世界 |
| `src/Services/*.cs` | Inventory、Gacha、ShopSocialWorld、Weapon、Phantom、Mail、Quest 等 | 业务 handler |
| `ProtocolData/` | `protocol_final.proto`、`.tsv`、`protocol_schema.json` | 当前协议输入 |
| `data/` | `netdef.json`、`handler_plan.json`、基线与业务数据 | 运行输入/审计数据 |
| `scripts/` | 协议导出、基线校验、回归、APK 提取等 39 个脚本 | 测试/工具 |
| `tools/node_ref_client/` | 精简 Node 协议客户端（`proto.js` + transport + protobufjs） | 回归客户端 |
| `Tables/`、`dist/`、`vendor/` | 2,553 个表文件、构建产物、归档 | 运行数据/发布物 |
| `docs/` | 既有审计、测试、系统文档 | 历史证据；不能替代本轮实测 |

### 1.2 Proto 文件及来源 [已确认]

- `ProtocolData/protocol_final.proto`：由原包 `gen_proto.js` 根据 `Protocol.js` 字段导出生成。**实测不是完整客户端定义**：有 5400 个顶层 message 声明、321 个 enum、7293 个 enum 值、13057 个字段声明；其中 219 个 message 为空；末尾有 221 个自动/人工补齐 message（215 个空占位 + 6 个仅有 `Q4n=1` 的最小响应）。文件头中文注释为乱码；文件包含 `// === 自动补齐...` 注释。[已确认]
- `ProtocolData/protocol_final.tsv`：3919 行，列含 MsgID、Kind、Message、Conf、字段数等；自身 hash 与官方基线记录一致。其 MsgID 集合等于仓库 `baseline38/msgid_3.8.txt`，但小于真实客户端 `NetDefine.js` 的 3951 个 messageDefine。[已确认]
- `ProtocolData/protocol_schema.json`：由 `scripts/export_schema.js` 从上述 `.proto` + `.tsv` 生成；`messages=3919`、`types=5265`、字段=12711、`enums=0`。`schema` 的类型字段与 proto 中可到达类型的字段集合完全一致（测试得到 12711=12711）；321 个 enum 在 schema 中丢失。[已确认]
- 来源链：原包脚本 `proto_extract5.js`、`merge_final.js`、`gen_proto.js` 没有 git commit/版本号；`protocol_final.proto` 有后续自动补齐/人工最小结构；`protocol_schema.json` 是本地生成物（D 级）。[部分确认]
- 官方基线文档已标明 C006：原包文档称来自 `Aki.Protocol.dll`，实际脚本读 `Protocol.js`；字段真名部分来自社区 Zigrika 3.8 BETA。[已确认]
- 真实 3.8.1 APK 中 `Protocol.js`/`NetDefine.js` 的 hash 与 `data/official_baseline_3_8.json` 记录一致；但这只能确认**客户端资源文件身份**，不等于官服运行时行为。[已确认资源 hash；官服行为待验证]

### 1.3 协议相关代码实际实现情况

| 模块 | 实际代码/行为 | 状态 |
|---|---|---:|
| 动态解码 `Pb.cs` | 读取 `protocol_schema.json`；支持 varint/标量/string/bytes/packed/repeated/map/message 递归和默认值；未知字段 `Skip`；提供 `Encode`/`Decode`。 | 已实现（代码级）；覆盖受 schema 缺口限制 |
| 枚举 | `PbSchema.Load` 有 `Enums` 字典和 `PbField.IsEnum` 分支，但当前 schema `enums={}`、字段 `kind` 仅 scalar/message，故当前实际协议走不到 enum 类型语义。 | 部分实现/待补齐 |
| `oneof` | 当前 proto 没有 `oneof`（0 处），`PbField` 也没有 oneof 字段；当前 3.8 客户端字段清单未体现 oneof。 | 当前范围已确认；未来扩展待验证 |
| 消息分发 `Net.Dispatcher` | 从 `data/netdef.json` 建请求→响应映射；注册服务 handler；读取 `handler_plan.json` 为未实现请求安装 skeleton。默认严格 skeleton 返回 `Exception("not implemented: id")`；`WUWA_LEGACY_SKELETON=1` 回退默认/回显。 | 已实现机制；1222 个业务未实现 |
| `GameLink.OnFrame` | 只接受 type=REQUEST；会话 Seq 校验；解密；`Pb.Decode`；回调 `Respond`/`Push`/`Exception`；仅 dispatch 成功才进入 handler。 | 已实现；真实客户端未验证 |
| 帧/加密 `Wire.cs` | u24 长度 + type + seq + rpcId/msgId + CRC；Push 14 字节、其他 16 字节；FrameParser CRC 模式锁定；AES-256-ECB + xor 会话加密。 | 已实现；本轮只跑 Wire 自测 4/4 |
| KCP/网络 `Net.cs` | UDP 端口 13100；KCP 会话、最大会话/单 IP/空闲清理、限流；`Session.AcceptSeq` 有 64 帧重放窗口和 1,000,000 前向跳变上限（注释自述该上限非官服规则）。 | 已实现；上限规则待官服验证 |
| HTTP 登录 `HttpServer.cs` | `/api/login`/`/api/CopyUserLogin` 返回自定义进程内 token/udpHosts；支持限频、可选 HMAC 登录；动态 CDN index 解密改写再加密。 | 已实现自定义登录；官服账号体系未实现 |
| `LoginRoleService` | 111 ProtoKey（随机 32B，`h5n=0/2`）；103 token 登录；101 建角（starter 1402/物品/武器硬编码）；105 进世界；107 重连；1650 空 handler。 | 代码存在，部分确认；无真实客户端验证 |
| `EnterWorld` | 105 后按延迟推送 23798/21993/17685/17579/17290/20597/20632/28489 等；内容依赖角色/任务/邮件等系统。 | 部分确认；推送字段和时序仅模拟客户端测试，非官服抓包 |
| 业务 handler | 102 个 dedicated：login 6、role 8、inventory 15（含循环注册 15779/26395）、gacha 4、mail 4、quest 16、shop/social/world/dungeon 23、weapon 8、phantom 18；其余 1222 为 skeleton。 | 部分确认；见 `data/feature_audit_3_8.json` |

### 1.4 登录、进世界、消息分发状态

- **HTTP `/api/login`**：`userId` 必填；userName 缺省=userId；签发进程内随机 token；`udpHosts` 指向 `WUWA_HOST` + KCP 端口。官方账号/SDK/实名/防沉迷/服务器分区未实现。[已确认代码；官服行为待验证]
- **111 → 112 握手**：返回 `h5n` 和 base64 32B key；`h5n=2` 后挂 `SessionCipher`。112 明文发送后再挂 cipher 的顺序在代码与历史测试中被描述；本轮未重跑客户端握手，标部分确认。[部分确认]
- **103 登录**：`TokenStore.Resolve(token)`；dev 模式允许 `WUWA_DEV_TOKEN`；按 token 的 accountId 查找 player；错误 token 返回 `Cvs=7`。这是自定义账号后端，不是官服账号协议。[已确认代码；部分确认]
- **101 建角**：2–12 字符、账号绑定、starter 1402/50001×100/50002×100/50003×1000/2×20000、初始武器 21010013；starter 数据硬编码。[部分确认/简化]
- **105 进世界**：检查 `OwnPlayer()`；成功返回 106 后进入 `EnterWorld` 推送链；sceneId 默认 8、worldLevel 等来自存档；场景加载字段基于 `instancedungeon`/`akimapsource` 表派生。[已确认代码；部分确认]
- **107 重连**：要求 `OwnPlayer()`，接收请求 W5n 必须为 0 或当前 playerId；重发邮件/任务快照；无官方重连 token 行为验证。[部分确认]
- **1650 心跳**：`d.Register(1650, _ => { })`，无响应；属于接口存在、业务空实现，不能算完整功能。[已确认空 handler]
- **消息分发**：有 `PbSchema` + `Dispatcher` + `handler_plan` + `netdef` 机制；但 6 个真实客户端 Request ID 在 schema 中缺类型，会在 `Pb.Decode` 阶段失败，skeleton 注册不到达。[已确认；见问题 P-01]

### 1.5 已实现 / 部分实现 / 未实现 / 错误实现 / 待验证汇总

| 分类 | 实际内容（证据） | 标注 |
|---|---|---|
| 已有专用业务代码 | 102 个 dedicated 请求（`feature_audit.py` 实跑；B 33 / C 51 / D 18）。 | 部分确认：代码扫描确认存在，行为未达 A |
| 核心登录/进世界链 | 111/103/101/105/107/1650 与 EnterWorld 推送链；HTTP login。 | 部分确认 |
| 完整行为一致性 | `feature_audit` 的 A=0；B=33 仅是部分官方配置/协议证据；C=51 为模拟/硬编码；D=18 仅接口。 | 待验证 |
| 未实现业务 | 1222 个 skeleton 请求（默认严格模式返回 Exception）；活动/成就/图鉴/剧情/联机/战斗/副本大部分未实现。 | 未实现 |
| 现实协议缺口（代码级错误/缺失） | 32 个客户端 MsgID 无 schema；6 个 Request 无法解码；12 个 namespaced 客户端类型被 S/R 占位替代；143 个字段号缺失（136 个消息）；321 enum 在 schema 中丢失。 | 已确认（文件对照）；严重性见第 7 节 |
| 待验证/争议 | lts 与真实客户端字段差异；221 个自动补齐占位；字段语义名；官服运行时行为；真实客户端联调。 | 待验证 |
| 文档口径不一致 | `docs/FEATURE_STATUS.md` 一处写 82 个真实 handler，另处/`feature_audit` 写 102；`README` 很多历史测试结果来自旧提交；`protocol_final` 注释乱码；`C006` 来源说法冲突。 | 已确认文档差异；历史测试未重跑 |

### 1.6 现有测试及实际覆盖范围

- 仓库 `main` 没有 C# 单元测试工程；测试主要是 `scripts/` 下 Python/Node 脚本 + Node 协议客户端 + 自包含 `dist` 程序。`scripts/` 共 39 个脚本，包含：
  - 静态/协议：`feature_audit.py`、`export_schema.js`、`verify_official_baseline.py`、`test_drop_rewards.py`。
  - 服务端动态：`security_regression.py` + `security_check.js`、`encryption_regression.py` + `encryption_check.js`、`e2e_stress.py` + `e2e_stress.js`、`mail_regression.py` + `mail_check.js`/`mail_sweep_check.js`、`quest_regression.py` + `quest_check.js`/`quest_restart_check.js`、`quest_save_failure_regression.py`、`login_hmac_regression.py`。
  - APK 提取/校验：`apk38_extract.py`、`apk38_verify.py`、`apk38_crosscheck.js`、`apk38_oodle_crosscheck.py`、`apk38_previous_failures.py`。
  - 其他：`bootstrap.sh`、`run.sh`、`deploy.sh`、`package_dist.sh` 等。
- `docs/TEST_RESULTS.md` 记录历史测试通过：security 34/34、encryption 5/5、mail 30/30+2/2、quest 17/17+6/6、e2e 7/7+6/6、drop 40/40、Seq 23/23、Wire 4/4、原 Node 协议链若干。**这些是本轮之前的历史记录，未在本轮全部重跑**。[历史记录；待复验]
- 本轮实际运行：main 构建 exit 0；Seq 23/23；Wire 4/4；`feature_audit.py` exit 0；`verify_official_baseline.py` exit 0（659 checks）；真实客户端 Protocol/NetDefine 加载与字段提取；Inventory 生成。[已确认]
- 覆盖缺口：没有针对 3951 个真实 MsgID 的 schema 完整性测试；没有针对每个字段号/类型/编码往返的全量契约测试；没有真实客户端或 3.8 官服抓包测试；没有针对 32 个缺类型 / 143 字段缺口的回归测试。`docs/TEST_RESULTS.md` 中引用的 `test_enter_world.js` 等文件不在 `main` 工作区（只在 docs 中有记录），不能假设它们存在。[已确认]

## 2. 上游来源及版本对照

### 2.1 Zigrika 分支证据 [已确认]

| 项 | Zigrika `lts` | Zigrika `master` |
|---|---|---:|
| 仓库 | `https://github.com/shilonyin/zigrika` | 同 |
| commit | `634582037e9bc806d10fa5d6decea251e5280e7f` | `ba15a941b7baea5bfad15325096f6827c491a90d` |
| commit 日期（GitHub） | 2026-11-25 | 2026-11-29 |
| README 目标 | `Server Emulator for Wuthering Waves targeting 3.8 LIVE` | `targeting 4.0 BETA (3.8 LIVE in lts)` |
| `proto/src/pb.zig` | 1849 structs / 125 enums | 1906 structs / 128 enums |
| `proto/src/aki_generated.zig` | 911 个带 `msg_id` 的 struct | 926 个带 `msg_id` 的 struct |
| 分支用途 | **3.8 LIVE 参考基线（C 级）** | 4.0 BETA，排除在 3.8 结构依据之外 |

- `lts` 引用文件：`proto/src/pb.zig`、`proto/src/aki_generated.zig`、`proto/src/root.zig`。`pb.zig` 的 SHA-256 为 `ab7304a9e80a39618d77330af314245b526216133c5839a9b705aeafced130c5`，与仓库 `data/baseline_provenance/community/pb.zig` 完全一致；`aki_generated.zig` 为 `0b893890c1ae579239d86f6f9c83a055ec58b54bdc44ef9a13c3176ee236022c`，与原始提取目录 `extract/2_协议数据/proto_community/aki_generated.zig` 一致。[已确认]
- `lts` 与 `master` 的 **911 + 926 个 MsgID 中只有 68 个交集，其中仅 13 个同名、55 个同 ID 不同名；lts-only 843、master-only 858**。`master` 不能混入 3.8 结构依据。[已确认]
- `lts` 是社区服务端逆向源码，不是官服程序，也没有覆盖全部客户端协议：仅 911 个 MsgID 有描述符，1849 个 struct。`lts` 作为 **C 级参考**，用于字段名/字段号候选和缺失结构补全线索，不自动等于官方行为。[已确认范围；官方行为待验证]

### 2.2 lts 与当前仓库的差异 [已确认/部分确认]

- `lts` 911 个 MsgID 与仓库 TSV 3919 个 ID 的并集关系：**交集 891，lts-only 20**；20 个 lts-only ID 均在真实 3.8.1 客户端 `NetDefine.js` 中，说明仓库 TSV 漏消息（其中 20 个也正是下面 32 个缺失 ID 的子集）。[已确认]
- 对交集 891 个 MsgID 对比字段号集合：**799 个完全相同，92 个不同（51 个 lts 多字段、37 个仓库多字段、4 个双方各有差异）**。差异例子：103 登录请求在 lts 有字段 `1..28,30`，仓库当前 schema 缺字段 `4,12,18`；这已由真实 `Protocol.js` 的 `fss` 字段独立证实。因此当前 proto 不是完整的 3.8 客户端字段定义。[已确认]
- lts 语义名与仓库 obfuscated 名不能直接等号；`data/baseline_provenance/community/field_name_mapping.tsv` 有 1761 行、794 个 MsgID、1760 个唯一 `(MsgID,FieldNum)` 槽位，已全部能对应到仓库 TSV 的 `OurType`/`MsgID`；它的证据等级为 C，未变成最终语义名。[已确认映射覆盖；语义正确性待验证]
- `master` 的 4.0 结构、字段名与 ID 与 lts/当前仓库显著不同；不得用作 3.8 依据。[已确认]

### 2.3 真实 3.8.1 客户端字段对照（补充上游证据）[部分确认]

- 从真实 `Protocol.js` 的 `NetDefine.messageDefine` 解析出 3951 个 MsgID，其中顶层类型 3907 个、命名空间类型 44 个（`CombatMessage` 10、`Ai` 19、`Debug` 14、`Summon` 1）。
- 真实客户端有效字段提取（`client_protocol_fields_v5.tsv`）：13546 行、199 unresolved、13347 个有效字段号；与仓库按 MsgID 对齐后：
  - 字段号集合完全一致：**3502** 个 MsgID；
  - 仓库少字段：**123** 个 MsgID（合计 143 个字段）；
  - 仓库多字段：**8** 个 MsgID；
  - 双方都有差异：**13** 个 MsgID；
  - schema 缺 MsgID：**32**；
  - 没有实际字段行（大多为空消息类，另含 12 个 namespaced 占位类型）：**273**。
- 由于提取器仍有 199 个 unresolved、且部分 namespaced 类型未进入 top-level 提取，以上按“有效字段号对照”标记为**部分确认**；但它足以证明 103 缺 4/12/18 等具体缺口。[已确认 103 等样本；总体统计部分确认]
- 该对照文件：`docs/proto_audit_3_8_live/client_protocol_fields_v5.tsv`；完整汇总在 Inventory JSON 的 `summary.actualClientFieldCrosscheck`。

## 3. Proto Inventory

- 机器清单：`docs/proto_audit_3_8_live/proto_inventory_3_8_live.json`（schema `proto_inventory_3_8_live.v1`，5400 个 proto message 条目，含字段、原始名、类型、标签、map/repeated、来源行号、状态、证据等级、候选语义名、lts 对照）。
- 扁平字段清单：`docs/proto_audit_3_8_live/proto_inventory_3_8_live.tsv`（13544 数据行；包含每个 MsgID/消息字段的字段号、类型、结构、状态、候选名、待验证项）。
- 缺失客户端 MsgID 清单：`docs/proto_audit_3_8_live/missing_client_messages.tsv`（32 行）。
- 占位/推断消息清单：`docs/proto_audit_3_8_live/placeholder_messages.tsv`（221 行）。
- 实际客户端字段差异清单：`docs/proto_audit_3_8_live/field_gap_messages.tsv`（144 个 MsgID 行：123 repo_missing + 8 repo_extra + 13 both_differ）。
- 字段证据模板：`docs/proto_audit_3_8_live/field_evidence_template.tsv`（登录/进世界核心消息 55 个字段行，含原始名、候选名、证据来源、确认名列、状态、待验证项）。
- 生成器：`docs/proto_audit_3_8_live/build_inventory.py`（可从仓库文件重新生成；可选传入真实客户端/lts 证据路径）。[已确认]

### 3.1 Inventory 统计 [已确认，除标注为来源限制外]

| 指标 | 数值 |
|---|---:|
| proto message 声明 | 5400 |
| proto enum 声明 / enum 值 | 321 / 7293 |
| proto 字段声明 | 13057（singular 10667 / repeated 2205 / map 185） |
| proto optional / oneof / nested | 0 / 0 / 0（当前文件实测） |
| proto 空 message | 219 |
| 自动补齐区段 message | 221（215 空 + 6 仅 `Q4n=1` 最小响应） |
| proto 未被 schema 直接引用的 type | 135（346 个字段） |
| TSV MsgID | 3919 |
| schema message IDs / 唯一目标 type | 3919 / 3789 |
| schema type（含辅助类型） | 5265 |
| schema 字段 | 12711 |
| schema enum | 0（321 个 proto enum 未进入 schema） |
| schema 中重复 MsgID→type 映射 | 130 额外映射 |
| 真实客户端 messageDefine | 3951 |
| 真实客户端相对 schema 缺 MsgID | 32 |
| 真实客户端 Protocol.js 消息类 | 5528（命名空间键 5854） |
| Inventory 中 `inferred_placeholder` message | 221 |
| Inventory 中 `structure_recovered` / alias / unmapped / empty | 3474 / 137 / 1564 / 4 |
| 已有候选语义名槽位 | 1760 |

> Inventory 的 `evidenceLevel`：B＝官方 3.8.1 客户端资源字段事实（当前 proto/schema 来源）；C＝Zigrika lts/字段映射参考；D＝本地自动补齐/人工推断占位；A 在本轮没有取得。

## 4. Proto 全量性审计标准

“Proto 全量”必须按下表逐项证明，不能以文件数、消息数、编译成功或“能编解码”代替：

| 集合 | 可验证条件 | 当前状态 |
|---|---|---:|
| 1. 已发现协议结构 | 真实 3.8.1 客户端 `NetDefine.js` 中 3951 个 MsgID 全部登记；记录 hash/来源 | **部分确认**：3951 个已解析，32 个未进入仓库 schema |
| 2. 已恢复结构 | 每个 MsgID 在 `protocol_final.proto`/TSV/schema 中有 message、完整字段号、原始字段名、类型、标签、map/repeated | **部分确认**：仓库 TSV 3919/3951；相对真实客户端 123+13 个消息字段号有差异；143 个字段缺失 |
| 3. 已确认完整结构 | 结构同时满足：真实客户端 Protocol.js 字段号/类型/结构一致 + 独立 lts 或客户端读写路径复核 + 无待验字段 + 无占位 | **未达到**：A 级运行时证据为 0；3502 个字段号一致仅为候选；lts 交集字段号仍有 92 个差异；字段类型/名称语义未全部确认 |
| 4. 尚未确认结构 | 有定义但仅单源、字段缺/类型未对照、仅 lts 参考、空结构未定性 | **数量已明确**：3474 recovered、137 alias、4 empty unconfirmed、1564 unmapped declarations；大量字段待语义确认 |
| 5. 明确缺失结构 | 真实客户端存在但仓库未定义/字段缺失：32 个 MsgID、12 个 namespaced 占位类型、143 个字段缺口、321 个未进入 schema 的 enum | **已确认**（详见第 6 节） |
| 6. 仅推断结构 | 自动补齐或人工最小结构：221 个自动补齐 message（含 12 个替代 namespaced 客户端类型的 S/R 占位），以及 schema 无 enum 语义 | **已确认存在**：证据等级 D，禁止当作完整结构 |

**判定规则**：

1. 只有集合 1–3 同时满足，且集合 5 缺失项为 0、集合 6 均有明确标记，才可称“Proto 全量”。
2. 仅用当前 `protocol_final.proto` 的 5400 个声明、TSV 的 3919 行或 `protocol_schema.json` 编译成功，只能证明“结构与代码可加载”，不能证明全量。
3. 任何 `inferred_placeholder`、空结构、无客户端类型名匹配的项，默认不计入“已确认完整结构”。
4. 字段类型/字段号正确不等于字段语义正确；字段解混淆必须另走证据流程。

## 5. 字段解混淆证据与状态表模板

### 5.1 证据优先级（3.8 LIVE）

1. 真实 3.8.1 客户端 `Protocol.js`/`NetDefine.js` 的字段读写路径、默认值、wire 类型、调用上下文。
2. 与 3.8 LIVE 明确对应的上游/社区源码（Zigrika `lts`，commit `6345820...`；仅 C 级参考）。
3. 3.8 LIVE 服务端/客户端的业务读写逻辑与调用链（需要目标版本证据）。
4. 可重复的实际协议观察（抓包/真机日志/编码往返）；当前尚未进行真实官服抓包。
5. 其他相互印证证据（配表、枚举常量名、事件语义等）。

### 5.2 字段记录规则

- 每个字段必须保留：原始字段号、原始字段名、原始 wire 类型、repeated/map/oneof 结构、候选语义名、最终语义名（证据不足时留空）、证据来源、置信度/确认状态、待验证项。
- `field_name_mapping.tsv`（1761 行、794 MsgID）与 lts `msgid_fields.json`（911 MsgID）只能填 `candidate_semantic_name`，证据等级 C；`confirmed_semantic_name` 当前留空。
- 不因字段类型相同、名字相似、位于同名消息中就认定语义一致；未知/占位字段必须保留原样。
- 模板：`docs/proto_audit_3_8_live/field_evidence_template.tsv`；当前已填入登录/进世界 8 个消息的字段和 lts 候选名，全部为 `unverified`，最终语义名列为空。[已确认模板格式；语义待验证]

## 6. Proto 缺失结构清单

### 6.1 真实 3.8.1 客户端 MsgID 但在仓库 TSV/schema 中缺失（32 个）[已确认]

| MsgID | 客户端类型 | Kind | lts 是否覆盖 | lts 类型 |
|---|---|---|---|---|
| 15035 | `CombatMessage.lZn` | Response | 否 | — |
| 15583 | `Debug.s3n` | Notify | 是 | `DamageRecordNotify` |
| 15625 | `Ai.r4n` | Request | 是 | `AiBlackboardCdRequest` |
| 16041 | `Ai.eYn` | Notify | 否 | — |
| 16047 | `Debug.BZn` | Request | 否 | — |
| 16697 | `Ai.Ee_` | Push | 是 | `AiBlackboardsPush` |
| 17752 | `Ai.a3n` | Notify | 是 | `AiHateNotify` |
| 18641 | `Ai.Ie_` | Push | 是 | `AiBlackboardCdPush` |
| 18681 | `Ai.J3n` | Request | 是 | `AiInformationRequest` |
| 20048 | `Ai.JXn` | Response | 是 | `AiHateResponse` |
| 20169 | `Debug.Jf_` | Notify | 否 | — |
| 20580 | `Debug.Vw1` | Notify | 否 | — |
| 20922 | `Ai.QXn` | Response | 是 | `AiInformationResponse` |
| 22125 | `Ai.fe_` | Push | 是 | `AiInformationPush` |
| 22440 | `Ai.Te_` | Push | 是 | `AiHatePush` |
| 22558 | `Ai.i4n` | Request | 是 | `AiBlackboardsRequest` |
| 23572 | `Debug.kZn` | Notify | 否 | — |
| 25211 | `Debug.yvl` | Notify | 是 | `TestDamageRecordNotify` |
| 26019 | `Ai.JFn` | Notify | 是 | `AiBlackboardCdNotify` |
| 26170 | `Debug.NZn` | Notify | 否 | — |
| 26510 | `Ai.QFn` | Notify | 是 | `AiInformationNotify` |
| 26742 | `Debug.Lfs` | Notify | 否 | — |
| 27250 | `Summon.eJs` | Notify | 否 | — |
| 27253 | `Debug.qZn` | Response | 否 | — |
| 27399 | `CombatMessage.oMl` | Notify | 是 | `CombatDataMaxNotify` |
| 27598 | `Ai.XXn` | Response | 是 | `AiBlackboardsResponse` |
| 27610 | `Ai.o4n` | Request | 是 | `AiHateRequest` |
| 28528 | `CombatMessage.w4n` | Request | 是 | `CombatMaxCaseMessageRequest` |
| 28626 | `Debug.Yfc` | Notify | 否 | — |
| 29807 | `Ai.YXn` | Response | 是 | `AiBlackboardCdResponse` |
| 29939 | `Ai.tYn` | Notify | 否 | — |
| 29973 | `CombatMessage.hZn` | Notify | 是 | `CombatReceivePackNotify` |

- 分类：**6 Request、6 Response、16 Notify、4 Push**；其中 20 个在 Zigrika lts 有语义类型/字段，12 个 lts 未覆盖，需要在真实客户端 `Protocol.js` 中进一步提取。[已确认计数；12 个字段待验证]
- 6 个 Request 均存在于 `data/netdef.json` 与 `handler_plan.json`，但不在 `protocol_schema.json`；收到这些请求时 `Pb.Decode` 先失败，`handler_plan` 注册的 skeleton 不可到达。[已确认]

### 6.2 客户端 namespaced 类型被 S/R 占位替代（12 个）[已确认名差异；字段待验证]

| MsgID | 真实客户端类型 | 仓库 TSV/proto 占位名 | lts 是否覆盖 |
|---|---|---|---|
| 16765 | `CombatMessage.$fs` | `S16765` | 是 |
| 17769 | `CombatMessage.Hfs` | `R17769` | 是 |
| 20551 | `Debug.FZn` | `R20551` | 否 |
| 21536 | `CombatMessage.aZn` | `S21536` | 是 |
| 22307 | `Debug.VZn` | `S22307` | 否 |
| 26497 | `CombatMessage.sZn` | `R26497` | 是 |
| 27014 | `Ai.zXn` | `R27014` | 否 |
| 27554 | `Debug.GZn` | `R27554` | 否 |
| 27761 | `Debug.OZn` | `S27761` | 否 |
| 28795 | `CombatMessage.Vfs` | `R28795` | 是 |
| 29374 | `Ai.ZXn` | `S29374` | 否 |
| 29434 | `CombatMessage.jfs` | `S29434` | 是 |

- 这些 ID 的 TSV/proto 使用 `R...`（6 个空 Request 占位）或 `S...`（6 个最小 `Q4n=1` Response 占位）名称，不是真实客户端 namespaced 类型名；真实客户端类型名分别为 `CombatMessage.*`、`Ai.*`、`Debug.*`。注释说明它们由人工/自动补齐生成。[已确认存在人工占位；真实字段结构待验证]

### 6.3 其他明确缺口与推断结构

- **143 个字段缺失**：相对真实客户端 `Protocol.js` 字段号，123 个消息缺少字段（合计 143 个）；另有 13 个消息双方字段号均有差异、8 个消息仓库多字段。完整清单见 `field_gap_messages.tsv`。关键样例：[已确认，统计基于有效提取字段]
| MsgID | 仓库 proto 名 | 真实客户端类型 | 类型 | 仓库缺字段 | 仓库多字段 |
|---|---|---|---|---|---|
| 103 | `fss` | `fss` | repo_missing | 4,12,18 | — |
| 110 | `Iss` | `Iss` | repo_missing | 3 | — |
| 15915 | `MFn` | `MFn` | both_differ | 125 | 15 |
| 21993 | `hYn` | `hYn` | repo_missing | 5 | — |
| 27980 | `WYn` | `wYn` | both_differ | 7 | 8 |
- **221 个自动补齐/人工 message**：其中 215 个空占位、6 个仅 `Q4n=1` 最小响应；12 个属于上节 namespaced 替代。完整清单 `placeholder_messages.tsv`。[已确认]
- **135 个 proto message** 未被 schema 主消息引用（346 字段），属于辅助/未引用声明；不能简单算作 3.8 消息全量。[已确认]
- **321 个 enum、7293 个 enum 值**存在于 proto，但 schema `enums` 为 0、当前字段类型中 enum 引用为 0；枚举语义未进入 C# 运行时。[已确认]
- **273 个客户端 MsgID** 在真实字段提取表没有字段行：其中 261 个顶层类型（多数为空消息类，需确认是否官方空类）与 12 个 namespaced 占位；不直接等同“缺失 273 个消息”。[部分确认]
- **130 个重复 MsgID→type 映射**（3919 个 MsgID 对应 3789 个唯一 schema type）；属于当前 TSV 的多 ID 共用类型/大小写别名，需在后续字段补全时保持映射稳定。[已确认]

## 7. 当前协议实现主要问题列表

1. **P-01 [高，已确认] 32 个真实客户端 MsgID 无 schema/TSV 定义。** 其中 6 个 Request ID 在 `netdef.json`/`handler_plan.json` 有登记，但 `Pb.Decode` 无类型可解，请求直接失败；6 Response、16 Notify、4 Push 也无法按 3.8 类型编解码。
2. **P-02 [高，已确认] 12 个 namespaced 客户端类型被合成 S/R 占位替代。** 真实类型名与仓库 TSV/proto 不一致；响应结构仅 `Q4n=1` 或空占位，不能当作完整协议。
3. **P-03 [高，已确认] 相对真实客户端缺 143 个字段，涉及 136 个消息（123 缺字段 + 13 双方差异）。** 包括登录 103 缺字段 4/12/18；需要按真实 Protocol.js 复核后补齐，并同步检查 handler 依赖字段。
4. **P-04 [高，已确认] proto/schema 中存在 221 个自动补齐占位（215 空 + 6 最小 Q4n）。** 当前无法区分哪些是官方空消息、哪些是提取缺失；Inventory 已标证据 D。
5. **P-05 [中，已确认] 321 个 enum/7293 值未进入 schema。** `PbSchema.Enums` 为空；当前 C# 协议只能以数值/标量处理，缺少枚举符号/范围校验能力。
6. **P-06 [中，已确认] 当前 schema 只有 3919 个客户端 MsgID，真实客户端为 3951。** `data/netdef.json` 与真实 `NetDefine.js` 的 4 组数组完全一致，说明这是协议生成物覆盖不全，而不是 netdef 数组错误。
7. **P-07 [中，部分确认] lts 参考与仓库交集字段仍有 92 个差异。** lts 是 C 级参考，不能直接覆盖；应先用真实客户端 Protocol.js 确认差异后再决定是否补字段。
8. **P-08 [中，部分确认] 字段语义严重未确认。** 当前 1760 个字段仅有 C 级候选名（lts/旧 mapping），没有 `confirmed_semantic_name`；handler 源码大量依赖 obfuscated 字段名（Cvs/Q4n 等），语义改名风险高。
9. **P-09 [中，部分确认] 1222/1324 请求只有 skeleton。** `feature_audit.py` 实测 102 dedicated（B33/C51/D18，A0），其余 1222 为 skeleton；默认严格模式下未实现接口返回 Exception，不能称“1324 个请求都有官方功能”。
10. **P-10 [中，已确认] 登录/进世界链是自定义模拟链路。** `/api/login` 自定义 token、starter 1402/物品/武器硬编码、EnterWorld 推送基于本地数据/时序；111/103/101/105/107 代码存在，但没有真实 3.8 客户端/官服抓包确认。
11. **P-11 [中，待验证] Seq 前向跳变上限 1,000,000 是本地规则。** 代码注释已标明非官服规则；缺少官服运行证据。
12. **P-12 [低，已确认] 文档口径和历史测试漂移。** `FEATURE_STATUS.md` 有 82 vs 102 handler 不一致；`README` 引用历史回归结果；`TEST_RESULTS.md` 中的 `test_*.js` 不在 main 源码树；`protocol_final.proto` 头部注释乱码；`C006` 的来源说法冲突。需要下一轮统一口径，不在本轮改代码。

## 8. 下一轮最小、明确、可执行的任务拆分

| 顺序 | 任务 | 依赖 | 风险 | 验收条件 |
|---:|---|---|---|---|
| 0 | 冻结基线：记录 main `413e2df` 与真实客户端 hash、lts commit；保存本审计文档/Inventory | 无 | 低 | 文档与 hash 记录可复现；不改业务代码 |
| 1 | 补齐 32 个缺失 MsgID：用真实 3.8.1 `Protocol.js` 字段提取，补 `protocol_final.tsv`/`.proto`/schema（保留真实客户端类型别名，不再用 S/R 猜测名） | 0 | 高：namespaced/空消息提取；不能破坏现有 MsgID→type 映射 | 3951 个 messageDefine ID 全部可在 schema 找到；6 个 Request 可 decode；每个新增项有来源/hash/字段证据 |
| 2 | 修复 12 个 namespaced 占位：恢复真实类型名/字段，建立旧 `S/R` 兼容别名或明确迁移 | 1 | 中：handler 可能依赖旧名；保持 MsgID 路由不变 | 12 个 ID 客户端类型名与真实 `messageDefine` 一致；占位标记清除；兼容回归通过 |
| 3 | 对照真实客户端补 143 个缺字段/13 个双方差异消息：优先登录 103、通知/请求结构；同步核对 C# handler 使用字段 | 1 | 中高：字段名与类型变化影响编码/默认值 | `field_gap_messages.tsv` 144 行逐项清零或有书面未决；103 字段 `1..28,30` 与客户端一致；编码往返测试通过 |
| 4 | 恢复 enum 进入 schema：确认 321 enums 是否被字段引用；若客户端实际字段以 enum 类型表示则导入 `enums`；否则明确记录为未引用声明 | 1/3 | 中：schema 生成器需改，可能影响字段 kind | `PbSchema.Enums` 统计与真实客户端一致；enum 字段编码/解码/默认值测试通过 |
| 5 | 建立 proto 契约测试（至少 Console 测试工程）：3951 IDs 存在、字段号/类型对照、map/repeated/packed/unknown/enum 往返、6 个缺失 Request 解码 | 1–4 | 中 | 测试退出码 0；输出机器 JSON；失败项可定位到 MsgID/字段号；不再只声称“编译成功” |
| 6 | 字段解混淆第一轮：只处理登录/进世界 8 个核心消息，按真实客户端读写路径 + lts 候选填写证据模板，先标 candidate 不改名 | 3,5 | 中：语义误判风险 | 每个字段有原始号/名/候选/证据/置信度/状态；`confirmed_semantic_name` 仅在双源一致时填写 |
| 7 | 3.8 LIVE 真实客户端/服务端行为核对：用真实 3.8 客户端做 login/enter-world 抓包或联调，记录 A 级证据 | 1–6 | 高：环境/版本匹配 | 有真实客户端日志/帧、版本标识、可重复结果；A 级证据计数从 0 上升，且不混入 4.0 |
| 8 | 在协议层稳定后恢复登录/进世界真实链路测试；再进入业务模块依赖顺序（网络→数据存档/公共计算→角色/武器/声骸/背包/抽卡→…） | 7 | 高 | 每阶段有独立回归与版本证据；禁止跳依赖顺序 |

> 下一轮建议先做任务 1–3，再做任务 5 的契约测试；任务 6 的语义命名在字段结构确认前只填候选列，禁止批量改业务字段名。

## 9. 本轮交付物路径

- 现状审计报告（本文件）：`docs/proto_audit_3_8_live/AUDIT_REPORT.md`
- 协议目录与模块清单：本文件 §1.1、§1.3、§1.4
- Proto Inventory：`docs/proto_audit_3_8_live/proto_inventory_3_8_live.json`
- Proto Inventory 扁平表：`docs/proto_audit_3_8_live/proto_inventory_3_8_live.tsv`
- 全量性审计标准：本文件 §4
- 缺失结构清单：`docs/proto_audit_3_8_live/missing_client_messages.tsv`、`placeholder_messages.tsv`、`field_gap_messages.tsv`；摘要 §6
- 字段解混淆模板：`docs/proto_audit_3_8_live/field_evidence_template.tsv`
- 上游来源与版本对照：本文件 §2（并记录 hash/commit）
- 主要问题列表：本文件 §7
- 下一轮任务拆分/依赖/风险/验收：本文件 §8
- 证据文件：`docs/proto_audit_3_8_live/client_protocol_fields_v5.tsv`、`lts_msgid_fields.json`；生成器 `build_inventory.py`

## 10. 未确认问题与下一步报告口径

- **已确认**：main HEAD、真实客户端 NetDefine 3951 IDs 与仓库 netdef 数组一致、32 个 MsgID 缺失、143 个字段缺口、真实客户端/lts/master hash 与 commit、Inventory 统计、本轮 build/自测/基线校验结果。
- **部分确认**：真实客户端字段提取有 199 unresolved；lts 是社区参考；服务端 102 dedicated 的业务行为与历史测试；登录/进世界链路代码存在但无真实客户端验证。
- **待验证**：所有字段含义；221 个占位消息的真实结构；lts 92 个字段号差异；A 级官服运行时行为；真实 3.8 客户端联调；历史回归脚本在最终提交上的复跑。
- **未实现**：32 个 MsgID 的 schema；12 个 namespaced 类型完整字段；321 enum schema；1222 个 skeleton 业务；官服账号/SDK/实名/防沉迷；真实客户端完整业务。
