# 鸣潮 3.8 LIVE 官服基准库（schema v2，资源来源链与版本清单）

本文件对应 `data/official_baseline_3_8.json`（schema `official_baseline_3_8.v2`）与 `scripts/verify_official_baseline.py`。
本轮只修改基准文档、基准 JSON、校验脚本及必要的基准辅助文件（`data/baseline_provenance/**`、`data/cdn_cache/index_official.plain.json`）；**未修改 `src/`，未写任何没有证据的官服运行规则**。

> **证据边界**：本库区分“客户端资源事实”和“官服运行行为规则”。A 级（可重复的 3.8 LIVE 官服行为或可靠官方客户端执行证据）规则目前为 **0**；B 级只确认客户端协议/配置资源事实，**不表示官服运行行为已确认**。官方客户端原始 APK/pak、客户端资源 manifest、平台/渠道字段和原始提取日志缺失，已明确列为未解决问题，不伪造。

## 一、相对路径规则

- 基准 JSON 内所有路径相对于仓库根（`wuwa-server-dotnet/`）；外部同辈目录以 `../` 开头：
  - 客户端解包：`../client38`
  - 原始备份包：`../audit_38_server_20261218/鸣潮3.8私服_服务端_2026-11-18`
  - 本地 3.8 冻结清单：`../baseline38`
  - Zigrika 镜像：`../zigrika-mirror`
- JSON 不含 `/root/...` 机器绝对路径；校验脚本默认按仓库根解析，支持 `--repo-root`、`--client-root`、`--original-package-root`、`--baseline38-root`、`--baseline` 显式覆盖。
- 用于干净环境的关键证据副本已放入仓库：`data/baseline_provenance/client38/**`（Protocol.js、NetDefine.js、DropPackage.js、Net.js、MailInstance.js）、`data/baseline_provenance/baseline38/**`、`data/baseline_provenance/community/**`、`data/baseline_provenance/ConfigDB_BuildInfo.txt`、`ConfigDB_ConfigVersion.txt`、`data/cdn_cache/index_official.plain.json`。外部原始文件存在时校验脚本可比对原文件 hash；默认缺失外部目录时使用仓库副本。

## 二、客户端原始资源来源链（已补齐字段；仍缺的原始物证明确标注）

JSON `provenance.clientOriginal` 与各 `resources` 条目包含：

| 项目 | 当前事实 | 状态 |
|---|---|---|
| 官方资源索引 | `data/cdn_cache/index_official.b64` 是官方启动器 bootstrap index（原包 `build_index.js` 下载自 `https://aki-config-aliyun.aki-game.com/kbPMKpDKmsKhEOtqa6C87q4MzxVaWQmc/index.json`）；不是完整客户端资源清单 | 启动器索引有；**客户端资源 manifest 缺失** |
| 版本标识 | `NetDefine.js`：`PROTO_VERSION=9217816`、`CONFIG_VERSION=9224282`；本地 frozen `baseline38` 的 3919 MsgID 与 2353 表名匹配；客户端源码无版本 manifest | 部分；**无官方客户端构建号/资源版本号** |
| 平台渠道 | launcher index 为 CN `prod/client` `aki-game.com`；`client38` 无平台/渠道字段；原包资料提到 `out_pc`、审查报告提及 Android APK 但 APK 不在工作区 | **平台/客户端渠道未证** |
| 原始文件 SHA256 | 原始 zip 大小 208,122,271 B，审查报告仅给 `sha256:aeb8b1e0…` 截断值；原始 zip/APK/pak 不在工作区，完整 SHA256 无；关键客户端 JS 副本的 SHA256 已记录并校验 | 副本有；**原始归档完整 SHA256 缺失** |
| 提取工具版本与 commit | `../extract_pak38.py`（副本 hash 记录于 `provenance.clientOriginal.extractionTool.sha256`）、`proto_extract5.js`、`merge_final.js`、`decode_all2.py` 等工具脚本存在；原包不是 git checkout，**commit/版本号未记录**；本轮记录每个工具脚本 SHA256 作为版本替代（`provenance.toolchain`） | **commit 缺失，sha256 已记录** |
| 提取命令 | JSON 每条资源 `extractionCommand` 记录脚本用法/本轮可见命令（如 `python3 extract_pak38.py <apk> <pak> <out>`、`node proto_extract5.js <Client/Content/Aki/JavaScript> <out>`、`python decode_all2.py`、`node export_netdef.js ...`）；历史精确命令行未保存 | **历史命令为脚本用法/本轮记录** |
| 提取日志 | 原包未保留原始提取日志；本轮生成 `data/baseline_provenance/provenance.log`，记录环境、版本文本、工具 hash、命令与资源事实；校验命令的实际输出记录在交付说明与本轮运行中 | 本轮日志有；**原始提取日志缺失** |
| 关键客户端文件 SHA256 | 副本 `data/baseline_provenance/client38/**` 与 `../client38` 原文件 hash 均记录：Protocol.js `3356189638b3c531a2ff3b249dc2b07f1fbc0943f4b2ca9674d5bcb0790eed31`、NetDefine.js `41b6e24268a9917bca8bfae43dea453a4ce3112278024b456a004009f49d15b8` 等；校验脚本同时校验副本与存在时的外部原文件 | 已校验 |
| Zigrika lts | `git ls-remote https://github.com/shilonyin/zigrika.git refs/heads/lts` 在 2026-12-19 查询到 commit `634582037e9bc806d10fa5d6decea251e5280e7f`；未 checkout、未使用其实现作为官服证据；本地 `../zigrika-mirror` 是 `master` 4.0（`ba15a94`） | commit 已记录；参考仅 C 级 |

