# R4-00 专项审计报告：鸣潮 4.0 LIVE 协议拆包完整性核验

- **任务 ID：** `R4-00`（见 `docs/DEEPSEEK_TASK_R4_00_PROTOCOL_EXTRACTION_AUDIT.md`）
- **审计分支：** `upgrade/wuwa-4.0-live`
- **基线 Commit：** `be16c401df855be098e364d34d5d002857ee407d`
- **目标版本：** 鸣潮 4.0 LIVE（严禁混入测试服 / β / 3.8 LIVE / 社区推测）
- **审计工具与环境：** `scripts/audit_protocol40.py`（`audit_protocol40.py/1.0.0`），Linux Ubuntu 24.04 x64，Python `3.12.16`
- **机器可读汇总：** `ProtocolData/audit/protocol_audit_summary.json`
- **原始运行日志：** `docs/audit/R4_00_PROTOCOL_AUDIT_RAW_20261226.log`
- **审计声明：** 本报告为执行者提交的实测审计事实、原始证据与自评，**不构成最终验收通过**；最终结论由独立审计方（GPT）复核。

---

## 0. 执行摘要与阶段结论

### 最终阶段决策：`CONTINUE_BOUNDED_PROTOCOL_WORK`

> **核心判断：**
> - 仓库中的 **`ProtocolData/candidate_4_0/`** 来源于官方 PC 4.0.0 LIVE 资源包 `pakchunk18-WindowsNoEditor.pak` 的 `Aki.Protocol.dll` .NET 反射快照（`reflected_protocol_types.json`），其 4,145 条 MsgID、1,387 对 Request/Response 配对、5,910 个消息类及 12 份派生文件的确定性生成已在本机 **12/12 SHA-256 独立复现通过（E1）**，且未混入 3.8/测试服/社区数据。
> - **但不能直接关闭协议阶段（`CLOSE_PROTOCOL_PHASE`）**，同时也不属于完全缺少来源证据（`BLOCKED_MISSING_SOURCE_EVIDENCE`），原因是有 **4 项有界、可定位的协议层缺口/缺陷** 会直接影响后续真实客户端联调与业务迁移：
>   1. **根目录 `ProtocolData/*` 仍是 3.8 LIVE**（3,919 条，4/4 文件 SHA-256 命中 `official_baseline_3_8.json`，且相对 3.8 `data/netdef.json` 的 3,951 条仍缺 32 条）；仅 `ProtocolData/candidate_4_0/` 是 4.0 PC 候选。
>   2. **CLR 反射类型盲区（52.07% 字段）**：`ProtocolDump/Program.cs` 仅读取 CLR `PropertyType`（`System.Int32/Int64/UInt32/UInt64`），未分析 `WriteTo`/`InternalWriteTo` IL 或 `FieldCodec`，因此无法区分 `int32` vs `sint32`/`sfixed32`、`int64` vs `sint64`/`sfixed64`、`uint32` vs `fixed32`、`uint64` vs `fixed64`（共 **7,605/14,605** 字段 + **190** 个整数 map key），且未读取 `Has*`（proto3 显式 `optional`）与 `packed` 标志。而 3.8 LIVE 实证存在 **14** 个 `sint32`/`sint64`/`fixed32`/`fixed64`/`sfixed32`/`sfixed64` 字段，表明库洛确实使用非标准整型 wire 编码。
>   3. **2 个真实嵌套枚举被静默丢弃（文档计数有误）**：`Aki.Protocol.PbMapMarkType+Types+ENUMS`（17 值）与 `Aki.Protocol.SceneMonsterState+Types+ENUMS`（3 值）被 `scripts/build_protocol40.py:48` 的 `if "+" not in k` 过滤丢弃，未进入 `protocol_schema.json` 与 `protocol_final.proto`（原报告 `4.0-live-protocol-diff.md` 误将 491 拆为 369+122 `*OneofCase`，实际为 369 顶层/子命名空间枚举 + 120 `*OneofCase` + 2 丢失嵌套真实枚举）。
>   4. **跨平台/原始二进制证据边界 + 服务端 4.0 运行时 3.8 残留污染**：
>      - 协议源是 **PC 4.0.0 LIVE**，而 Android 客户端基线是 **4.0.1**（`versionCode=187841710`，基础 APK/OBB 的 64,918 个资源中实测无 `Aki.Protocol.dll` 与 `Protocol.js`）；PC 4.0.0 与 Android 4.0.1 跨平台一致性及 `protoVersion`/`configVersion` 均 **未验证（E4）**；且原始 `Aki.Protocol.dll` / `pakchunk18` 未提交进仓库，步骤 1（DLL 反射）无法仅靠仓库独立重跑。
>      - 服务端 `WUWA_PROTOCOL=4.0` 运行时目前仅真实消费 **26/4,145（0.63%）** 条消息，同时 `Dispatcher.InstallSkeletons()` 仍将 **1,324 条 3.8 `handler_plan.json`** 骨架灌入 4.0 注册表（其中 944 条在 4.0 不存在、252 条撞到 4.0 Response/Notify/Push ID），`SweepExpiredMails()` 仍硬编码已删除的 3.8 MsgID `29079`，`GameLink.OnFrame` 拦截全部 117 条客户端 `Push` 帧，`1650 HeartbeatRequest` 为空实现未回 `1651`。

---

## 1. 审计范围与证据等级说明

严格遵循 `docs/ACCEPTANCE_EVIDENCE_STANDARD.md`：
- **E1（独立实测）：** 本审计者在本机实际执行 `scripts/audit_protocol40.py`（内含临时目录重跑 `scripts/build_protocol40.py`、全量解析 `.proto`/`.tsv`/`.json`、扫描 64,918 条 APK 资源清单、静态扫描 C# 源码）所取得的原始输出与退出码。
- **E2（源码/仓库产物确认）：** 直接读取仓库源码、JSON/TSV/Proto 产物及已保存的提取/反射日志（明确标明“保存日志，非本机重跑 DLL 反射”）。
- **E3（推断/间接证据）：** 如通过唯一短名将 45 个 `EMessageId` 落到子命名空间，或由 CLR `System.Int32` 推断 proto 类型为 `int32`。
- **E4（未知/阻塞）：** 如 `protoVersion`/`configVersion`、Android 4.0.1 热更包 `Aki.Protocol.dll` 一致性、原始 DLL 内 `WriteTo` IL 的真实 wire 编码。

