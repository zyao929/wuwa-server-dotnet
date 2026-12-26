# R4-00B 阶段报告：Android 4.0 客户端协议重新提取与可复现工程建设

- **任务 ID：** `R4-00B`（见 `docs/DEEPSEEK_TASK_R4_00B_REPRODUCIBLE_ANDROID_EXTRACTION.md`）
- **执行者：** `Antigravity`
- **当前状态：** **`COMPLETED`**
- **工作分支：** `upgrade/wuwa-4.0-live`（严禁且未修改 `main` 与只读对照基线 `ProtocolData/candidate_4_0/`）
- **基线 Commit：** `ef8bfaec44ab7d17f9f9b899db1322497bd3b445`（本任务框架提交；本次提取产物提交 SHA 见交付汇报及回读记录）
- **完成日期：** `2026-12-26`

> **边界与合规声明：**
> 1. **本轮完成不等于 4.0 协议阶段关闭。** 本报告交付真实客户端输入登记、可复现提取工程、IL 级全量 wire-type 实证、5 分类结构化差异与独立干净环境复跑验收结果，提交后暂停等待独立审计裁决。
> 2. **三层证据严格区分（R4-00B §4）：** 本轮通过静态读取官方 `Aki.Protocol.dll` 元数据及 `WriteTo`/`IBufferMessage.InternalWriteTo`/`.cctor`（`FieldCodec.For*`、`MapField.Codec`、`WriteRawTag`）IL 字节码，确认的是**客户端源码/序列化器声明与编码规则（E1 静态实证）**，而非真实官服线上抓包（**E4 抓包验证：`NOT RUN`**）。
> 3. **仓库保护：** 完整 APK（1.40 GB）、热更 `.pak`、解包 `.dll` 均保存于仓库外部路径 `/home/antigravity/downloads_r4_00b/`，**零二进制、零密钥、零令牌提交至 Git**；`main` 与 `ProtocolData/candidate_4_0/` 全程零修改。

---

## 1. 输入安装包与官方热更来源登记（R4-00B §2）

因用户无法直接上传 1.4 GB 安装包，按用户明确授权从官网入口 `https://newfederation.kurogames-global.com/` 溯源下载官服 Android 4.0.1 安装包，并从安装包内部配置文件链路溯源获取对应官服 Android 4.0 LIVE 热更脚本包（全部校验和已登记于 `ProtocolData/extraction_4_0_rerun/source_manifest.json`）。

### 1.1 主输入：官服 Android 4.0.1 APK（实测校验与内部元数据）

- **原始文件名：** `鸣潮_4.0.1_187841710_33_官渠_5316ab06ee0aea0e3e0a5f16eb3ec00c_shelled.apk`
- **官方获取链路：** `https://newfederation.kurogames-global.com/` → `https://download.kurogames.com/mc_WnGtDn85y8lJB4mTmYHYuNjIl9n6YGVm/official/cn/zh-Hans/android_app.json` → `https://mirrors-package-mc.aki-game.com/client/download/20261224103649_rCfrtuIfkY6eyxi1mt/...`
- **提供/获取时间（UTC）：** `2026-12-26T04:10:57Z`
- **文件大小：** `1,404,431,400` 字节
- **SHA-256：** `8846b66e75354a860ee47e81a39ecbeb39960818e1815a4bf0875779ecaef8aa`
- **SHA-1：** `7bd2bed67aa9897d85923abd653dea9e0c3728dc`
- **MD5：** `5316ab06ee0aea0e3e0a5f16eb3ec00c`（与文件名校验后缀及历史登记基线完全一致）
- **ZIP 完整性：** `zip_integrity_ok = true`（`2,613` 项，无损坏成员）
- **内部 `AndroidManifest.xml`（纯 Python AXML 解析，非文件名推断）：**
  - `package_name`：`com.kurogame.mingchao`
  - `version_name`：`4.0.1` | `version_code`：`187841710`
  - `min_sdk`：`24` | `target_sdk`：`33` | `abis`：`["arm64-v8a"]`
