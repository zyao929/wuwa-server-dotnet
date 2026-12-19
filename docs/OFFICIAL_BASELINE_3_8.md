# 鸣潮 3.8 LIVE 官服基准库（资源来源、版本与规则索引）

生成/核验时间：2026-12-19（本轮）；代码基线：`5abdcf1a0b9aa442ae73217911e533b020da07ed`
配套文件：
- `data/official_baseline_3_8.json`：机器可读基准库（37 条规则、22 个资源记录、2353 张表全量 hash/行数/来源、15 项数据冲突）
- `scripts/verify_official_baseline.py`：独立校验脚本
- 原始资源/原始包取证路径见下；本轮**未修改 `src/Services/`**，未修改业务规则。

> 重要边界：本基准是**资源与客户端契约基准**，不是已完成官服运行验证的结论。没有连接真实 3.8 LIVE 客户端、没有官方服抓包；A 级规则目前为 0 条（没有“可重复官服行为/可靠官方执行”证据的规则被强行标成 A）。B 级只表示“版本和来源可核验的 3.8 官方客户端配置/资源事实”，不自动证明运行时服务端执行规则。

## 一、证据等级（统一口径）

| 等级 | 定义 | 本轮使用 |
|---|---|---|
| A | 可重复的 3.8 LIVE 官服行为或可靠官方客户端执行证据 | 0 条规则 |
| B | 经过版本和来源核验的 3.8 LIVE 官方客户端配置或资源数据 | 12 条规则；只证明协议/表/客户端字段事实 |
| C | 上游 Zigrika `lts` 或其他社区逆向源码，仅辅助参考 | 2 条规则；不证明官服 |
| D | 当前 C# 源码、仓库文档和历史测试记录 | 3 条规则；不证明自己正确 |
| E | 推断、来源不明或尚未验证 | 20 条规则 |

本轮 37 条规则：`A=0, B=12, C=2, D=3, E=20`；`status=confirmed`（A/B）12 条，`pending`（C/D/E）25 条。每条规则在 JSON 中包含全部要求字段（system/feature/reqId/rspId/rule/resourceSource/resourceVersion/fileHash/evidenceLevel/confirmed/unconfirmed/furtherVerification/currentImplementationLocation/differenceFromBaseline/trace）。

## 二、必须回答的七个问题