---

## 2. 分项审计结果

### A. 版本来源与可复现性

#### A.1 双端版本身份核对（不得混为一谈）

| 维度 | Android 客户端基线（阶段 A/B） | 协议提取来源（阶段 C） | 证据等级 |
|---|---|---|---|
| 目标版本/平台 | Android `com.kurogame.mingchao` **4.0.1** (`versionCode=187841710`) | Windows PC 官方 CN G152 资源包 **4.0.0** | E2 |
| 原始包身份 | `鸣潮_4.0.1_187841710_33_官渠_5316ab06ee0aea0e3e0a5f16eb3ec00c_shelled.apk` (`1,404,431,400 B`) | `pakchunk18-WindowsNoEditor.pak` (`106,784,628 B`) | E2（外部文件不在仓库） |
| 原始包 SHA-256 | `8846b66e75354a860ee47e81a39ecbeb39960818e1815a4bf0875779ecaef8aa` | `352c12e525eb6d6f65ef59185b90d1b74fcfb8c487e766b7c046163da7f15f26` | E2（manifest 记录） |
| 内嵌/解包关键文件 | `assets/main.obb.png` (`1,256,908,414 B`, SHA-256 `9d88cad015045c94767fa27ed961c4a252d923c4ce5d959f4f2f7dd01b4ddb95`)；`DefaultKuroApp.ini` 写 `AppVersion=4.0.0 / AppBuildNum=9813541 / Product / CN_release` | `Client/Content/Aki/ScriptAssemblies//Aki.Protocol.dll` (`14,222,336 B`, SHA-256 `f722491861b1281b35fff6cf1507947b5f0a800afd709ae3f3ab25fed17841ff`, SHA-1 `1bb228452d1fc67a5418bbe478f5f4f3a6cb57c2`) | E2 |
| 是否含协议定义 | **否（E1 实测确认）**：全量扫描 `pak_resources_manifest.jsonl.gz` 共 **64,918** 条资源，`ScriptAssemblies/` 仅含 `Aki.Launcher.dll` 与 180 个框架 DLL，**无 `Aki.Protocol.dll`、无 `Protocol.js`、无 `NetDefine.js`**；`/Aki/Protocol/` 下仅有 `EAttributeType.uasset/.uexp`。 | **是**：`Aki.Protocol.dll` 反射输出 `7,226` CLR 类型（`5,910` 消息类 + `491` 枚举），`reflected_protocol_types.json` 内嵌 `sha256` 与 `protocol40_pc_pak18_extraction.json` 一致。 | E1 / E2 |
| 跨平台一致性 | **未验证（E4）**：缺少 Android 4.0.1 热更下载的 `Aki.Protocol.dll` 或真机抓包，禁止将 PC 4.0.0 等同于 Android 4.0.1。 | 同左 | E4 |

#### A.2 产物分层与 SHA-256 清单

1. **原始外部输入（不在 Git 仓库中 — 构成步骤 1 独立复现缺口）**
   - `鸣潮_4.0.1_..._shelled.apk`：`1,404,431,400 B`，SHA-256 `8846b66e75354a860ee47e81a39ecbeb39960818e1815a4bf0875779ecaef8aa`（`present_in_repo=false`）
   - `assets/main.obb.png`：`1,256,908,414 B`，SHA-256 `9d88cad015045c94767fa27ed961c4a252d923c4ce5d959f4f2f7dd01b4ddb95`（`present_in_repo=false`）
   - `pc_pakchunk18-WindowsNoEditor.pak`：`106,784,628 B`，SHA-256 `352c12e525eb6d6f65ef59185b90d1b74fcfb8c487e766b7c046163da7f15f26`（`present_in_repo=false`）
   - `Aki.Protocol.dll`（解包产物）：`14,222,336 B`，SHA-256 `f722491861b1281b35fff6cf1507947b5f0a800afd709ae3f3ab25fed17841ff`（`present_in_repo=false`）

2. **仓库内中间产物与提取/生成工具（E1 实测 SHA-256）**
   | 路径 | 大小 (B) | SHA-256 | 说明 |
   |---|---:|---|---|
   | `data/baseline_provenance/apk40_20261225/reflected_protocol_types.json` | 7,065,198 | `240583884fad755bca6bc72ad798afbcf76dd247e312c2b30b95b061b4a16761` | Git LF 检出；转回 Windows CRLF 后为 `7,331,216 B`、SHA-256 `0e7a97125c7b9c8450e9c497e13009d22ab12044b8c0e9af8906f8a9faf593c5`，与 `generation_provenance.json` **字节一致（E1）** |
   | `data/baseline_provenance/apk40_20261225/protocol40_pc_pak18_extraction.json` | 2,953 | `3fe8871953f59907d3785a474f0340a36f41b58165161f778e3461fd404596f1` | pak18 解包 8 项清单 |
   | `data/baseline_provenance/apk40_20261225/protocol40_reflect.log` | 306 | `29f813bf0232bb0f0da46b1a59556986d605f4c13a67312e8f61bfaa971bf3d4` | UTF-16LE 保存日志（非本机重跑） |
   | `data/baseline_provenance/apk40_20261225/protocol40_build_run_a.log` | 2,846 | `0315241483f79221d6b99c4e6b71f4f94163bb4c1253680e7f3a15fb299c05f1` | UTF-16LE 保存日志 |
   | `data/baseline_provenance/apk40_20261225/protocol40_build_run_b.log` | 2,846 | `0315241483f79221d6b99c4e6b71f4f94163bb4c1253680e7f3a15fb299c05f1` | 与 run_a 字节一致 |
   | `tools/protocol40/ProtocolDump/Program.cs` | 3,321 | `bc445a16a9f4bc8beebbd4140f013e6372bb9447329d5b19b29be62796a41b25` | .NET 9 反射器源码 |
   | `scripts/build_protocol40.py` | 18,198 | `fd3d10d9219a0f124455d1c0c376d845a468c8f5126f605212c822ab244df3aa` | 确定性协议生成器 |