- **签名证书（`androguard==4.1.4` 提取）：**
  - Subject / Issuer：`CN=KuroGame, O=Guangzhou Kuro Technology Co. Ltd, OU=Guangzhou Kuro Technology Co. Ltd, L=GuangZhou, ST=GuangDong, C=CN`
  - 证书 SHA-256：`b8ef6c7946afd218271616aa73d54b04b68cc2de56047e914038674aeba56a46`
  - 证书 SHA-1：`456574abddec74010a18261d40a113836573bd96`
  - 有效期：`2022-06-17 11:52:09+00:00` 至 `2122-05-24 11:52:09+00:00`（`rsassa_pkcs1v15`）
- **内嵌 OBB 容器：** `assets/main.obb.png`（`1,256,908,414` 字节，SHA-256 `9d88cad015045c94767fa27ed961c4a252d923c4ce5d959f4f2f7dd01b4ddb95`）

### 1.2 OBB 基础 `.pak` 全量扫描结果（先定位、绝不预设）

对 APK 内 `assets/main.obb.png` 中全部 5 个基础 `.pak` 执行索引扫描（见 `extraction_manifest.json`）：

| Pak 文件 | 大小 (B) | SHA-256（前 16 位） | 索引可读 | 条目数 | 压缩方式 | 扫描结论 |
|---|---:|---|---:|---:|---|---|
| `pakchunk0-Android_ASTC.pak` | 197,702,540 | `fcecd93d2ef7330b` | 是 | 8,637 | None, Oodle, Zlib | 含配置：`AppVersion=4.0.0`、`AppBuildNum=9813541`、`Stream=branch_4.0_final`、`BuildId=16969572660639`、`PatchVersion=4.0.0`、`bNeedHotPatch=true`；**无协议 DLL** |
| `pakchunk1-Android_ASTC.pak` | 219,583,758 | `7cfdd9d8aa79079c` | 是 | 3,332 | None, Oodle | 仅含 `Client/Content/Aki/ScriptAssemblies/Aki.Launcher.dll`；**无 `Aki.Protocol.dll`** |
| `pakchunk102-Android_ASTC.pak` | 903,166 | `b9156b5487bb3fee` | **否（跳过并记录）** | 0 | None | 默认密钥无法解密索引（`no AES key decrypts index to footer SHA1`），如实记录于日志与清单，未静默忽略 |
| `pakchunk23-Android_ASTC.pak` | 838,629,647 | `f506f35c0ec7c603` | 是 | 52,935 | None, Oodle | 引擎与美术资源；**无协议 DLL** |
| `pakchunk3-Android_ASTC.pak` | 934 | `df7a04c266ea68a5` | 是 | 1 | None, Oodle | 元数据占位；**无协议 DLL** |

### 1.3 官方 Android 4.0 LIVE 热更链路溯源与跨平台一致性实证

从 APK `pakchunk0-Android_ASTC.pak` 的 `Client/Config/Kuro/KuroPublicConfig.ini` 实测读取到 4.0 LIVE 真实热更路径：
- `UrlPath = l2ptDfJ2fUk3OZtFu3FKZOiJEu92Y3Jt`（注意：旧文档中的 `kbPMKpDKmsKhEOtqa6C87q4MzxVaWQmc` 指向的是 3.8.17 资源，本轮严格以 4.0.1 APK 内部配置为准）
- `https://aki-config-aliyun.aki-game.com/l2ptDfJ2fUk3OZtFu3FKZOiJEu92Y3Jt/index.json` → `CdnUrl[0] = https://cdn-huoshan-cn-mc.aki-game.com/prod/client`
- `.../Android/config.json`：`PackageVersion = 4.0.0`、`ChangeList = 10021710`、`ResVersions.resource.Version = 4.0.11`、`IndexSha1 = B9934072E00E9BEFE970D101BBF5C391DA79C447`
- `.../Android/4.0.11/ManifestResource.txt`（实测 SHA-1 与 `IndexSha1` 完全一致）中登记了两个 Android 脚本程序集包：