## 三、证据等级修正（客户端事实 vs 官服运行行为）

规则字段新增：`factType`、`status`、`officialRuntimeBehaviorConfirmed`。

| 等级 | 本轮含义 | status | 规则数 | officialRuntimeBehaviorConfirmed |
|---|---|---|---|---:|---|
| A | 可重复 3.8 LIVE 官服行为/可靠官方客户端执行证据 | `official_behavior_confirmed` | 0 | true |
| B | 版本/来源可核验的客户端协议或配置资源事实 | `client_resource_fact_confirmed` | 12 | false |
| C | 社区 Zigrika/其他逆向源码参考 | `reference_only` | 2 | false |
| D | 当前 C# 源码、仓库文档、本地冻结/自测记录 | `pending` | 3 | false |
| E | 推断、来源不明、版本未证或派生 | `pending` | 20 | false |

- **没有 A 级规则**；**官服运行行为确认数=0**。
- B 级 12 条只是客户端/接口字段或 ConfigDB 3.8.0 分支表事实；表存在/客户端字段存在不证明官服运行时规则。
- C/D/E 共 25 条为 `pending`/`reference_only`。
- `summary.ruleGrades`、`statusCounts`、规则 ID 列表由 JSON 内容动态统计，校验脚本重新计算核对，不依赖文档手工数字。

### 当前已记录的规则清单

- **B（客户端资源/协议事实，`client_resource_fact_confirmed`，12）**：R001 协议 3919 MsgID；R002 字段/类型 schema；R003 1324 req/rsp 配对；R004 111/112 握手字段；R005 客户端 Seq 规则；R006 客户端 CRC 开关；R009 baseproperty/rolepropertygrowth（ConfigDB 3.8.0 分支）；R014 shopfixed（ConfigDB 3.8.0）；R015 itemexchangecontent（ConfigDB 3.8.0）；R019 DropPackage 客户端字段；R020 mail/mailcommontext（ConfigDB 3.8.0）；R021 邮件错误码/客户端状态字段。
- **C（社区/上游参考，`reference_only`，2）**：R036 社区字段真名/196 卡池；R037 Zigrika lts 参考（无原包 commit，本轮补 lts 远端 commit）。
- **D（本地证据，`pending`，3）**：R022 mail_config 自定义限额；R034 本地冻结 protocol/tables 校验；R035 vendor 归档/测试证书。
- **E（资源事实但版本未证/派生，`pending`，20）**：R007 HTTP 登录；R008 roleinfo（ConfigDB44）；R010 角色等级/突破（ConfigDB44）；R011 武器表组（ConfigDB44）；R012 声骸表组（ConfigDB44）；R013 iteminfo（ConfigDB44）；R016 gacha 表（ConfigDB44）；R017 questdata/questnodedata（ConfigDB44）；R018 DropPackage/DropGroup/DropUnit 配置（ConfigDB44）；R023 activitysign 重复表；R024 exploreprogress；R025 instancedungeon；R026 掉落固定预览/候选统计；R027 DropUnit raw BinData；R028 vision_recommend 版本风险；R029 ConfigDB 新旧混合；R030 重复表选择；R031 完整性统计；R032 commonparam 缺失；R033 activity_open_times 派生表。