3. **仓库内 4.0 候选最终产物（E1 实测 SHA-256 & 独立复现验证）**
   | 路径 | 大小 (B) | 仓库 SHA-256 | 本机重跑 `build_protocol40.py` |
   |---|---:|---|---|
   | `ProtocolData/candidate_4_0/protocol_schema.json` | 3,608,792 | `bf9a0bb425967a71c60c639cca660384355cf6ab03d0ef8f11c2bbf5abb49afa` | **MATCH (E1)** |
   | `ProtocolData/candidate_4_0/protocol_enums.json` | 541,670 | `b8ca705294ccbceda3f5d8c8f8022e83537b164a2d29f88695138680532f0bb2` | **MATCH (E1)** |
   | `ProtocolData/candidate_4_0/protocol_final.proto` | 1,553,562 | `b54a992b416043cd87f0411c90913c1fb06309e24bb3f67b5884c8db4b4d2eab` | **MATCH (E1)** |
   | `ProtocolData/candidate_4_0/protocol_final.tsv` | 236,241 | `4a9bf87f7681e03ba212382943117d645e42ba023249e23362b3acb606c8b878` | **MATCH (E1)** |
   | `ProtocolData/candidate_4_0/netdef.json` | 99,585 | `c8c2b85a7650c1aad929b0f60ddddae9a1ce6c88d308010fc7ac986fb5ba3fcf` | **MATCH (E1)** |
   | `data/candidate_4_0/netdef.json` | 99,585 | `c8c2b85a7650c1aad929b0f60ddddae9a1ce6c88d308010fc7ac986fb5ba3fcf` | **MATCH (E1, 与上份字节一致)** |
   | `data/audit/protocol40_diff_summary.json` | 1,039 | `ffef6b4bf8743d9df1322321a57b141ba756f5acf9437a3e8303bc5b8ee0edbb` | **MATCH (E1)** |
   | `data/audit/protocol40_diff.json.gz` | 246,729 | `0a24584453d888565d780c3902c79d1527366477b1689056c2a21b3879c0a6a1` | **MATCH (E1)** |
   | `data/audit/protocol40_{added,removed,changed,unchanged}_ids.txt` | 4 文件 | 全部见 `protocol_audit_summary.json` | **4/4 MATCH (E1)** |

4. **仓库根目录 `ProtocolData/*` 真实身份核验（重要纠偏）**
   - `ProtocolData/protocol_final.proto` (`623,899 B`, SHA-256 `4abe1aec...`) == `official_baseline_3_8.json` (**3.8 LIVE**)
   - `ProtocolData/protocol_final.tsv` (`250,698 B`, SHA-256 `1167efd2...`) == `official_baseline_3_8.json` (**3.8 LIVE**)
   - `ProtocolData/protocol_schema.json` (`1,719,528 B`, SHA-256 `2f9b318e...`) == `official_baseline_3_8.json` (**3.8 LIVE**)
   - `data/netdef.json` (`38,383 B`, SHA-256 `edcff96e...`) == `official_baseline_3_8.json` (**3.8 LIVE**)
   - 结论：**根目录 `ProtocolData/*` 全部为 3.8 LIVE 基线文件，未覆盖为 4.0**；4.0 候选全部隔离在 `ProtocolData/candidate_4_0/`（及 `data/candidate_4_0/netdef.json`）。`ProtocolData/candidate_4_0/*` 中 **0 条** 混入 3.8、测试服或社区数据。

#### A.3 可复现性边界
- **步骤 2（`reflected_protocol_types.json` → `ProtocolData/candidate_4_0/*` + `data/audit/protocol40_*`）：** 本机实测 `python3 scripts/build_protocol40.py` 退出码 `0`，**12/12 输出文件 SHA-256 与仓库文件完全一致（E1）**。唯一跨 OS 差异为 `reflected_protocol_types.json` 在 Git 中以 LF 检出（`24058388...`）而原 Windows 运行记录为 CRLF（`0e7a9712...`），规范化换行后字节完全一致。
- **步骤 1（`pakchunk18` → `Aki.Protocol.dll` → `reflected_protocol_types.json`）：** **不可仅凭仓库独立重跑（证据缺失）**，因为 `pakchunk18-WindowsNoEditor.pak` 与 `Aki.Protocol.dll` 未存入仓库，当前仅依赖阶段 C 提交的提取清单与 UTF-16 反射日志（E2）。

---

### B. 消息清单完整性（E1 全量机审）

#### B.1 各产物消息数与类型分布对照

| 产物 / 注册表 | 版本 | MsgID 总数 | 去重后数 | 重复 ID | Request | Response | Notify | Push | 类型总数 (Classes/Types) |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| `reflected_protocol_types.json` (`EMessageId` + 4 分类枚举) | 4.0 PC | 4,145 | 4,145 | 0 | 1,387 | 1,387 | 1,254 | 117 | 5,910 |
| `ProtocolData/candidate_4_0/protocol_final.tsv` | 4.0 PC | 4,145 | 4,145 | 0 | 1,387 | 1,387 | 1,254 | 117 | — |
| `ProtocolData/candidate_4_0/protocol_schema.json` | 4.0 PC | 4,145 | 4,145 | 0 | — | — | — | — | 5,910 |
| `ProtocolData/candidate_4_0/protocol_final.proto` | 4.0 PC | — | — | — | — | — | — | — | 5,910 (+5 命名空间 wrapper) |
| `ProtocolData/candidate_4_0/netdef.json` & `data/candidate_4_0/netdef.json` | 4.0 PC | 4,145 | 4,145 | 0 | 1,387 | 1,387 | 1,254 | 117 | — |
| 服务端 `Dispatcher.ReqToResp`（`WUWA_PROTOCOL=4.0`） | 4.0 PC | 1,387 对 | 1,387 对 | 0 | 1,387 | 1,387 | — | — | 仅载入 `requestIds/responseIds` |
| 服务端 `ProtocolV4Service.Register`（实际 4.0 业务） | 4.0 PC | **26 活跃** | 26 | 0 | 12（1 空） | 11（+1 未发） | 3 | 0 | 消费 0.63% |
| 服务端 `Dispatcher.InstallSkeletons`（**3.8 污染**） | **3.8** | **1,324** | 1,324 | 0 | 见 §E | — | — | — | 错误灌入 3.8 `handler_plan.json` |
| 根目录 `ProtocolData/protocol_final.tsv` & `protocol_schema.json` | 3.8 LIVE | 3,919 | 3,919 | 0 | 1,324* | 1,324* | — | — | 5,265 (`.proto` 解析 5,400) |
| 根目录 `data/netdef.json` | 3.8 LIVE | 3,951 | 3,951 | 0 | 1,324 | 1,324 | 1,192 | 111 | 较 3.8 schema 多 **32** 个 MsgID |