| 热更 Pak | 大小 (B) | Manifest 登记 SHA-1（实测通过） | 文件 SHA-256 | 内含 `Aki.Protocol.dll` 大小 & SHA-256 | 说明 |
|---|---:|---|---|---|---|
| **Android 4.0.0 Base**<br>`pakchunk18-Android_ASTC.pak` | 106,765,620 | `a97a088cd859f5d39b07eb4b6013e93915faf762` | `7f7d5e5e4c12b1f059a27d2831e59b86696fb03d3fdf1edc61f50997a5b43970` | `14,222,336 B`<br>`f722491861b1281b35fff6cf1507947b5f0a800afd709ae3f3ab25fed17841ff` | **与 PC 4.0.0 `Aki.Protocol.dll` 逐字节完全一致（SHA-256 100% 相同）**，直接实证 4.0.0 阶段 Android 与 PC 协议定义零平台漂移 |
| **Android 4.0.11 LIVE 热更（本轮主提取输入）**<br>`pakchunk18-Android_ASTC_P.pak` | 106,459,289 | `34095ea61c652aac7a014d13ff054ce28c751944` | `83c0ef7fa44408965e5335dc26d558b1b7dca379f6c59fa5303c4566176c73fc` | `14,227,456 B`<br>`f9deacaabcde7abbab0127e3878da1fca6beeb1f40c897cd7e7417876269f647` | 4.0.11 LIVE 线上热更版本（ChangeList `10021710`），较 4.0.0 增量新增 2 条消息、4 个字段、8 个错误码；全部 7 个条目解包 SHA-1 逐项验证通过 |

---

## 2. 可复现提取工程与实际执行记录（R4-00B §3）

### 2.1 工程文件清单

| 路径 | 职责 |
|---|---|
| `scripts/protocol_extraction_4_0/README.md` | 从干净环境安装依赖、运行非破坏性提取、核对确定性 SHA-256 的完整手册 |
| `scripts/protocol_extraction_4_0/config.example.json` | 参数化配置模板（禁止硬编码临时云电脑路径） |
| `scripts/protocol_extraction_4_0/requirements.txt` | 固定 Python 依赖：`androguard==4.1.4`, `asn1crypto==1.5.1`, `cryptography==50.0.2`, `loguru==0.7.3` |
| `scripts/protocol_extraction_4_0/extract.py`（`extract.py/1.1.0`） | 统一入口：输入登记 → OBB 5-pak 扫描 & Kuro v12 热更 pak 解包（逐项 SHA-1 校验）→ 调用 `ProtocolIlInspect` → 确定性生成 `proto/` + `raw_metadata/` + `reports/` + `file_hashes.json` → 5 分类差异 |
| `scripts/protocol_extraction_4_0/tools/apk_inspector.py` | APK/XAPK/ZIP/目录哈希、ZIP 完整性、纯 Python 二进制 AXML 解析、ABI 与签名证书提取 |
| `scripts/protocol_extraction_4_0/tools/diff_candidate.py` | 与只读基线 `ProtocolData/candidate_4_0/protocol_schema.json` 的 5 分类结构化差异分析 |
| `tools/protocol40/ProtocolIlInspect/`（`ProtocolIlInspect/1.0.0`） | 零外部 NuGet 依赖 `.NET 8` BCL (`System.Reflection.Metadata`) 静态元数据 + IL 分析器（无需加载 `Google.Protobuf.dll`），解析全部类型/嵌套枚举/`Has*` 显式 `optional`，并扫描 `WriteTo`、`*InternalWriteTo`、`.cctor`（`FieldCodec.For*`、`MapField.Codec`、`WriteRawTag`/`WriteTag`）实证 wire-type 与 `packed` 标志 |

### 2.2 实际运行环境与命令（Run 1 主提取）

- **操作系统 / CPU：** `Linux-6.18.65-x86_64-with-glibc2.39`（Ubuntu 24.04 `x86_64`）
- **Python：** `3.12.16`（独立 venv `/tmp/r4_00b_venv1`，按 `requirements.txt` 安装：`androguard==4.1.4`, `asn1crypto==1.5.1`, `cryptography==50.0.2`, `loguru==0.7.3`）
- **.NET SDK：** `8.0.134`（构建 `ProtocolIlInspect.csproj`：`0 Warning(s), 0 Error(s)`）
- **Java：** `openjdk 21.0.13.0.3`
- **执行命令（退出码 `0`，总耗时 `63.251s`）：**