## 四、ConfigDB / ConfigDB44 版本证据与混合风险

- `ConfigDB`（439 个 `.db`）：`data/baseline_provenance/ConfigDB_BuildInfo.txt` 原样副本：
  - `Stream=branch_3.8_final`
  - `Changelist=9244589`
  - `PatchVersion=3.8.0`
  - `PublicJsonVersion=9224379`
  - `UniverseEditorVersion=9218471`
  - `MiscVersion=9223870`
  - `FsmVersion=922387` 行尾保留二进制乱码
- `ConfigDB_ConfigVersion.txt`：记录 `PublicJsonVersion=9224379` 等，**末尾含二进制/乱码字节**，副本保留原始字节。
- `ConfigDB44`（178 个 `.db`）：**没有 BuildInfo.txt / ConfigVersion.txt**；本基准**不把 ConfigDB44 认定为已证明的 3.8 LIVE**，凡使用其表的规则一律 E 级（roleinfo、rolelevelconsume、roleexpitem、rolebreach、weapon*、phantom*、iteminfo、gacha*、quest*、drop*、exploreprogress、instancedungeon 等）。
- Tables 实际来源盘点（脚本动态读当前 CSV + manifest）：
  - 2353 CSV：`ConfigDB` 1092、`ConfigDB44` 1082、`lang` 179（ConfigDB lang 171、ConfigDB44 lang 8）。
  - 603 个表目录；1,681,316 行；65 张仅表头；空文件 0；列数不齐/重复表头 0（本轮 CSV 解析）。
  - 非 CSV 200 个，其中 `.bak*` 197 个（196 `.bak-raw` + 1 个 timestamp 备份）；3 个元数据；`_schema_miss.tsv` 183 个表项。
- `netdef.json`：`protoMd5=d41d8cd98f00b204e9800998ecf8427e`（空串 MD5，不能证明协议内容），`configMd5=3828075a9cfef54cc73ee50a42fb4687`；与 ConfigDB `PublicJsonVersion=9224379` 不一致。
- 原包文档冲突：`0_先读我.md` 自称协议来自 `Aki.Protocol.dll`，实际抽取脚本 `proto_extract5.js` 读取 `Protocol.js`；`数据来源与工具索引.md` 写 2052 表、`0_先读我.md` 写 2353 表/617 目录，实际 2353 CSV/603 目录。

## 五、296 组重复表冲突处理

脚本按表 basename 分组，按当前 `src/Config.cs` 规则计算选择（仅用于记录现状，**不视为官服依据**）：

- 优先级：`activitysign` + `db_activity` = **0**（Config.cs `DirOverrides`）；非 lang db = **10**；`lang_*` = **100**；同优先级候选项按目录 ASCII 顺序取第一。
- **296 组全部在 JSON 中有独立记录**（`tablesManifest.collisions`），每组包含：
  - `chosen` / `chosenPath`、`chosenOrigin`、`chosenHash`、`chosenRows`、`chosenSize`、`chosenPriority`
  - 每个 `alternatives[]` 的 `path`、`sourceOrigin`、`hash`、`rows`、`size`、`priority`、`sameContent`
  - `selectionRule`、`selectionBasis`（明确写“当前 C# Config.cs 选择，不是官服规则”）、`requiredEvidence`
  - **`status: "ambiguous"`、`officialChoiceConfirmed: false`（全部 296 组；没有静默判定为已确认）**
- 动态结果：296 组重复；128 组同优先级 db 冲突（当前选择 88 组 ConfigDB、40 组 ConfigDB44）；218 组内容不同；257 组跨来源；**ambiguous = 296**。
- 说明：`Config.cs` 仍会在运行时按自己的规则取第一份；本基准把所有选择标为 ambiguous，要求后续以 3.8 LIVE 官方来源确认。

## 六、基准资源校验范围与关键 hash