#### B.2 交叉一致性与异常核查（4.0 候选）
- **跨产物集合一致：** Reflection `EMessageId` == TSV == JSON `messages` == `netdef.kindById` == `netdef` 四列表并集（全部为 4,145，逐 ID 类型/字段数/分类 **0 差异**）。
- **四分类互斥完备：** `1,387 + 1,387 + 1,254 + 117 = 4,145`，四类枚举两两无交集且并集等于 `EMessageId`。
- **ID 范围与边界：** 最小 `101`，最大 `29992`；全部落入线协议 `ushort` (`1..65535`) 合法范围；**0 个重复 MsgID、0 个同类型多 ID、0 个跨命名空间同名短名、0 个 ID 指向不存在的 message**。
- **ID→类映射方式：** `4,100` 条直接命中 `Aki.Protocol.<Name>`；**`45` 条** 位于 `Ai` / `CombatMessage` / `Debug` / `Summon` 子命名空间，通过全局唯一短名匹配映射（记为 `inferred`）。
- **Request ↔ Response 配对：** `1,387` 条 Request 全部以 `Request` 结尾、`1,387` 条 Response 全部以 `Response` 结尾，按业务词干 **1,387/1,387 一一配对、0 缺失**。其中仅 **7 对** 编号相邻（`rspId == reqId + 1`，即 101/102、103/104、105/106、107/108、111/112、1650/1651 等基础消息），其余 **1,380 对** 编号非相邻。
- **未配对单向消息分类：**
  - `Notify`（**1,254** 条）：服务端→客户端单向通知（由 `ENotifyMessageId` 定义，无配对 Response 属正常设计）。
  - `Push`（**117** 条）：客户端→服务端单向推送（由 `EPushMessageId` 定义，无配对 Response 属正常设计）。
- **未绑定 MsgID 的 1,765 个类（可达性与孤儿分析）：**
  - 从 4,145 个 MsgID 根消息做全图传递可达遍历：**1,720** 个为被 MsgID 消息实际引用的嵌套/共享子消息；
  - 剩余 **45** 个为不可达孤儿类型（如 `AddBuffContext`、`BulletContext`、`GachaRecord0612RedisPb`、`PbMapMarkType`、`SceneMonsterState`、`QuestTimerNotify` 等——部分为服务端内部/Redis/上下文或仅承载嵌套枚举的壳消息，完整 45 项清单见 `ProtocolData/audit/protocol_audit_summary.json`）。
- **客户端真实消费清单来源与边界：** 当前所有 4,145 条来自 `Aki.Protocol.dll` 枚举声明，**未**静态反编译 `Aki.Game.dll` / `Aki.Core.dll` 统计客户端实际发送/接收调用点，也未做真实客户端抓包；因此无法区分“已废弃未调用消息”与“活跃消息”。

---

### C. Proto 结构与字段准确性

#### C.1 `.proto` 文本全量解析与 JSON Schema 一致性（E1）
自研零依赖 proto3 解析器对 `ProtocolData/candidate_4_0/protocol_final.proto` 全文解析：
- `syntax = "proto3"`，`package = "Aki.Protocol"`，**0 未解析行，0 未闭合块，0 重复 message，0 重复 enum**。
- 扣除 5 个子命名空间包装壳（`Ai`, `BattleDefine`, `CombatMessage`, `Debug`, `Summon`）后，解析出 **5,910** 个真实 message，与 `protocol_schema.json["types"]` 集合完全一致，全部 **14,605** 字段（含 `repeated`/`map`/`oneof`）与 schema **0 差异**。
- 369 个顶层/子命名空间 enum 与 `protocol_schema.json["enums"]` 完全一致（`.proto` 中为了满足 proto3 包级作用域加了 `<EnumName>_` 前缀）。

#### C.2 发现的结构缺陷与反射盲区

1. **[缺陷 C-1 — 冲突/缺失] 2 个真实嵌套枚举被 `build_protocol40.py` 静默丢弃**
   - `reflected_protocol_types.json` 共反射 **491** 个 CLR 枚举：
     - `369` 个顶层/子命名空间真实枚举（已进入 `protocol_schema.json` 与 `protocol_final.proto`）；
     - `120` 个 `*OneofCase` 编译器辅助枚举（已用于精确还原 120 组 `oneof`，共 1,101 个成员字段，0 冲突）；
     - **`2` 个真实嵌套枚举被误滤丢弃**：
       - `Aki.Protocol.PbMapMarkType+Types+ENUMS`（17 值：`None=0 .. Collectibles=16`）
       - `Aki.Protocol.SceneMonsterState+Types+ENUMS`（3 值：`NotCreate=0, Alive=1, Death=2`）
   - 根因：`scripts/build_protocol40.py:48` 使用 `if "+" not in k` 粗暴过滤所有带 `+` 的枚举，将上述 2 个嵌套枚举错误归入 `protocol_enums.json["non_oneof_helpers"]`，导致 `protocol_final.proto` 中的 `message PbMapMarkType {}`（L35651）与 `message SceneMonsterState {}`（L43736）沦为空壳；同时旧报告 `4.0-live-protocol-diff.md` 将 120+2 误报为“122 个 `*OneofCase`”。