```bash
/tmp/r4_00b_venv1/bin/python3 scripts/protocol_extraction_4_0/extract.py \
  --input "/home/antigravity/downloads_r4_00b/鸣潮_4.0.1_187841710_33_官渠_5316ab06ee0aea0e3e0a5f16eb3ec00c_shelled.apk" \
  --hotpatch-pak "/home/antigravity/downloads_r4_00b/android_hotpatch/pakchunk18-Android_ASTC_P.pak" \
  --hotpatch-note "Official CN Android 4.0 LIVE hotpatch (res 4.0.11, ChangeList 10021710) traced from APK KuroPublicConfig.ini UrlPath=l2ptDfJ2fUk3OZtFu3FKZOiJEu92Y3Jt -> Android/config.json -> 4.0.11/ManifestResource.txt (SHA-1 verified)" \
  --out-dir ProtocolData/extraction_4_0_rerun \
  --log-dir logs/protocol_extraction_4_0 \
  --provided-at-utc "2026-12-26T04:10:57Z" \
  --channel-note "Downloaded directly per user instruction from https://newfederation.kurogames-global.com/ -> download.kurogames.com/mc_WnGtDn85y8lJB4mTmYHYuNjIl9n6YGVm/official/cn/zh-Hans/android_app.json -> mirrors-package-mc.aki-game.com"
```

### 2.3 提取成功 / 失败 / 未知 / 跳过统计及口径（R4-00B §4 & §10.4）

| 维度 | 数量 | 统计口径与来源说明 |
|---|---:|---|
| 扫描条目总数 | `2,636` | APK 内 `2,613` 项 + OBB ZIP 扫描条目 + 热更包 `7` 项（见 `extraction_manifest.json`） |
| OBB 基础 `.pak` 索引扫描成功 / 跳过 | `4` 成功 / `1` 跳过 | `pakchunk0/1/23/3` 成功；`pakchunk102-Android_ASTC.pak` 因使用非默认外部 AES 密钥索引不可读，已如实跳过并记录于 `extraction_manifest.json` 与 `extraction.log` |
| 热更 `.pak` 解包成功 / 失败 | `7` 成功 / `0` 失败 | `pakchunk18-Android_ASTC_P.pak` 全量 7 个条目（含 6 个 `Aki.*.dll`）解包且**内置 SHA-1 全部校验通过** |
| 协议程序集提取失败数 | `0` | `Aki.Protocol.dll`（`14,227,456 B`）`ProtocolIlInspect` 退出码 `0`，`failures = []` |
| 消息 ID 映射（`EMessageId` → 类） | `4,147` | 全量 100% 解析（含 `Request`/`Response`/`Notify`/`Push` 4 类），**0 悬空、0 重复** |
| 消息类型总数（`protocol_schema.json`） | `5,912` | `.proto` 中另含 5 个命名空间外层 wrapper（`Ai`, `BattleDefine`, `CombatMessage`, `Debug`, `Summon`），`parse_proto3_file` 解析共 `5,917` 个 message、**`0` 未解析行、`0` 未闭合块、`0` 悬空类型引用** |
| 真实枚举总数 | `371` | `369` 个顶层/子命名空间枚举 + **`2` 个已恢复的嵌套真实枚举（`+Types+ENUMS`）**（另准确识别并隔离 `116` 个 `OneofCase` 辅助枚举） |
| 字段总数与客户端 IL 实证覆盖率 | `14,609 / 14,609` (`100%`) | 全部 `14,609` 个字段均获得 `WriteTo`/`*InternalWriteTo`/`.cctor` IL 实证（`il_confirmed = 14,609`, `clr_only_unresolved = 0`, `il_conflicting = 0`） |
| 显式 `optional` / `packed` 恢复 | `119` / `1,011` | `119` 个 proto3 显式 `optional`（来自 `Has*` 布尔属性）；`1,011` 个 packable 重复标量/枚举字段实证 `packed = true`（`0` 个非 packable `string`/`bytes`/`message` 字段误标 `packed`） |
| 真实线上 Wire 行为验证（E4 抓包） | **`0 / 14,609`（`NOT RUN`）** | 严格区分：客户端 IL 证据 ≠ 官服真实抓包证据；未在抓包验证前宣称已验证线上编码行为 |

---

## 3. R4-00 重点遗留项逐项复核结果（R4-00B §4 & §10.5）

### 3.1 两个曾被旧脚本过滤丢弃的嵌套枚举（100% 恢复）

旧版 `scripts/build_protocol40.py` 使用 `"+" in full_name` 粗暴过滤，误丢了 2 个真实的嵌套枚举。本轮 `ProtocolIlInspect` 仅过滤 `*OneofCase` 辅助枚举并显式保留真实嵌套枚举（`is_nested_real_enum = true`），完整恢复如下（详见 `proto/protocol_enums.json` 与 `proto/protocol_final.proto`）：