- 34 个资源记录（资源、客户端副本、社区副本、版本元数据、本轮日志、自定义配置等），其中 30 个本地文件 hash 校验通过。
- 2353 CSV 全量 SHA-256、size、rows、columns 与 `tablesManifest.files` 一致；路径集合 hash 与冻结 3.8 表清单一致。
- 3919 协议 MsgID 集合 hash 与 `baseline38/msgid_3.8.txt` 一致；`protocol_schema.json` 3919 messages/5265 types；netdef 1324 req/rsp；handler_plan 1324 对与 netdef 一致。
- 官方 index：raw `a661d76affcfa5dd0785cb71532c5a55e717fcd2c9a34a87113264954c4abb6e`；明文 `data/cdn_cache/index_official.plain.json` 6,134 B，`147d4c0ee2901a01d61d1a20d40eb9424c52be88e5e3d1067f30732166e9f15d`；`ModifyTime=1794212845`（2026-11-09T08:27:25Z）；明文无 3.8 版本号/资源清单，等级 E。
- `vendor/tables.tar.gz` 经校验可恢复全部 2353 CSV + 200 非 CSV 文件，成员 hash/size 与 manifest 一致。

完整 2353 文件 hash/行数/来源与 296 冲突明细见 JSON。

## 七、校验脚本

`scripts/verify_official_baseline.py`（严格 schema v2 校验）检查：

1. schema 标示、目标版本 `3.8 LIVE`、A-E 等级定义、provenance 必需字段；
2. 规则必需字段、资源 ID 引用、req/rsp 与 netdef 配对、trace 文件存在与 sha256、主 fileHash 命中 trace；
3. 等级与 `status`/`factType` 一致性：**只有 A 允许 `officialRuntimeBehaviorConfirmed=true`**；
4. 所有资源本地 hash、客户端副本 hash、版本元数据副本、关键资源存在性；
5. ProtocolData 动态 MsgID 集合 hash/数量、schema 数量、netdef/handler_plan 动态配对；
6. Tables 动态 CSV 数量/目录/行数/表头/列数/重复表头，逐个文件 hash/size/rows/columns，来源计数；
7. 重新计算 296 重复表分组、选择路径/优先级/hash/行数、全部 `ambiguous` 标记与冲突记录完整性；
8. `vendor/tables.tar.gz` 成员 hash/size 与 manifest 恢复一致性、`vendor/SHA256SUMS`；
9. 官方 index raw/plain hash、OpenSSL 解密明文一致性、ModifyTime/顶层键；
10. 规则等级/status/ID 列表、数据问题数、集合统计全部与 JSON summary 动态一致；
11. 失败（含关键资源缺失）返回非零退出码。
12. 外部 `../client38`、原包目录、`../baseline38` 缺失时默认只警告（干净克隆可用仓库副本校验）；`--require-external` 时外部文件缺失或 hash 不符直接失败。

## 八、实际执行结果

### 8.1 当前工作区（含外部原始目录）

命令：`python3 scripts/verify_official_baseline.py --require-external`

- 退出码：**0**
- 输出：`[baseline-verify] PASS | rules=37 grades={'B': 12, 'E': 20, 'D': 3, 'C': 2} status={'client_resource_fact_confirmed': 12, 'pending': 23, 'reference_only': 2} | resources=34 hashed=30 | traces=85 external_checked=13 | tables=2353 dirs=603 rows=1681316 collisions=296 ambiguous=296 issues=16 | checks pass=660 fail=0`

### 8.2 干净环境（清空 Tables/dist/data/cert/data/players 后仅用 vendor 归档恢复）

步骤（实际执行于临时目录，无外部 `../client38`、`../baseline38`、原包目录）：
1. 复制仓库工作树（去除 `.git`、`Tables`、`dist`、`data/cert`、`data/players`、`bin`、`obj`）到临时目录；
2. 运行 `./scripts/bootstrap.sh`：退出码 **0**，输出 `Tables=2353 csv, dist linux=ok, dist win=ok, cert=ok`，`vendor/SHA256SUMS` 校验通过；
3. 运行 `python3 scripts/verify_official_baseline.py`（默认，外部目录缺失时使用仓库副本）：退出码 **0**；
   - 输出：`[baseline-verify] PASS | ... resources=34 hashed=30 | traces=85 external_checked=0 | tables=2353 dirs=603 rows=1681316 collisions=296 ambiguous=296 issues=16 | checks pass=644 fail=0`
   - 外部目录缺失只打印 note，不影响关键资源校验；`--require-external` 在当前完整工作区通过（见 8.1）。

### 8.3 其他实际执行