2. **[缺陷 C-2 — 高风险反射盲区] CLR 反射无法区分 `int*` / `sint*` / `fixed*` / `sfixed*`（占全部字段 52.07%）**
   - `tools/protocol40/ProtocolDump/Program.cs:33-49` 仅反射 CLR `PropertyType`，不解析 `WriteTo`/`InternalWriteTo` IL 或 `FieldCodec`：
     - `System.Int32` → 一律映射 `int32`（**6,300** 字段 + **187** map key），无法区分 `int32` / `sint32`(ZigZag) / `sfixed32`(wire type 5)；
     - `System.Int64` → 一律映射 `int64`（**1,219** 字段 + **3** map key），无法区分 `int64` / `sint64`(ZigZag) / `sfixed64`(wire type 1)；
     - `System.UInt32` → 一律映射 `uint32`（**21** 字段），无法区分 `uint32` / `fixed32`(wire type 5)；
     - `System.UInt64` → 一律映射 `uint64`（**4** 字段），无法区分 `uint64` / `fixed64`(wire type 1)；
   - 合计受影响字段 **7,605 / 14,605（52.07%，含 61 个仅 map key 为整数的 map 字段）**，波及 **2,257 / 4,145** 个 MsgID 顶层消息。
   - **反证（E1）：** 3.8 LIVE `ProtocolData/protocol_schema.json` 中实测存在 **14** 个非标准整型字段（`sint32`: 8、`sint64`: 2、`fixed32`: 1、`fixed64`: 1、`sfixed32`: 1、`sfixed64`: 1，分布于 `V5s`, `F3s`, `xks`, `hkS`(16964), `UXn`(17144), `PXn`(28351)）。因此 **不能假设 4.0 全部整型均为标准 varint `int32/int64`**；在解析 `Aki.Protocol.dll` 的 `WriteTo` IL 前，这 7,605 个字段的精确整型子类型只能标为 **`inferred`**。

3. **[盲区 C-3] 其他无法从当前反射器恢复的 `.proto` 语义**
   - `proto3 optional` 显式存在性（`ProtocolDump` 未检查 `Has*` 属性）；
   - `repeated` 标量 `[packed=true/false]` 真实线格式选项；
   - 原始 `.proto` 大小写（snake_case/camelCase）与 `deprecated`（因裁剪后 `Descriptor` 返回 `null`）；
   - `protoVersion` / `configVersion`（当前 `netdef.json` 留 `null`）。

4. **[特性 C-4] 枚举特殊情况与合法性**
   - `9` 个枚举在 `Aki.Protocol.dll` 中没有 `0` 值，`build_protocol40.py` 在 `.proto` 中补了合成项 `<Enum>_UNSPECIFIED = 0`。经实测这 9 个全部为消息 ID/配置掩码枚举（`EMessageId`, `ERequestMessageId`, `EResponseMessageId`, `ENotifyMessageId`, `EPushMessageId`, `ECombat*DataMessage`, `EProtoConfigMask`），**0 个消息字段引用它们**，对 wire 无副作用。
   - `6` 个枚举含负值（`ChooseOp`, `RogueConstVar`, `RogueSelectOp`, `RogueTalentState`, `RogueWeeklyConstVar`, `SelectOp`，最小 `-3`）；**0** 个枚举有重复数值（`allow_alias`）。
   - `303` 个 schema 枚举被字段引用，`66` 个未直接被字段引用（含消息 ID 枚举等）。

5. **[专项核查 C-5] 字段 Tag vs Protobuf Wire Key（`tag * 8 + wireType`）**
   - **机制确认（E2）：** `tools/protocol40/ProtocolDump/Program.cs:34-36` 直接读取 `protoc` 生成的 `<PropName>FieldNumber` 静态整型常量，**结构上不会将 wire key 误作字段 tag**。
   - **全量校验（E1）：** 14,605 字段 `min_tag = 1`, `max_tag = 10001`（`GameCtxPb` 等大扩展消息用 1001..10001）；**0 个 `<= 0`、0 个落入保留区间 `19000..19999`、0 个 `> 536870911`、0 个消息存在重复 tag**。
   - **启发式复核：** 全库有 5 个消息字段号形如 `[8,9,13]` / `[9,10,13]` / `[8,10,13]`（如 `EndSkillResponse`, `FlowEndNotify`, `RoleQuestPointStateResponse`）。人工核验确认这与 `ItemUseRequest`（`Count=8, ItemId=13`）一致，均属库洛 `.proto` 字段号偏移/洗牌特征，而非 wire key（若为 wire key，`string`/`message` 类型的 `EndSkillResponse.UseSkillInfo=10` 对应 tag=1 wt=2，但相邻 `SkillSingleId=9` 若按 wire key 解出 wt=1 64-bit，与实际 `int32` 矛盾，证实其就是真实 field tag `9, 10, 13`）。

6. **[拓扑结构 C-6]**
   - `repeated` 字段：`2,499`；`map` 字段：`207`（key 类型：`int32`=187, `string`=17, `int64`=3；value 分类：`scalar`=129, `message`=77, `enum`=1）；`oneof`：`120` 组（`1,101` 字段，0 个 repeated/map 混入）。
   - 空消息：`273` 个已映射 MsgID + `42` 个未映射类（含被抽空嵌套枚举的 `PbMapMarkType` / `SceneMonsterState`）。
   - 递归环：`0` 个直接自递归，**`2` 个互递归 SCC**：`{DynamicInteractCtxPb, GameCtxPb}` 与 `{FRSacrifice, FRUnitEatingAction, FRUnitEatingActionGroup, FloroRanchUnitActionMsg}`。
   - 高频共享类型 Top 5：`Vector` (127 次引用)、`ConditionTask` (66)、`Rotator` (44)、`CombatCommon` (44)、`EntityCtxPb` (41)。

#### C.3 代表性人工抽查样本（直读 `protocol_final.proto` + `protocol_schema.json`）