1. **`Aki.Protocol.PbMapMarkType+Types+ENUMS`**（作用域：嵌套于 `message PbMapMarkType` 内，共 **17** 个成员）：
   `None=0, Custom=1, Quest=2, Building=3, TemporaryTeleport=4, SoundBox=5, TreasureBox=6, TreasureBoxPoint=7, CalmingWindBell=8, EnrichmentArea=9, EnrichmentAreaChild=10, HookLockSoundBox=11, HonamiStory=12, HonamiStoryChild=13, LahairoHookLock=14, LiangYuanSoundBox=15, Collectibles=16`
2. **`Aki.Protocol.SceneMonsterState+Types+ENUMS`**（作用域：嵌套于 `message SceneMonsterState` 内，共 **3** 个成员）：
   `NotCreate=0, Alive=1, Death=2`

### 3.2 7,605 个 Wire 类型歧义整型字段逐项复核结果

- **口径核对：** 旧基线 `ProtocolData/candidate_4_0/protocol_schema.json` 中共有 **`7,605`** 个含歧义 CLR 整型（`int32`/`int64`/`uint32`/`uint64`）的字段（精确构成：`7,410` 个非 map 字段 + `195` 个键或值含整型的 map 字段，其中 map key 含整型 `190` 个、map value 含整型 `134` 个、键值同时含整型重叠 `129` 个，`7,410 + 190 + 134 - 129 = 7,605`）。
- **逐项复核结论（完整账本见 `ProtocolData/extraction_4_0_rerun/reports/field_wire_evidence_ledger.json` 与 `raw_metadata/protocol_il_inspect.json.gz`）：**
  - **`7,605 / 7,605`（100.00%）** 均在 `Aki.Protocol.dll` 的序列化 IL（`WriteTo` / `IBufferMessage.InternalWriteTo` / `.cctor` `FieldCodec.For*` / `MapField.Codec`）中取得精确编码器与 wire tag 实证（`wire_evidence_status = "il_confirmed"`，`unresolved = 0`，`missing = 0`）。
  - **`7,589 / 7,605`** 由 IL 实证确认确实为标准默认整型编码（`int32`/`int64`/`uint32`/`uint64`）。
  - **`16 / 7,605`** 由 IL 实证确认为**非默认整型 wire 类型**（`CONFIRMED_CORRECTION`），旧基线因仅靠 CLR 反射将其全部错误退化为 `int*`/`uint*`：

| # | 类型 | 字段 | Tag | 旧候选产物类型（CLR 默认） | 本轮 IL 实证真实 Protobuf 类型 | 备注 |
|---:|---|---|---:|---|---|---|
| 1 | `.Aki.Protocol.AddUnlockedDetectionTextNotify` | `UnlockedDetectionTextIds` | 13 | `repeated int32` | **`repeated sint32 [packed = true]`** | ZigZag varint |
| 2 | `.Aki.Protocol.AddUnlockedGuideNotify` | `UnlockedGuideIds` | 8 | `repeated int32` | **`repeated sint32 [packed = true]`** | ZigZag varint |
| 3 | `.Aki.Protocol.BoardGridDynamicConfig` | `RowIndex` | 1 | `int32` | **`sint32`** | ZigZag varint |
| 4 | `.Aki.Protocol.BoardGridDynamicConfig` | `ColumnIndex` | 2 | `int32` | **`sint32`** | ZigZag varint |
| 5 | `.Aki.Protocol.BoardGridDynamicConfig` | `Flags` | 3 | `int64` | **`sint64`** | ZigZag varint |
| 6 | `.Aki.Protocol.DamageShowNotify` | `Damage` | 7 | `int32` | **`sint32`** | **高影响战斗广播字段**（负值/伤害 ZigZag） |
| 7 | `.Aki.Protocol.NetTestData` | `DataSInt32` | 4 | `int32` | **`sint32`** | ZigZag varint |
| 8 | `.Aki.Protocol.NetTestData` | `DataSInt64` | 7 | `int64` | **`sint64`** | ZigZag varint |
| 9 | `.Aki.Protocol.NetTestData` | `DataFixed32` | 9 | `uint32` | **`fixed32`** | 32-bit 定长（wireType=5） |
| 10 | `.Aki.Protocol.NetTestData` | `DataFixed64` | 10 | `uint64` | **`fixed64`** | 64-bit 定长（wireType=1） |
| 11 | `.Aki.Protocol.NetTestData` | `DataSFixed32` | 11 | `int32` | **`sfixed32`** | 32-bit 定长（wireType=5） |
| 12 | `.Aki.Protocol.NetTestData` | `DataSFixed64` | 12 | `int64` | **`sfixed64`** | 64-bit 定长（wireType=1） |
| 13 | `.Aki.Protocol.RoleTowerRankScoreRange` | `MaxScore` | 2 | `uint64` | **`fixed64`** | **高影响排行字段**（64-bit 定长，wireType=1） |
| 14 | `.Aki.Protocol.RoleTowerRankScoreRange` | `MinScore` | 3 | `uint64` | **`fixed64`** | **高影响排行字段**（64-bit 定长，wireType=1） |
| 15 | `.Aki.Protocol.UnlockDetectionLabelInfo` | `UnlockedGuideIds` | 1 | `repeated int32` | **`repeated sint32 [packed = true]`** | ZigZag varint |
| 16 | `.Aki.Protocol.UnlockDetectionLabelInfo` | `UnlockedDetectionTextIds` | 2 | `repeated int32` | **`repeated sint32 [packed = true]`** | ZigZag varint |