- `node --version`：`v24.19.0`；`python3 --version`：`Python 3.12.3`；`git --version`：`git version 2.43.0`；平台：Linux aarch64 容器。
- `(cd vendor && sha256sum -c SHA256SUMS)`：退出码 **0**，四个归档全部 OK。
- `python3 scripts/feature_audit.py`：退出码 **0**（历史口径：1324 映射、102 dedicated、1222 skeleton；只作旧审计参考）。
- `git diff --cached --check`：退出码 **0**。
- 本轮**未运行 GitHub Actions**（仓库无对应成功运行记录，本报告不声称 CI 通过）。

## 九、尚未解决问题（C001–C016）

1. **C001** Tables 混合 ConfigDB（3.8.0 分支，1092 CSV）与 ConfigDB44（无版本元数据，1082 CSV）及 lang（179）；需 ConfigDB44 BuildInfo/ConfigVersion/原始 hash。
2. **C002** 296 重复表（128 同优先级冲突、218 内容不同、257 跨来源），全部 ambiguous；需官方 DB/表优先级。
3. **C003** launcher index 无 3.8 版本/资源清单；现有 index 源 URL 官方但不证明 3.8 LIVE。
4. **C004** ConfigDB44 无版本元数据。
5. **C005** netdef `protoMd5` 为空串 MD5；版本常量与 ConfigDB PublicJsonVersion 不一致。
6. **C006** 文档称 Aki.Protocol.dll，实际脚本读 Protocol.js；字段真名部分来自社区 zigrika 3.8 BETA。
7. **C007** `ProtocolData/protocol_final.proto` 头部中文注释乱码。
8. **C008** 原包文档 2052/2353 表与 617/603 目录冲突；65 仅表头、183 schema miss、197 备份。
9. **C009** 数值 `commonparam` 表缺失，邮件限额等为自定义。
10. **C010** `vision_recommend_real.json` 源 ConfigDB（非 ConfigDB44）。
11. **C011** `activity_open_times` 以硬编码日期/5000 行上限派生。
12. **C012** netdef protoConfig 1324 位标志语义未证。
13. **C013** 测试证书 `login.pfx/pass.txt` 来源未证。
14. **C014** `baseline38` 是本地快照，无官方签名/manifest。
15. **C015** 官服运行规则（数值/概率/成本/掉落/体力/任务条件）缺 A/B 运行时证据；当前 C# 硬编码/模拟不能当官服证据。
16. **C016 [high] 客户端原始来源链缺口**：原始客户端 APK/pak 与原始备份 zip 不在工作区；客户端资源 manifest、版本号/平台/渠道缺；原包工具无 commit/版本号；原始提取日志未保留（仅本轮 `provenance.log` 与工具/文件 hash）。

## 十、结论

本次已把基准库修到 v2：路径全部相对化（支持显式 root 参数），客户端来源链字段、原始副本 hash、工具脚本 hash/命令/本轮日志、ConfigDB 版本元数据副本、296 组冲突逐项记录（全部 ambiguous）、ConfigDB44 一律 E 级、客户端资源事实与官服运行行为分离（A=0；B=12 仅 client_resource_fact_confirmed），并由严格校验脚本在干净环境和当前完整环境实际通过。**当前“官服运行行为已确认”规则数仍为 0**，所有未获得官方证据的运行规则继续保持待验证。

## 2026-12-20 协议分层说明（与原始 3919 基线区分）

- **原始历史基线（3919 MsgID）**：commit `413e2df` 的原始 `protocolBaseline` 与旧协议快照，保留在 `data/official_baseline_3_8.json` 的 `protocolBaseline`、`data/proto_3_8_1/original_official_baseline_3_8.json` 与 `data/proto_3_8_1/baseline_old_protocol/`。
- **真实 3.8.1 客户端来源（3951 MsgID）**：`NetDefine.js` 的 `messageDefine` 3951 条；`Protocol.js`/`NetDefine.js` 的 SHA-256 与来源哈希记录在 `data/official_baseline_3_8.json` 的 `realClientProtocolSource`、`data/proto_3_8_1/client_protocol_3_8_1.json` 与 `baseline_provenance.json`。
- **当前生成协议（3951 MsgID）**：当前 `ProtocolData/protocol_final.proto`、`.tsv`、`protocol_schema.json`（schema 3951 messages / 5595 types / 13779 fields）；独立验证由 `scripts/proto_gate_3_8_1.py` 对照真实客户端 Manifest 完成，不以 `verify_official_baseline.py` 的自洽检查代替来源验证。
- `verify_official_baseline.py` 已分开检查历史快照、真实客户端来源哈希和当前生成层的自洽性；当前实测 673 checks pass / 0 fail。