| 样本类型 | 消息/枚举名（MsgID） | 核验位置 | 抽查结果 |
|---|---|---|---|
| 核心建角 | `CreateCharacterRequest` (101) / `Response` (102) | `protocol_final.proto:21907-21917` | `Sex=1(int32), Name=2(string)` / `Code=1(ErrorCode), Name=2, PlayerId=3, CreateTime=4`；tag 合法，但 `int32` 仍受 CLR 盲区约束 |
| 核心登录 | `LoginRequest` (103) | `protocol_schema.json` | 30 字段（tag 1..28, 30..31，tag 29 空缺符合 proto 字段废弃惯例）；较 3.8 新增 tag `[4,12,18,31]` |
| 洗牌字段号 | `ItemUseRequest` (15964) / `Response` (25131) | `protocol_final.proto:30052-30059` | `Count=8(int32), ItemId=13(int32)` / `ErrCode=3(ErrorCode)`；确认来自 `*FieldNumber` 非 wire key |
| `oneof` 结构 | `ActionOpenSystemParam` | `protocol_final.proto:17904-17918` | `oneof Message` 含 9 个子消息（tag 3..11），与 `*OneofCase` 枚举 100% 对齐；注意 `Pb.cs` 运行时不强制互斥 |
| `map` 结构 | `AbyssChallengeRoomInfoNotify` | `protocol_schema.json` | `map<int32, int32> RoleEquipMap = 13`；`Pb.cs` 支持 map 编解码，但 `int32` 受 CLR 盲区约束 |
| 子命名空间包装 | `Ai.AiBlackboardCdResponse` (16286) | `protocol_final.proto:49278-49292` | 正确嵌套于 `message Ai {}`；MsgID→类映射依赖全局唯一短名推断 |
| 负值枚举 | `ChooseOp` | `protocol_final.proto:468-472` | `NormalSelect=0, GiveUp=-2, Refresh=-1`；proto3 合法 |
| **丢失嵌套枚举** | `PbMapMarkType` / `SceneMonsterState` | `protocol_final.proto:35651, 43736` | **异常确认**：proto 中渲染为空 `message {}`，其 `+Types+ENUMS`（17 值 / 3 值）被误过滤 |

---

### D. 4.0 与 3.8 差异审计（双口径：按 MsgID + 按真实消息名）

#### D.1 对比输入与版本身份
- **3.8 侧：** 仓库根目录 `ProtocolData/protocol_schema.json`（3,919 MsgID / 5,265 类型 / 12,711 字段）、`ProtocolData/protocol_final.proto`（321 enum）、`data/netdef.json`（3,951 MsgID — 比 3.8 schema 多 32 条，其中 9 条编号在 4.0 中出现）、`data/baseline_provenance/baseline38/msgid_realname_3.8.tsv`（794 条已知 3.8 真实消息名）。
- **4.0 侧：** `ProtocolData/candidate_4_0/protocol_schema.json`（4,145 MsgID / 5,910 类型 / 14,605 字段 / 369 schema 枚举）及 `reflected_protocol_types.json`（+2 嵌套真实枚举）。

#### D.2 关键发现：3.8 → 4.0 发生大规模 MsgID 重排与字段号洗牌（解决 R4-08）

1. **按数字 MsgID 对比（3.8 schema 3,919 vs 4.0 4,145）：**
   - 新增 MsgID：**3,009**；删除 MsgID：**2,783**；数字重叠 MsgID：**1,136**。
   - 原 `build_protocol40.py` 按“含字段名”比较给出 `changed=1,133 / unchanged=3`；本审计新增**忽略字段名的 wire 级签名对比**，结果如下：
     | 1,136 重叠 MsgID 的 Wire 级分类 | 数量 | 说明 |
     |---|---:|---|
     | `both_empty` | 3 | 两侧均为空消息 |
     | `wire_exact_match_name_only_diff` | 7 | 仅混淆名→CLR 名差异，wire 完全一致 |
     | `wire_match_except_3_8_enum_as_int32` | 6 | 3.8 schema 无 enum 表将枚举记为 `int32`，wire 同为 varint(0) |
     | `wire_structure_changed` | **1,120** | 真正结构变化或 **MsgID 撞号重分配** |
   - **为什么高达 1,120 条发生 wire 变化？（关键事实）**
     - 在 1,136 个重叠 ID 中，按 `kind` 分类就有 **853** 个连 Request/Response/Notify/Push 方向都变了（仅 283 个同 kind）。
     - 在 `msgid_realname_3.8.tsv` 有 3.8 真名记录的 **237** 个重叠 ID 中：仅 **10** 个是同一个消息（`103, 104, 105, 106, 107, 108, 110, 111, 112, 1650`），其余 **227 个（95.8%）全部是不同业务消息撞到了同一个数字 ID**（例如 `116`: `VersionInfoPush` → `CheckClientPush`；`15031`: `GameplayCueResponse` → `BathPhotoRequest`；`15222`: `PhantomItemRemoveNotify` → `MulCorniceMeetingRewardResponse`）。

2. **按 3.8 已知真实消息名对齐对比（794 条已知真名）：**
   - 保持同一 MsgID：**10** 条（上述核心引导/心跳消息；其中 `104/105/106/107/108/111/112/1650` 全部保持原字段 tag，`103 LoginRequest` 新增 tag `[4,12,18,31]`，`110 LogoutNotify` 新增 tag `[3]`）；
   - **迁移到新 MsgID：653 条（82.2%）**；4.0 中同名消失：131 条。
   - 对全部 **663** 条同名对齐消息（10+653）做忽略字段名的 wire 签名对比：
     - `wire_exact_match_name_only_diff`：**14** 条
     - `wire_match_except_3_8_enum_as_int32`：**11** 条
     - `wire_structure_changed`：**638** 条（累计 tag 新增 792、删除 677、同 tag 类型/基数变 422）——主因是 15000+ 业务消息不仅重排 MsgID，**字段号（tag）也普遍重新洗牌**（如实测 `NormalItemResponse` `22771 tag 8 → 17824 tag 3`、`WeaponItemResponse` `24074 tag 10 → 24350 tag 2`、`PlayerBasicInfoGetResponse` `19022 tags [3,11] → 25498 tags [1,6]`、`PbGetRoleListNotify` `23798 tag 5 → 17182 tag 6`）。
   - *注：101/102/109/1651 不在 794 条 `msgid_realname_3.8.tsv` 中，经人工逐条核对：`101`（3.8 3f→4.0 2f）、`102`（4f tag 1..4 一致，Code 转枚举）、`109`（1f tag 1 一致）、`1651`（3.8 1f→4.0 空消息）。*