> **附注：** 同步验证了 Android 4.0.0 Base `pakchunk18-Android_ASTC.pak` 内的 `Aki.Protocol.dll`（`14,605 / 14,605` 全部 `il_confirmed`），其与 PC 4.0.0 `Aki.Protocol.dll` 逐字节完全相同，这 16 项非默认整型修正与 2 个嵌套枚举在 4.0.0 与 4.0.11 中完全一致。

---

## 4. 与只读基线 `ProtocolData/candidate_4_0/` 的 5 分类结构化差异（R4-00B §5 & §10.6）

完整机器可读报告位于 `ProtocolData/extraction_4_0_rerun/reports/diff_vs_candidate_4_0.json`（保留全部原始差异，未做任何人工抹平）。

| 分类 | 数量 | 详细构成与来源证据 | 处理建议 |
|---|---:|---|---|
| **`CONFIRMED_CORRECTION`** | **18** | 2 个被旧脚本丢弃的嵌套枚举（`PbMapMarkType.Types.ENUMS`, `SceneMonsterState.Types.ENUMS`） + 16 个 IL 实证非默认整型 wire 类型修正（含 `DamageShowNotify.Damage: sint32`、`RoleTowerRankScoreRange.{MaxScore,MinScore}: fixed64` 等；其中 4 个重复字段同时新增 `packed = true`） | **高优先级采纳**：旧 `candidate_4_0` 存在真实编解码缺陷，建议在后续审计通过后合入正式 4.0 协议源 |
| **`NEWLY_EXTRACTED`** | **1,126** | 旧产物缺失的元数据语义：`119` 个 proto3 显式 `optional`（来自 `Has*` 属性）+ `1,007` 个 `packed = true` 重复标量/枚举字段（连同上方 4 个重复修正项，共计 `1,011` 个 `packed = true`） | **建议采纳**：补齐 proto3 存在性检查与 packed 编码显式标注 |
| **`POSSIBLE_VERSION_OR_PLATFORM_DIFFERENCE`** | **9** | 结合 Android 4.0.0 Base == PC 4.0.0 逐字节一致的实证，确认全部 9 项均属于 **4.0.0 → 4.0.11 LIVE 热更增量**（非平台差异）：<br>1-2) 新增 MsgID `17101` (`DiceGameLoadoutNameCheckRequest`) & `18933` (`DiceGameLoadoutNameCheckResponse`)<br>3-5) `EMessageId` / `ERequestMessageId` / `EResponseMessageId` 对应新增<br>6) `ErrorCode` 新增 8 个枚举值（`DiceGameActivityTableNotFind`, `DiceGameChallengeTypeLimit`, `ErrFollowShooterInteractPoint*` ×4, `ErrNoAuthorizationItemConfig`, `MechaLevelSame`）<br>7-8) 新增消息类型 `DiceGameLoadoutNameCheckRequest`（tag 10 `Name: string`, tag 12 `ActivityId: int32`）与 `DiceGameLoadoutNameCheckResponse`（tag 2 `ErrorCode: ErrorCode`）<br>9) `DiceGameMatchSettleNotify` 新增 tag 12 `NewPlayerPreset: int32` | **建议记录并跟进**：确认目标服务端对齐 4.0.11 LIVE 后按增量合入 |
| **`FORMAT_OR_GENERATOR_CHANGE`** | **0** | 无仅因格式化/命名变更引入的伪差异 | — |
| **`UNRESOLVED`** | **0** | 所有差异均有明确客户端元数据或 IL 字节码证据归类 | — |
| **合计** | **1,153** | 旧基线：`4,145` 消息 / `5,910` 类型 / `369` 枚举 / `14,605` 字段 → 本轮 4.0.11：`4,147` 消息 / `5,912` 类型 / `371` 枚举 / `14,609` 字段 | — |