### 1. 每份配置数据来自哪里？
- **ProtocolData/protocol_final.tsv**：原包 `2_协议数据`；原包脚本 `proto_extract5.js`/`merge_final.js` 读取客户端 `Client/Content/Aki/JavaScript/Core/Define/Net/Protocol.js` 与 `messages_usage.tsv`/`fields_final2.tsv` 合并。原包 `0_先读我.md` 称“Aki.Protocol.dll 反编译”，与脚本实际读取 `Protocol.js` 的说法冲突（见 C006）。
- **ProtocolData/protocol_final.proto**：原包 `gen_proto.js` 根据 Protocol.js 字段导出生成（文件头注释可见，但中文注释已出现 UTF-8 替换字符乱码）。
- **ProtocolData/protocol_schema.json**：仓库 `scripts/export_schema.js` 从上述 `.proto`/`.tsv` 生成（3919 messages / 5265 types）。
- **data/netdef.json**：原包 `export_netdef.js` 从客户端 `Core/Define/Net/NetDefine.js` 导出（1324 request / 1324 response / 1192 notify / 111 push；protoVersion=9217816、configVersion=9224282、protoMd5=d41d8cd98f00b204e9800998ecf8427e、configMd5=3828075a9cfef54cc73ee50a42fb4687）。与 `/root/游戏/client38` 对应文件常量一致。
- **data/handler_plan.json**：原包 `gen_handler_plan.py` 由协议字段 TSV + netdef 生成，后经 `regen_plan_netdef.py` 以 netdef 配对修正；1324 对与 netdef 完全一致；字段 TSV 的 `Source=v3` 且历史多次修正，不是官方原始表。
- **Tables/**：原包 `3_配表数据`（与仓库同 hash 列表）；由原包 `4_工具脚本/out_pc/ConfigDB`（439 个 `.db`，BuildInfo `branch_3.8_final` / `PatchVersion=3.8.0` / `Changelist=9244589`）与 `ConfigDB44`（178 个 `.db`，无 BuildInfo/ConfigVersion）经 `decode_all2.py`、`extract_lang_tables.py`、`redecode_raw_tables.py` 解码合并；脚本路径只记录 `sqlite 原生列 + BinData blob`，解码 schema 来自 `tables_schema.tsv`。`ConfigVersion.txt` 末尾含二进制乱码。
- **data/dropunit.json**：原包 `export_dropunit.py` 从 `out_pc/ConfigDB44/db_drop.db`（hash `d3bf321af8e7f9b1b10044b451efe7b038e8bcead2d2b80cf2fd8aff757343f7`）的 `dropunit(Id,BinData)` 按 `<4i` 解出 `[itemId,minN,maxN,flag]`（3229 行）。
- **data/phantom_mainprop_real.json**：原包逆向脚本对原始 sqlite `BinData` 扫描（882 条 itemId→RandGroupId + 32 组 PropGroup）；无原始 db hash/导出日志；当前 C# PhantomService 读取此文件。
- **data/vision_recommend_real.json**：原包 `gen_vision_recommend.js` 从 `ConfigDB/db_VisionRecommend.db`（**不是 ConfigDB44**）生成，`generatedAt=2026-11-17T17:37:30.306Z`；C# 当前没有引用。
- **Tables/_activity_open_times.jsonl**：原包 `scan_open_times.py` 扫描 out_tables CSV 生成，硬编码 `VER=2026-11-12` 换算日期、每表最多 5000 行；派生辅助文件。
- **data/drop_rewards.json**：仓库 `scripts/export_drop_rewards.py` 从 `Tables/db_drop/*` + 原包 ConfigDB44 `db_drop.db` 生成，schema `drop_rewards.audit.v2`；7511 包。
- **data/mail_config.json / mail_templates.json / quest_config.json**：仓库自定义运行配置；`mail_templates` 文本由 multitext 的 `Mail_*` 模板解析；`mail_config` 注释明确 commonparam 缺失，`mailSize/favoriteSize/takeLimit` 等为当前采用值；`quest_config` 的 `provisionTypes:[1]` 是策略选择。
- **data/exchange_costs.json**：可选运营文件，当前工作区不存在；官方 `itemexchangecontent` 只有 6 行内容，成本未从当前表得到；16929 无此文件即关闭。
- **data/feature_audit_3_8.json / docs/FEATURE_AUDIT_3_8.md**：上一轮仓库源码审计产物（D 级）；与本次资源基准不是一回事。
- **data/cdn_cache/index_official.b64**：见下节。
- **vendor/**：`tables.tar.gz` 是仓库 Tables 的压缩副本；`wuwa-linux-arm64.tar.gz` / `wuwa-win-x64.tar.gz` 为发布二进制；`login-cert.tar.gz` 为原包测试证书（`data/cert/login.pfx` + `pass.txt`）；`vendor/SHA256SUMS` 记录归档 hash。`bootstrap.sh` 只校验/恢复仓库归档，不提供官方来源。

### 2. 对应哪个游戏版本、哪个服务器渠道？
- 目标：**鸣潮 3.8 LIVE**；资源来自原包 `鸣潮3.8私服_服务端_2026-11-18`（打包 2026-11-17）和本地 `/root/游戏/client38` 解包客户端 JS；`baseline38/` 是本地冻结的 3.8 清单。
- ConfigDB `BuildInfo.txt`：`Stream=branch_3.8_final`、`Changelist=9244589`、`PatchVersion=3.8.0`、`PublicJsonVersion=9224379`、`UniverseEditorVersion=9218471`、`MiscVersion=9223870`、`FsmVersion=922387` 后接二进制乱码。
- ConfigDB44：无 BuildInfo/ConfigVersion，仅凭原包命名/本地 baseline38 表名单关联 3.8。
- 客户端 `client38`：只有 `Client/Content/Aki/JavaScript`（20,814 文件，127 MB），无原始 APK/pak 哈希、无官方版本 manifest、无渠道标识；`Protocol.js` hash `3356189638b3c531a2ff3b249dc2b07f1fbc0943f4b2ca9674d5bcb0790eed31`，`NetDefine.js` hash `41b6e24268a9917bca8bfae43dea453a4ce3112278024b456a004009f49d15b8`。
- 官方启动器 index 的 CDN URL 是 `prod/client/`、域名 `aki-game.com`（CN official CDN），但不带版本号；**渠道/版本是否对应 3.8 LIVE 仍不能由该 index 单独证明**。

### 3. 是否能证明属于 3.8 LIVE？
- **协议 ID 集合**：`ProtocolData/protocol_final.tsv` 3919 个 MsgID 与 `/root/游戏/baseline38/msgid_3.8.txt` 完全一致（集合 hash `cbbc67...` 对应文件；排序集合 hash 见 JSON）；可与 3.8 本地基线对齐，**但该 baseline 是本地快照，不是官方下载 manifest**。
- **表集合**：Tables 2353 个 CSV 相对路径与 `/root/游戏/baseline38/tables_3.8.txt` 完全一致（raw hash `5f12a487...`），同样只是本地快照。
- **ConfigDB**：BuildInfo 明确 `branch_3.8_final`/3.8.0/CL9244589，可证明来自 3.8 分支构建，但“分支 3.8.0 ≠ LIVE 服渠道/当前线上版本”。
- **ConfigDB44**：版本未证明。
- **client38**：无版本 manifest/原始包 hash；以本地 3.8 命名/ID 匹配为证据，标 B 但保留原始构建证明缺口（C014）。
- **结论**：当前能够证明“3.8 分支/3.8 命名/本地冻结 3.8 清单匹配”，**没有一份带签名/官方版本 manifest 的完整证据链能证明全部资源为 3.8 LIVE 同版本同渠道**；尤其 ConfigDB44 和 index 只能标 E。

### 4. 文件是否完整，有没有缺表、重复表、混合版本？
实际统计（本轮脚本实测）：
- Tables：**2353 CSV，603 个表目录，1,681,316 数据行**；无空文件、无列数不齐、无重复表头；**65 张只有表头无数据行**。
- 非 CSV：**200 个**，其中 **197 个 `.bak` 备份**（196 个 `.csv.bak-raw` + 1 个 `payshopgoods.csv.bak-1794868009704`）与 3 个元数据文件（`_schema_miss.tsv`、`_activity_open_times.jsonl`、`phantom_mainprop_real.json`）。
- `_schema_miss.tsv`：**183 个表项**缺 schema（184 行含表头）；对应 SQLite BinData 解码时用 raw 0..15 字段。
- 重名/冲突：**296 个表 basename 重复**；其中 **128 组同优先级 DB 冲突**、**218 组内容 hash 不同**、**257 组跨来源冲突**；`Config.cs` 默认按目录名 ASCII 排序取第一份，只有 `activitysign` 被覆盖为 `db_activity`（ConfigDB44 21 行），另一份 `db_SevenDaySign`（ConfigDB 27 行）被忽略。128 组同优先级冲突中当前选择 88 组 ConfigDB、40 组 ConfigDB44。
- 混合版本：Tables 来源计数 **ConfigDB 1092 CSV** + **ConfigDB44 1082 CSV** + **lang 179 CSV**（其中 ConfigDB lang 171、ConfigDB44 lang 8）。两套 DB 的目录名完全不重叠；ConfigDB44 无版本文件，因此**是混合来源，不能证明同一 3.8 LIVE 构建**。
- 数值 `commonparam` 表**缺失**：当前只有 `lang_common_param/commonparam.csv`（Id,Content 文本，1 行数据）；邮件限额等只能看 `mail_config.json` 自定义值。
- 原包文档自身冲突：`0_先读我.md` 写 2353 张 CSV/617 目录，`数据来源与工具索引.md` 写 2052 张 CSV；当前实测 2353 CSV/603 目录。
- 具体冲突清单：见 JSON `tablesManifest.collisions`（296 条）与 `dataIssues` C001–C015。

### 5. 是否有文件哈希、原始下载地址、提取工具版本和提取日志？
- **哈希**：本轮已计算并存入 JSON：22 个资源记录 hash；2353 张 CSV 全部 SHA-256/size/rows；ProtocolData、netdef、handler_plan、drop 派生文件、vendor 归档等均有 hash。
- **原始下载地址**：官方 index 有明显 URL；`community_pools_38` 有社区 API URL；协议/配表只有原包本地路径与工具链，无公开下载 URL（来自客户端 APK/DB 解包，原包未保存原始 APK/DB 下载来源/版本 manifest）。`data/vision_recommend_real.json` 的来源在文件内注明 ConfigDB；`Tables` 原始 DB 在原包 `4_工具脚本/out_pc/ConfigDB(44)`（仓库之外）。
- **提取工具版本**：工具脚本存在（`proto_extract5.js`、`merge_final.js`、`gen_proto.js`、`export_netdef.js`、`gen_handler_plan.py`、`decode_all2.py`、`extract_lang_tables.py`、`export_dropunit.py` 等），但**没有版本号/commit 记录**（原包路径硬编码 `C:\Users\Administrator\...`）。
- **提取日志**：原包没有独立提取日志/输入输出 hash 日志；只有脚本、少量说明文档、注释。`export_schema.js`/`export_drop_rewards.py` 为仓库内生成脚本，但输出版本/时间戳不完整。`drop_rewards.json` 有 schema/summary/diagnostics；`vision_recommend_real.json` 有 generatedAt；其余多无。

### 6. 协议定义来自官方客户端、逆向结果，还是其他项目？
- 消息 ID/字段结构来自**官方客户端 JS** `Core/Define/Net/Protocol.js` 与 `NetDefine.js`（原包提取脚本直接读取该文件）；`protocol_final.tsv` 3919 条与本地 3.8 baseline 完全一致。
- 字段“真名”辅助来自社区 **zigrika** `pb.zig`/`field_name_mapping.tsv`（1761 条映射；文档称 3.8 BETA）——属于 C 级辅助，不能当作官服证据；`baseline38/msgid_realname_3.8.tsv` 仅 794 条真名，且是本地快照。
- `protocol_schema.json` 是仓库对上述 proto/tsv 的再导出；`handler_plan.json` 是本地逆向生成的字段计划（`Source=v3`，rep 标记有修正历史）。
- 原包 `0_先读我.md` 曾称协议来自 `Aki.Protocol.dll` 反编译，与实际脚本读取 `Protocol.js` 冲突，已列为 C006。
- 未使用 4.0 BETA 数据；Zigrika `lts` 版本未固定 commit，只有原包 `pb.zig` 副本（C 级）。

### 7. 哪些资源只是社区整理，不能作为官方行为证据？
- `community_pools_38.json`（196 个社区 API 历史池；3.8 当期 6 个为社区 API，不含下半期）
- `field_name_mapping.tsv`（1761 条 zigrika 3.8 BETA 真名对齐）
- `proto_community/pb.zig`（社区 zigrika 逆向源码，无版本）
- `phantom_mainprop_real.json`（逆向扫描产物，882 条映射，本身不是官方表）
- `data/dropunit.json`（按推断 `<4i` 解 BinData；flag 语义未证）
- `data/drop_rewards.json`（由表/raw DB 派生的审计，并非官方奖励规则表）
- `data/vision_recommend_real.json`（源 ConfigDB old、含 generatedAt，版本混用）
- `Tables/_activity_open_times.jsonl`（假定 2026-11-12 + 5000 行上限的派生）
- `data/mail_config.json`、`quest_config.json`、`mail_templates.json`（仓库自定义；模板文本来自 multitext）
- `data/handler_plan.json`、`feature_audit_3_8.json` 及历史测试/文档（D 级）
- 原包 `protocol_community` 的卡池/字段数据（C 级，不等于官服）。

## 三、官方启动器资源索引核对

- 文件：`data/cdn_cache/index_official.b64`（8,192 B）。
- SHA-256：`a661d76affcfa5dd0785cb71532c5a55e717fcd2c9a34a87113264954c4abb6e`（与原始包 `1_服务端代码/data/cdn_cache/index_official.b64` 相同）。
- 来源：原包 `1_服务端代码/src/tools/build_index.js`：`OFFICIAL_URL = https://aki-config-aliyun.aki-game.com/kbPMKpDKmsKhEOtqa6C87q4MzxVaWQmc/index.json`；AES-256-CBC/base64（key/iv 来自客户端 `libUE4.so` 偏移的注释记录）。
- 解密：8,192 B base64 → 6,144 B 密文 → **6,134 B JSON**（OpenSSL 解密验证）；明文 SHA-256 `147d4c0ee2901a01d61d1a20d40eb9424c52be88e5e3d1067f30732166e9f15d`。
- 内容：顶层 `default`、`p1`、`ModifyTime`；default 含 `CdnUrl`（三个官方 `aki-game.com/prod/client/` 域名）、`LoginServers`、`UdpPort`、`ResUri`/`MixUri`、`GachaUrl` 等；`ModifyTime=1794212845` = **2026-11-09T08:27:25Z**。
- 版本结论：索引正文**没有 3.8 版本号、资源版本清单、客户端构建号或渠道字段**；只能证明来源为官方 CN prod CDN 的启动器索引，**不能单独证明是 3.8 LIVE**，标记 E（C003）。当前 `data/cdn_cache/index_official.b64` 不是完整资源清单（不含表/协议哈希）。

## 四、协议与配置资源版本清单（关键 hash）

| 资源 | 数量/版本事实 | SHA-256 |
|---|---|---|
| `ProtocolData/protocol_final.tsv` | 3919 MsgID；与 baseline38 3.8 ID 集合一致 | `1167efd25c1e12723327051e26ad7735aa67c71e0b801fba4ff18ca523bee5d6` |
| `ProtocolData/protocol_final.proto` | 由 Protocol.js 字段生成；头部中文注释乱码 | `4abe1aec5426799764aaa50d3c3c2436ed3693551cf47862efa7099d76c91ce1` |
| `ProtocolData/protocol_schema.json` | 3919 messages / 5265 types | `2f9b318e1f0ba5b1ae86b2011915c17613df98f1e1312c7d2547c546efc788bb` |
| `data/netdef.json` | 1324 req/1324 rsp/1192 notify/111 push；protoVersion 9217816/configVersion 9224282 | `edcff96ead53329aae3bf23874243289cfe97ed4622b6426422fe5957e3ff744` |
| `data/handler_plan.json` | 1324 对；与 netdef 配对一致；28 个 rspFields 空、234 个 reqFields 空 | `5281f2728c71fcad7b3b5b07d0a0525ccb2e9f69f639027999de3ca9eb28a5ec` |
| `data/cdn_cache/index_official.b64` | 8192 B；明文 6134 B；ModifyTime 2026-11-09 | `a661d76a...`（明文 `147d4c0e...`） |
| `data/drop_rewards.json` | 7511 packages; fixed_preview 6192; empty 1319 | `432d3e688c8afef9b3887d61b381a7a40015ccc649866d866421b7f23ddbcf0e` |
| `data/phantom_mainprop_real.json` | 882 itemToGroup + 32 groupProps | `757a3c6aa64267b7cb01174caac64ce961b4c51feac2f516a5ea55cfcd2fd964` |
| `data/vision_recommend_real.json` | 源 ConfigDB（非 ConfigDB44），generatedAt 2026-11-17 | `e41a5f8122c9c7854c6e5b42a503ed4b1e29f7f9389f27ec201d1a4abcc74e00` |
| `/root/游戏/baseline38/msgid_3.8.txt` | 3919 IDs | `cbbc67c88220c5e344b1f10a0062668342fe97ea15c5bed0476725d6dd4fe85a` |
| `/root/游戏/baseline38/tables_3.8.txt` | 2353 表名 | `5f12a4873678b58dd08de85a1cec8bdd3d6afaf7a99878b112fc6ca6ef24296a` |
| `client38/.../Protocol.js` | 4,357,074 B；Client JS | `3356189638b3c531a2ff3b249dc2b07f1fbc0943f4b2ca9674d5bcb0790eed31` |
| `client38/.../NetDefine.js` | 125,649 B；协议/配置版本常量 | `41b6e24268a9917bca8bfae43dea453a4ce3112278024b456a004009f49d15b8` |

**Tables 全量 2353 文件 hash/size/rows 与 296 条冲突详情见 JSON `tablesManifest`**；关键表行数：
- roleinfo 161；baseproperty 3028；rolepropertygrowth 96；rolelevelconsume 300；roleexpitem 4；rolebreach 490
- weaponconf 125；weaponlevel 450；weaponexpitem 4；weaponbreach 1054；weaponreson 660；weaponskin 9
- phantomitem 882；phantomlevel 74；phantomexpitem 4；phantommainproperty 96；phantomsubproperty 19；phantomquality 4；phantomcustomizeitem 531；calabashdevelopreward 249
- iteminfo 2333；itemexchangecontent 6；shopfixed 566
- gachaviewinfo 274；gachapool 274
- questdata 1930；questnodedata 27157
- droppackage 7511；dropplan 5（仅 Id）；dropgroup 13348；dropshowplan 11；dropunit CSV 仅 Id（3229 raw 行由 dropunit.json 解出）
- instancedungeon 2065；exploreprogress 373；mail 100；mailcommontext 29；activitysign db_activity 21 / db_SevenDaySign 27。

## 五、已确认规则清单（B 级，12 条；status=confirmed）

| ID | 系统 | 功能 | 证据 | 当前实现差异 |
|---|---|---|---|---|
| R001 | protocol | 3919 消息 ID 目录 | 官方客户端 Protocol.js + 本地 3.8 baseline38 集合完全一致 | C# 动态编解码；未验证官服字段语义 |
| R002 | protocol | 字段/类型 schema | Protocol.js 导出；3919 messages/5265 types | 只保证结构；proto 注释乱码；字段语义未证 |
| R003 | protocol | 1324 请求/响应配对 | NetDefine.js 常量与 netdef.json 一致；handler_plan 配对一致 | protoMd5 为空串 MD5；配对只覆盖声明请求 |
| R004 | login | 111/112 握手字段 | 客户端 SetEnType(2,111/112) 与协议 schema | C# 随机 32B key/Z4n、h5n=2 的实际行为无抓包证明 |
| R005 | protocol | 客户端 Seq 规则 | 客户端 OX() 首帧 1、Int32Max→1、KCP 有序 | C# 自设 64 帧窗口/1,000,000 跳变上限，待官服验证 |
| R006 | protocol | 客户端 CRC 开关 | Net.js DisableCrc/错误 -4、空 payload CRC=0 | C# 逐帧 CRC 模式为推断实现；非官方服务端证明 |
| R009 | role | baseproperty/rolepropertygrowth 配置 | ConfigDB BuildInfo 3.8.0 分支 + 表行/列/hash | C# 只做 base*growth 子集；完整属性聚合未证 |
| R014 | shop | shopfixed 配置 | ConfigDB 3.8.0 分支；566 行/16 列 | C# UTC 重置/月卡只读/Save 忽略，不能算官服 |
| R015 | inventory | itemexchangecontent 配置 | ConfigDB 3.8.0；6 行，无成本字段 | C# 16929 依赖自定义 exchange_costs.json |
| R019 | quest | DropPackage 客户端字段 | 客户端 DropPackage.js 字段@4/6/8/10/12、DicIntInt 缺省 0 | C# 把 DropPreview 当固定奖励；分组链未证 |
| R020 | mail | mail/mailcommontext 配置 | ConfigDB 3.8.0；100/29 行 | 限额不来自 commonparam；Save/原子性未证 |
| R021 | mail | 邮件错误码/状态字段 | 官方 Protocol.js/MailInstance.js；400004..400018 等 | C# 使用这些错误码，但触发条件未实机对照 |

> B 级规则也只确认“资源/客户端字段事实”；不等于 C# 业务实现符合官服。12 条规则均含 `unconfirmed`/`furtherVerification`。

## 六、待验证规则清单（25 条；status=pending）

| ID | 级 | 系统 | 功能 | 主要未确认点 |
|---|---|---|---|---|
| R007 | E | login | HTTP /api/login | 官方账号票据/认证链未知；默认信任 userId |
| R008 | E | role | roleinfo | 来自 ConfigDB44，无版本元数据 |
| R010 | E | role | rolelevelconsume/roleexpitem/rolebreach | ConfigDB44 版本未证；成长公式待验证 |
| R011 | E | weapon | 武器配置表组 | ConfigDB44 版本未证；消耗顺序/突破语义待验证 |
| R012 | E | phantom | 声骸配置表组 | ConfigDB44 版本未证；词条权重/稀有度规则缺 |
| R013 | E | inventory | iteminfo | ConfigDB44 未证；物品效果执行器未证 |
| R016 | E | gacha | gacha 配置表 | 版本未证；概率/保底/UP/四星规则未确认 |
| R017 | E | quest | questdata/questnodedata | 版本未证；节点精确语义/条件执行待验证 |
| R018 | E | quest | DropPackage/DropGroup/DropUnit 配置 | 版本未证；DropPlan 仅 Id；分组解析未确认 |
| R022 | D | mail | 邮件限额自定义 | mail_config=1000/100/100 无官方值证据 |
| R023 | E | activity | activitysign 重复表 | 21 行 vs 27 行，官方应选哪份未证 |
| R024 | E | world | exploreprogress | 版本未证；探索率公式/事件未确认 |
| R025 | E | dungeon | instancedungeon | 版本未证；副本奖励/解锁/体力规则缺 |
| R026 | E | drop | 掉落固定预览与候选统计 | 版本未证；cycles=57、group 未解析 101、unit 未解析 361 |
| R027 | E | drop | DropUnit raw BinData | `<4i` 结构/flag 语义未由官方 schema 证明 |
| R028 | E | vision | 声骸推荐数据版本风险 | 源 ConfigDB 非 ConfigDB44；无原始 db hash/日志 |
| R029 | E | config | ConfigDB 新旧集合混合 | ConfigDB44 版本未知；两集合目录不重叠 |
| R030 | E | config | 配置表重复/冲突选择 | 296 重名/128 同优先级冲突；ASCII 选择无官方依据 |
| R031 | E | config | 配置表完整性统计 | 65 仅表头/183 schema miss/197 备份；空表语义未证 |
| R032 | E | config | commonparam 数值表缺失 | 只有 lang 文本表；邮件等数值无官方来源 |
| R033 | E | activity | activity_open_times 派生表 | 硬编码 2026-11-12 + 5000 行截断 |
| R034 | D | protocol | 协议/表本地冻结校验 | baseline38 为本地快照，无官方签名/日志 |
| R035 | D | vendor | vendor 归档/测试证书 | 归档/测试证书不是官方证据 |
| R036 | C | protocol | 社区字段真名/卡池辅助 | zigrika 3.8 BETA/社区 API，不是官服 |
| R037 | C | upstream | Zigrika lts 参考基线 | 无 lts commit/版本记录；仅 C 级参考 |

## 七、数据版本不明、来源不明与冲突清单（15 项）

| ID | 级别 | 类型 | 内容/需要的证据 |
|---|---|---|---|
| C001 | high | mixed-version-table-set | Tables 由 ConfigDB（1092 CSV，BuildInfo 3.8.0）与 ConfigDB44（1082 CSV，无 BuildInfo）及 lang（179）合并；需 ConfigDB44 版本文件/原始 hash |
| C002 | high | duplicate-table-selection | 296 重名/128 同优先级冲突/218 不同内容/257 跨来源；需逐表官方 DB 来源与选择依据 |
| C003 | high | launcher-index-version-unknown | index_official.b64 来源官方 CDN，但正文无 3.8 版本/资源清单；需 HTTP/版本映射 |
| C004 | high | configdb44-no-version-metadata | ConfigDB44 178 DB 无 BuildInfo/ConfigVersion；需原始版本/渠道证明 |
| C005 | medium | netdef-metadata-anomaly | protoMd5 是空字符串 MD5；版本常量与 ConfigDB PublicJsonVersion 不一致；需官方 PROTO_MD5 语义 |
| C006 | medium | protocol-provenance-conflict | 文档称 Aki.Protocol.dll，脚本读取 Protocol.js；字段真名部分来自社区 zigrika 3.8 BETA；需原始输入/工具日志 |
| C007 | medium | protocol-proto-comments-mojibake | protocol_final.proto 头部注释 UTF-8 乱码；需重新导出 |
| C008 | medium | table-completeness-conflict | 文档称 2052/2353 表、617 目录；实际 2353 CSV/603 目录/1,681,316 行，65 仅表头、183 schema miss、197 备份 |
| C009 | medium | commonparam-missing | 仅 lang_common_param/commonparam.csv（文本，1 行）；需原始数值表 |
| C010 | medium | mixed-version-derived-vision | vision_recommend_real.json 源 ConfigDB 而非 ConfigDB44；需版本关系/重新导出 |
| C011 | medium | derived-activity-times-assumption | activity_open_times 假定 2026-11-12 + 5000 行截断；需官方日期/完整扫描 |
| C012 | low | netdef-protoConfig-extra | protoConfig 位语义无官方文档；需常量语义确认 |
| C013 | low | vendor-cert-test-only | 测试证书来源/用途需记录 |
| C014 | low | protocol-baseline-missing-official-manifest | baseline38 无官方签名/APK hash/解包日志 |
| C015 | high | runtime-rules-unknown | 官服数值/概率/成本/掉落/体力/任务执行规则缺 A/B 证据；需真实 3.8 LIVE 客户端/抓包 |

## 八、规则处理建议（不做业务代码修改）

- **只能作为已确认资源事实（B）**：ProtocolData/NetDefine 协议目录与配对、客户端 111/112/Seq/CRC 客户端契约、DropPackage 客户端字段、ConfigDB 3.8.0 分支的 baseproperty/rolepropertygrowth/shopfixed/itemexchangecontent/mail 表、客户端邮件错误码/状态字段。C# 实现是否一致仍按各规则 `differenceFromBaseline` 与未确认项判断。
- **待官方证据（E/C/D）**：ConfigDB44 的所有表（roleinfo/level/weapon/phantom/item/gacha/quest/drop/dungeon/exploreprogress 等）、掉落链、数值公式、自选配置、community/zigrika 辅助数据。
- **停止把以下当作官服证据**：`feature_audit_3_8.json` 的历史分类、C# 测试通过、C# 硬编码率/池/成本、`mail_config` 限额、`quest_config`、`drop_rewards` 候选链、`vision_recommend_real`、`activity_open_times`、`phantom_mainprop_real` 的导出结构，以及社区卡池/字段映射。本轮仅建立基准，未修改业务实现。

## 九、本轮实际执行命令与结果

环境：Linux arm64 容器；当前 HEAD `5abdcf1...`；生成基准时使用 `/tmp/build_baseline.py`（基于当前仓库/原包文件计算 hash，未作为业务代码提交）。

| 命令 | 退出码 | 结果 |
|---|---:|---|
| `python3 scripts/verify_official_baseline.py` | 0 | PASS：37 规则（B12/C2/D3/E20，confirmed 12/pending 25）；22 个资源 hash；85 条 trace；2353 CSV/1,681,316 行全部 hash/row 核对；296 冲突；15 数据问题；官方 index 解密明文 6,134 B/hash 校验 |
| `python3 scripts/feature_audit.py` | 0 | 上一轮审计口径复核：102 dedicated / 1222 skeleton；A/B/C/D/E = 0/33/51/18/0（仅历史一致率审计，不能当资源版本证明） |
| `sha256sum`/OpenSSL 解密 | 0 | index 8192B base64 → 6134B JSON；ModifyTime 1794212845 |
| `vendor/sha256sum -c SHA256SUMS`（脚本可复跑） | 0 | vendor 归档 hash 校验通过 |

**运行性质**：以上为本轮实际文件/资源审计与独立校验；没有运行 3.8 LIVE 客户端/官方服抓包，因此“规则是否被真实官服运行时证明”的 A 级仍为 0。

## 十、本轮交付与停止点

- 基准文档：`docs/OFFICIAL_BASELINE_3_8.md`（本文件）
- 基准数据库：`data/official_baseline_3_8.json`
- 校验脚本：`scripts/verify_official_baseline.py`
- 本轮不修改 `src/Services/`、不调整业务分类标签、不补充未知数值、不删除既有数据。