3. **枚举对比：**
   - 3.8 `.proto` 解析出 **321** 个枚举（因类名混淆无法按枚举名直接配对），4.0 反射真实枚举 **371** 个（369 进 schema + 2 丢失）。去掉 `Proto_` 前缀按成员名+数值集合精确匹配命中 **84** 个。
   - 错误码枚举 `Q4n`（3.8，**5,226** 项）vs `ErrorCode`（4.0，**5,438** 项）：3.8 的全部 **5,226** 个数值错误码在 4.0 中 100% 保留，4.0 净新增 **212** 个错误码、删除 **0** 个。

4. **沿用 3.8 核查：**
   - `ProtocolData/candidate_4_0/*` 中沿用 3.8 协议定义数：**0**；
   - 根目录 `ProtocolData/*` 仍为 3.8：**3,919** 条；
   - 4.0 运行时误载入 3.8 `data/handler_plan.json` 骨架：**1,324** 条。

---

### E. 服务端实际消费情况（`WUWA_PROTOCOL=4.0`，E2 源码核验 + E1 脚本扫描）

1. **协议文件实际消费链：**
   - `src/Runtime.cs:33,49,53` 在 `WUWA_PROTOCOL=4.0` 时加载 `ProtocolData/candidate_4_0/protocol_schema.json`（给 `PbSchema`）与 `data/candidate_4_0/netdef.json`（给 `Dispatcher.ReqToResp`）。
   - `protocol_final.proto`、`protocol_final.tsv`、`protocol_enums.json` **均不被服务端运行时读取**（仅为离线/审计/参考产物）。
2. **MsgID 消费覆盖统计（4,145 总量）：**
   - **真实 4.0 业务已消费：26 / 4,145（0.63%）**
     - 已注册 Request Handler（`src/Services/ProtocolV4Service.cs`）：**12** 条 — `111, 103, 101, 105, 107, 1650, 27989, 20879, 18882, 17800, 25867, 15964`（其中 `1650 HeartbeatRequest` 为空回调 `_ => {}`，实际会发送回包的仅 **11** 条）；
     - 实际编码发送 Response：**11** 条 — `112, 104, 102, 106, 108, 25498, 20301, 17824, 24683, 24350, 25131`（外加 `1651` 已配对但未发）；
     - 实际编码推送 Notify：**3** 条 — `17182 PbGetRoleListNotify`、`19931 NormalItemRemoveNotify`、`24142 NormalItemUpdateNotify`；
     - 客户端 `Push`（`EPushMessageId`，117 条）：**0 / 117**。
   - **仅完成协议定义、未接入 4.0 业务：4,119 / 4,145（99.37%）**。
   - `ProtocolV4Service.cs` 中使用的全部顶层/嵌套字段（含 `.Aki.Protocol.roleInfo`, `PlayerDetails`, `NormalItem`, `ValidTimeItem`, `WeaponItem`）及 10 个硬编码 `ErrorCode` 常量，经脚本逐项核验均与 4.0 schema **0 错配**。
3. **审计检出的 5 项服务端消费缺陷：**
   - **E-DEFECT-1（中）：** `src/Runtime.cs:56` 在 4.0 模式下仍调用 `Dispatcher.InstallSkeletons()`，将 **1,324 条 3.8 `data/handler_plan.json`** 注册进 `Dispatcher.Handlers`。经核对这 1,324 个 3.8 ID 在 4.0 中：**944** 个不存在、**135** 个是 4.0 Response、**101** 个是 4.0 Notify、**16** 个是 4.0 Push、仅 **128** 个落到 4.0 Request（且已知真名中仅 5 个同名、23 个撞到不同 Request、100 个 3.8 真名未知）。虽默认 `strictSkeleton` 返回异常而非假成功，但仍污染 `Handlers.Count` 且若开启 `WUWA_LEGACY_SKELETON=1` 将直接按 3.8 字段错发。
   - **E-DEFECT-2（中）：** `src/Runtime.cs:76-101` 的 `SweepExpiredMails()` 定时任务在 4.0 模式下仍调用 `MailService.PushDeleteNotify`，硬编码 3.8 MsgID **`29079`**——该 ID 在 4.0 schema 中**不存在**，触发时必抛 `PbException`。
   - **E-DEFECT-3（中）：** `src/Net.cs:226-230` 的 `GameLink.OnFrame` 丢弃一切 `f.Type != Wire.TYPE_REQUEST` 的帧，导致全部 **117 条 `EPushMessageId`**（客户端→服务端 Push）在传输层即被丢弃；同时帧类型 1/2/3/4 的方向依据仍仅来自 3.8 `Core/Net/Net.js`，尚未在 4.0 `Aki.Core.dll` 中独立确认。
   - **E-DEFECT-4（低）：** `src/Services/ProtocolV4Service.cs:182` 将 `1650 HeartbeatRequest` 注册为空实现 `_ => {}`，未回复配对的 `1651 HeartbeatResponse`。
   - **E-DEFECT-5（中）：** `src/Pb.cs` 启动加载 `PbSchema.Load` 不校验 `netdef.json` 与 `schema.messages` 的一致性、不校验悬空 `ref`、完全忽略 `oneofs` 互斥约束、将 `repeated` 标量编码为 unpacked（proto3 标准默认 packed，虽然解码器兼容两者），且编码时遇到未解析子消息 `ref` 会静默跳过。

---

## 3. 强制状态分类矩阵（按 R4-00 §3）