---

## 5. 干净环境复跑验收结果（R4-00B §6 & §10.7）

- **环境隔离方式：**
  - **Run 1（主提取）：** 独立虚拟环境 `/tmp/r4_00b_venv1` → 输出至 `ProtocolData/extraction_4_0_rerun` & `logs/protocol_extraction_4_0`（退出码 `0`，总耗时 `63.251s`）。
  - **Run 2（干净环境复跑）：** 重新创建完全独立的第二套虚拟环境 `/tmp/r4_00b_venv2`，严格按 `README.md` 从 `scripts/protocol_extraction_4_0/requirements.txt` 安装固定依赖，经 `sha256sum` 核对使用同一份 APK（`8846b66e...`）与热更 pak（`83c0ef7f...`），输出至独立目录 `/tmp/r4_00b_clean_rerun` & `/tmp/r4_00b_clean_logs`（退出码 `0`，总耗时 `69.738s`）。
- **逐文件 SHA-256 严格对比结论：** **9 / 9 个确定性产物 100% 逐字节 SHA-256 一致（`mismatches = 0`）**。

| 文件（相对输出目录） | 字节数 | Run 1 SHA-256 | Run 2 SHA-256 | 对比结果 |
|---|---:|---|---|---|
| `source_manifest.json` | 3,123 | `0bf2ba1e8ca733ca8703f0fe509c5cf7c22afda2b71384cd636a1c1d9049776d` | `0bf2ba1e8ca733ca8703f0fe509c5cf7c22afda2b71384cd636a1c1d9049776d` | **MATCH** |
| `raw_metadata/protocol_il_inspect.json.gz` | 437,209 | `f260f6531cb9aa8ce6d982cc25b3bedf85785c18d5467bce7eb9841b9c36c672` | `f260f6531cb9aa8ce6d982cc25b3bedf85785c18d5467bce7eb9841b9c36c672` | **MATCH** |
| `proto/protocol_schema.json` | 4,791,757 | `684a20a49d61b7302ef528674c1e7dedd7334d18f6b1a947cf29eb64d82bdad6` | `684a20a49d61b7302ef528674c1e7dedd7334d18f6b1a947cf29eb64d82bdad6` | **MATCH** |
| `proto/protocol_enums.json` | 542,640 | `2bd212411a1f42203ea949e2b5a8cdedffd89dedc4397131bd20ff38fee50f71` | `2bd212411a1f42203ea949e2b5a8cdedffd89dedc4397131bd20ff38fee50f71` | **MATCH** |
| `proto/protocol_final.proto` | 1,571,882 | `9463871c8d69ccd3dbef9006eb149fdf0c2f2c86b07cf6685dca7643d5ae5fba` | `9463871c8d69ccd3dbef9006eb149fdf0c2f2c86b07cf6685dca7643d5ae5fba` | **MATCH** |
| `proto/protocol_final.tsv` | 236,369 | `472a6590d036dbe6a6dc273f1f152181f366fe5c34de68ab7eb63555eabd396f` | `472a6590d036dbe6a6dc273f1f152181f366fe5c34de68ab7eb63555eabd396f` | **MATCH** |
| `proto/netdef.json` | 99,562 | `8166f0c2958e7802174fa015133c547a16f83cf68d51cfb732e0eace59a73c0a` | `8166f0c2958e7802174fa015133c547a16f83cf68d51cfb732e0eace59a73c0a` | **MATCH** |
| `reports/field_wire_evidence_ledger.json` | 3,441 | `95bf69e4f230db92fbf3cac5c51b57650fb823d43f67981cddd33530f359b715` | `95bf69e4f230db92fbf3cac5c51b57650fb823d43f67981cddd33530f359b715` | **MATCH** |
| `reports/diff_vs_candidate_4_0.json` | 505,806 | `bb547ad3469bfe80256e73a2664df42ec867a58a48094a9591e5ac97e2bcf3c1` | `bb547ad3469bfe80256e73a2664df42ec867a58a48094a9591e5ac97e2bcf3c1` | **MATCH** |
| `extraction_manifest.json` | 12,152 | `85673a43c03be913...` | `b54f63c978c686e6...` | **仅非确定计时字段差异**（已逐行 `difflib` 核对：剔除 `duration_sec`/`total_duration_sec` 及 `dotnet build` 输出中的 `Time Elapsed 00:00:02.41` vs `00:00:02.20` 后 100% 相同） |

---

## 6. R4-00B §8 验收标准核对清单

- [x] 实际输入安装包（及官方热更脚本包）已登记，SHA-256/SHA-1/MD5 可复核（`source_manifest.json`）。
- [x] 客户端版本（`4.0.1`/`187841710`、`AppVersion=4.0.0`/`BuildNum=9813541`、热更 `4.0.11`/`ChangeList=10021710`）和平台信息（`arm64-v8a`）均由内部元数据实证，无文件名推断。
- [x] 提取过程真实执行，命令、工具版本、退出码和完整日志齐全（`logs/protocol_extraction_4_0/{extraction.log,errors.log,environment.txt}`）。
- [x] 失败与跳过项未静默丢弃（`pakchunk102-Android_ASTC.pak` 加密索引跳过已显式登记，`failures = 0`）。
- [x] 两个嵌套枚举（`PbMapMarkType+Types+ENUMS`、`SceneMonsterState+Types+ENUMS`）已定位原始来源并 100% 恢复完整定义与作用域。
- [x] 7,605 个原歧义整型字段已逐项登记状态（`7,605/7,605` 获客户端 IL 实证，检出 16 项非默认整型修正；同时明确标注尚未经 E4 线上抓包验证）。
- [x] 生成结果与只读基线 `ProtocolData/candidate_4_0/` 已完成 5 分类结构化差异分析（`diff_vs_candidate_4_0.json`）。
- [x] 提取工程已在独立干净环境（`/tmp/r4_00b_venv2`）按文档从零复跑并通过 9/9 确定性文件 100% SHA-256 核对。
- [x] 未覆盖旧候选目录 `ProtocolData/candidate_4_0/`，未修改 `main`，未提交任何原始 APK/DLL/pak/密钥。
- [x] 所有交付物提交至 `upgrade/wuwa-4.0-live` 并执行 GitHub API 回读验证。

---

## 7. 尚存风险与下一步建议（R4-00B §10.9）

1. **尚无真实官服线上抓包（E4 = `NOT RUN`）：** 本轮 `il_confirmed` 证明了官方客户端 `Aki.Protocol.dll` 的真实序列化编码（如 `DamageShowNotify.Damage = sint32`、`RoleTowerRankScoreRange.{MaxScore,MinScore} = fixed64`），后续接入真实客户端联调或抓包时，建议优先抽检上述 16 个非默认整型字段与 119 个显式 `optional` 字段的线上报文。
2. **`pakchunk102-Android_ASTC.pak` 独立加密索引：** 该 903 KB 基础包使用非默认 AES 密钥，本轮未能扫描其索引；鉴于全部 `Aki.*.dll` 已在 `pakchunk1`（`Aki.Launcher.dll`）与 `pakchunk18-Android_ASTC[_P].pak`（6 个业务程序集）完整定位，其对协议定义影响风险极低，但仍作为透明局限留存。
3. **旧候选产物替换决策权交由独立审计：** 当前 `ProtocolData/candidate_4_0/` 保持原样只读，新产物独立存放于 `ProtocolData/extraction_4_0_rerun/`。建议 GPT 独立审计确认本轮 18 项 `CONFIRMED_CORRECTION`、1,126 项 `NEWLY_EXTRACTED` 与 9 项 4.0.11 热更增量后，再通过下一任务显式决定正式 4.0 协议基线切换及 C# 代码生成升级。