> 严守规则：**禁止将 `carried_forward_unverified` 或 `inferred` 计入 `confirmed_4_0_live`**。所有 `confirmed_4_0_live` 均附带范围限定：仅代表已追溯至官方 **PC 4.0.0 LIVE `Aki.Protocol.dll` 反射快照**，不代表已验证 Android 4.0.1 跨平台一致或原始 DLL IL。

| 审计对象（口径） | 总量 | `confirmed_4_0_live` | `verified_unchanged_from_3_8` | `carried_forward_unverified` | `inferred` | `missing` | `conflicting` | `not_applicable` |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| **4.0 候选 MsgID 注册**（`EMessageId`→类） | 4,145 | 4,100 (98.91%) | 0 | 0 | 45 (1.09%) | 0 | 0 | 0 |
| **4.0 候选消息 Wire 结构**（严格口径：含任意 CLR 模糊整型或子命名空间推断即判 `inferred`） | 4,145 | 1,871 (45.14%) | 2 (0.05%: `111`, `1650`) | 0 | 2,272 (54.81%) | 0 | 0 | 0 |
| **4.0 候选全部字段**（5,910 类） | 14,605 | 7,000 (47.93%) | 0 | 0 | 7,605 (52.07%) | 0 | 0 | 0 |
| **4.0 反射全部枚举**（`reflected_protocol_types.json`） | 491 | 369 (75.15%) | 0 | 0 | 0 | 0 | 2 (0.41%) | 120 (24.44% `*OneofCase`) |
| **仓库根目录 `ProtocolData/*`**（仍为 3.8 LIVE） | 3,951 | 0 | 0 | 3,919 (99.19%) | 0 | 32 (0.81%) | 0 | 0 |

**关键元数据与跨版本项状态：**
- `protoVersion` / `configVersion` / `configMd5`：**`missing`**（`netdef.json` 置 `null`）
- Android 4.0.1 热更包 `Aki.Protocol.dll` 与跨平台一致性：**`missing`**
- 原始 `Aki.Protocol.dll` 二进制在仓库内独立复现证据：**`missing`**
- 2 个嵌套真实枚举（`PbMapMarkType+Types+ENUMS`, `SceneMonsterState+Types+ENUMS`）：**`conflicting`**（反射存在 vs schema/proto 缺失及旧报告误记为 `*OneofCase`）

---

## 4. 可复现审计命令与验证记录（E1）

```bash
python3 scripts/audit_protocol40.py \
  --summary-out ProtocolData/audit/protocol_audit_summary.json \
  --log-out docs/audit/R4_00_PROTOCOL_AUDIT_RAW_20261226.log
```

- **执行环境：** Linux Ubuntu 24.04 x64，Python `3.12.16`
- **退出码：** `0`
- **原始日志：** `docs/audit/R4_00_PROTOCOL_AUDIT_RAW_20261226.log`
- **机器可读产物：** `ProtocolData/audit/protocol_audit_summary.json`
- **内部子验证：** 在临时目录独立重跑 `python3 scripts/build_protocol40.py`（退出码 `0`），核对 12 份 4.0 生成物 SHA-256 **12/12 匹配**。
- **未执行项（标记 NOT RUN）：**
  - `protoc` 编译验证：`NOT RUN`（本机未安装 `protoc` / `grpc_tools`；改由全量 Python proto3 解析器完成 0 未解析行结构核验，旧报告中 Windows `grpc_tools.protoc` 通过记录仅按 E2 采信）。
  - `ProtocolDump` 对原始 `Aki.Protocol.dll` 重跑：`NOT RUN`（原始 DLL 未入库）。
  - 真实 4.0 客户端 E2E 联调：`NOT RUN`（无真机/热更客户端环境）。

---

## 5. 剩余缺口、阻塞评估与下一轮有界范围

### 是否阻塞业务开发？
- **对单点核心服务端逻辑修复（如 R4-03 重连校验、R4-04 初始角色数据、R4-05 单个道具业务纵切）：** **不完全阻塞**（涉及的登录/建角/角色/背包/道具使用消息 ID 与字段号均来自 PC 4.0.0 真实反射，且目前全为常规整数/字符串/枚举字段）。
- **对真实 4.0 客户端 E2E 联调与大规模业务模块迁移：** **阻塞**（CLR 整型 wire 模糊性、3.8 骨架/定时推送残留、客户端 Push 帧被拦截、Android 4.0.1 一致性与 `protoVersion` 缺失必须在联调前收口）。

### 推荐的下一轮有界协议收口任务（严禁泛化为“继续研究全部 Proto”）

1. **ProtocolDump IL 增强（消除 52.07% CLR 整型模糊）：** 针对官方 PC 4.0.0 `Aki.Protocol.dll` 解析 `WriteTo`/`InternalWriteTo`（或 `FieldCodec`）IL，实证恢复所有 `sint32/sint64/fixed32/fixed64/sfixed32/sfixed64`、`packed` 与 `Has*`（`optional`）语义；完成后将 `inferred` 字段降为实证 `confirmed_4_0_live`。
2. **修复 `build_protocol40.py` 嵌套枚举过滤：** 保留 `+Types+ENUMS`（`PbMapMarkType` 与 `SceneMonsterState`）写入 `protocol_schema.json` 与 `protocol_final.proto`，修正枚举计数（371 真实 + 120 `*OneofCase`）。
3. **清理 4.0 服务端运行时 3.8 协议污染：** `ProtocolV4` 模式下禁止安装 3.8 `handler_plan.json` 骨架、隔离 `SweepExpiredMails()` 的 `29079` 推送、修正 `1650` 心跳回包 `1651`、补齐 `PbSchema` 启动一致性校验并明确 `EPushMessageId` 帧处理策略。
4. **跨平台与版本常量补证：** 获取 Android 4.0.1 热更 `Aki.Protocol.dll`（或实机抓包）比对 PC 4.0.0 协议哈希，并在 `Aki.Core.dll` 中定位 `protoVersion`/`configVersion` 与 4.0 帧头方向契约。

完成以上 4 项有界收口并经独立审计后，即可正式作出 `CLOSE_PROTOCOL_PHASE` 决策。
