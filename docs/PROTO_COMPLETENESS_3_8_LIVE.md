# 3.8 LIVE Proto 全量性 Gate 强化与独立交叉验证报告

- 仓库：`zyao929/wuwa-server-dotnet`
- PR：#3 `https://github.com/zyao929/wuwa-server-dotnet/pull/3`
- 分支：`fix/proto-3.8-live-completeness`
- 本轮基线：PR #3 已有提交 `8df063dea88aafa70d65e30a039df70e9422157a`；`main` 保持 `413e2df137677ab26b96f22f197a65d85777a3a5`。
- 目标版本：鸣潮 3.8 LIVE；4.0 BETA (`master` `ba15a941...`) 只用于排除说明。
- 本轮未重新提取/重建协议文件；只修复 Gate、修复 schema 一处重复别名冲突、增加验证/证据/日志；业务 C# 代码未修改。

## 1. 修复后 Gate 的覆盖规模

之前 Gate 只遍历 3951 个 MsgID 映射类型和 7401 个字段；本轮改为遍历真实客户端 Manifest 全部 **5595 个消息类型 / 13779 个字段**。

| 指标 | 实测 |
|---|---:|
| Manifest 消息类型 | **5595** |
| Manifest 字段 | **13779** |
| MsgID 映射类型 / 字段 | 3951 / 7401 |
| 辅助/嵌套类型 / 字段 | 1644 / 6378 |
| schema 对照类型 / 字段 | **5595 / 13779** |
| protocol_final.proto message / field | **5595 / 13779** |
| 真实字段名核对 | 13779（schema `originalName`；proto 使用 `$ -> _D` 标识符） |
| 字段号 / 类型 / repeated / map / keyType / valueType | 13779 全部逐字段核对；0 差异 |
| 嵌套消息引用 | proto/schema 解析并检查全部非标量引用；0 未解析 |
| 重复字段编号 / 名称 | schema、proto 均检查；0 重复 |
| 缺失 / 多余类型、字段 | 0 |
| 枚举 | Manifest 321 / 7293；proto 321 / 7293；schema.enums 0；名称与值逐项核对 0 差异 |
| unresolved | **0** |
| 真实空类型 / 未解释占位 | 305 / 0 |
| namespaced MsgID | 44 / 44 保留真实名称 |
| Gate 结果 | **passed=true，issueCount=0** |

证明文件：`data/proto_3_8_1/type_field_comparison.json`（全部 5595 个类型、13779 个字段的 client/schema/proto 对照明细；`summary.matchedTypes=5595, matchedFields=13779`）。

### 本轮发现并修复的 schema 问题

旧 schema 的 25 个兼容别名中有 1 个在当前类型内重名：
- `CombatMessage.aZn` field 1：旧别名 `Q4n` ↔ 真实客户端字段 `XLs`；
- 同类型真实 field 6 名也为 `Q4n`；
- 修复：field 6 保留实际名 `Q4n`，field 1 改为真实客户端名 `XLs`；schema 当前重复字段名 = 0；
- 目前 25 个旧别名中 **24 个保留、1 个已解释并消解**；完整审计见 `data/proto_3_8_1/handler_compat_audit.json`。

## 2. protocol_final.proto 完整解析与对照

Gate 新增 proto3 递归解析器，实际解析并检查：
- 全部 5595 个 message 声明、13779 个字段；
- 字段编号、字段名、类型、repeated、map<key,value>、嵌套类型引用；
- schema/proto 中重复字段编号/名称；
- 全部 321 个 enum 名称、7293 个值名和数值；
- 额外独立运行 `protobufjs parse + resolveAll`（exit 0）。

结果：proto 与 Manifest 字段数、字段号、类型、集合结构、嵌套引用均为 0 差异；不存在多余/缺失消息或字段；没有枚举名称或数值错配。

## 3. 提取器 decode/encode 独立交叉验证

新增独立第二路径：`scripts/proto_decode_crosscheck_3_8_1.js`
- 直接解析真实客户端 `Protocol.js` 全部 5595 个消息类的 `decode()` 外层分支（switch `i>>>3` 与 `i>>>3==`，支持科学计数 tag、map 内层 switch、packed repeated）；
- 提取 decode wire tag、字段名、wire type，与 encode Manifest 逐消息比较；
- 输出 `data/proto_3_8_1/decode_crosscheck.json`（含所有 5595 个类型明细）。

实测结果：
- 消息类型比较：5595 / 5595；
- encode 字段：13779；decode 字段：13779；
- encode-only：0；decode-only：0；
- 字段名不一致：0；wire type 不一致：0；decode 重复字段号：0；decode unresolved：0；
- 退出码 0，`passed=true`。

## 4. Enum 完整性报告

文件：`data/proto_3_8_1/enum_completeness.json`

- Manifest：321 个 enum、7293 个值；全部保留；
- proto：321 个 enum、7293 个值；名称映射与全部值/数值一致；
- 名称冲突：
  - enum 名与 message 名冲突 1 个，生成 proto 时加 `E_` 前缀解决，映射保存在报告中；
  - 枚举值名在多个 enum 间重复的原始标识符 99 个，生成 proto 时按稳定规则加前缀去重，原始名→proto 名→数值全量映射保存；
  - 单个 enum 内重复数值：0；
- 当前 13779 个字段中，`0` 个字段的真实客户端类型匹配任何 enum 名；`Protocol.js` 的字段 encode/decode reader 显示为标量/消息 writer；
- `schema.enums` 保持 0；没有擅自为普通整数建立 enum 语义关系。证据与判断写在 `enum_completeness.json` 的 `noFieldEnumEvidence`。

## 5. 六项故障注入测试

脚本：`scripts/proto_gate_fault_injection_3_8_1.py`
报告：`data/proto_3_8_1/fault_injection_report.json`
测试均在临时目录复制正式协议文件后注入，未污染正式文件；seed `20261220`。

| 测试 | 注入内容 | 期望 Gate 失败并报告 | 实际退出码 | 失败 checks |
|---|---|---|---:|---|
| delete_auxiliary_type_field | 删除辅助类型字段 | schemaAllTypes | 1 | schemaAllTypes |
| modify_auxiliary_type_field_number | 修改辅助类型字段编号 | schemaAllTypes | 1 | schemaAllTypes |
| modify_auxiliary_type_field_type | 修改辅助类型字段类型 | schemaAllTypes | 1 | schemaAllTypes |
| modify_proto_field_number | 修改 .proto 字段编号 | protoDeclarationAndFields | 1 | protoDeclarationAndFields |
| delete_proto_enum_value | 删除 .proto enum 值 | enums | 1 | enums |
| delete_msgid_mapping | 删除 schema 的 MsgID 映射 | coverage | 1 | coverage、msgIdTypeMapping |

结果：**6/6 matchedExpected=true，脚本 exit 0**。每条失败记录包含具体类型、字段号、字段名、期望值与实际值/原因。

## 6. 基线三层区分与可复现性

文件：`data/proto_3_8_1/baseline_provenance.json`

| 层 | 内容 | 证据 |
|---|---|---|
| 原始 3919 历史基线 | commit `413e2df` 的原始 3919 MsgID、5265 schema types、12711 schema fields、原始协议 hash | 完整快照 `data/proto_3_8_1/original_official_baseline_3_8.json`；旧协议快照 `data/proto_3_8_1/baseline_old_protocol/` |
| 真实 3.8.1 客户端来源 | `NetDefine.js` messageDefine **3951**，`Protocol.js`/`NetDefine.js` SHA-256 与客户端提取器版本 | 真实 APK 提取文件；hash 见 provenance/input manifest |
| 当前生成的 3951 协议 | 3951 MsgID、schema 3951 messages / 5595 types / 13779 fields、proto 5595/13779、321 enums | 当前 `ProtocolData/`，由 `client_protocol_3_8_1.json` 派生 |

- `data/official_baseline_3_8.json` 当前保留原始 `protocolBaseline`（3919）并新增 `original`/`realClientProtocolSource`/`currentGeneratedProtocol`/`differences` 区分；`verify_official_baseline.py` 已改为分别核对历史快照、真实客户端来源、当前生成层的自洽性。
- 本轮实际运行 `python3 scripts/verify_official_baseline.py`：**exit 0，checks pass=673 fail=0**（之前 659 项检查，新增分层校验后为 673 项）。
- 旧协议 Gate 负向测试不再依赖 `/tmp`：协议旧快照在仓库内 `data/proto_3_8_1/baseline_old_protocol/`，命令：

```bash
python3 scripts/proto_gate_3_8_1.py \
  --protocol-dir data/proto_3_8_1/baseline_old_protocol \
  --out data/proto_3_8_1/gate_report_baseline.json \
  --enum-report /tmp/baseline_enum_completeness.json \
  --types-report /tmp/baseline_types.json --no-hash-check
```

实测：**exit 1，5094 个定位 issue**（旧 3919/5400 协议相对当前 5595/13779 Manifest 的覆盖、字段、proto、enum、namespaced、placeholder 等差异）；报告已保存 `gate_report_baseline.json`。

## 7. Handler 兼容性审计

脚本：`scripts/proto_handler_alias_audit_3_8_1.py`
报告：`data/proto_3_8_1/handler_compat_audit.json`

- 25 个旧兼容字段别名全部审计：原字段名、真实客户端字段名、当前 schema 名、MsgID、字段号、冲突、C# `src/` 字符串字面量使用位置。
- 结果：**24 retained、1 dropped/resolved**；
- 3 个旧名在 C# handler 中有使用：
  - `Q4n`：222 处；其中 `CombatMessage.aZn` field 1 的旧别名因与真实 field 6 `Q4n` 冲突，已改为 `XLs`；旧 `Q4n` 的 222 处为跨类型共享字面量；
  - `Q6n`：39 处；当前 schema 保留 `Q6n`（真实客户端 `$Ps`，fts field 14）；
  - `_D_Rs`：1 处；当前 schema 保留 `_D_Rs`（真实客户端 `$Rs`，Kus field 11）。
- 当前 schema 重复字段名冲突：0；没有其他别名冲突。

## 8. 服务端回归实测

为强制使用当前 ProtocolData schema 和源码构建的 `bin/Release/net9.0/wuwa-server.dll`，运行时临时移开了旧 `dist/linux-arm64/wuwa-server`。所有服务端日志均记录 `[boot] proto 3951 messages / config 2054 tables`。

| 回归 | 退出码 | 通过 / 失败 | 日志 |
|---|---:|---|---|
| security | **1** | **33 / 1** | `regression_logs/security_regression.log` |
| encryption | 0 | 5 / 0 | `regression_logs/encryption_regression.log` |
| login HMAC | 0 | 8 / 0 | `regression_logs/login_hmac_regression.log` |
| E2E stress | 0 | 13 / 0（7+6） | `regression_logs/e2e_stress.log` |
| mail | 0 | 32 / 0（30+2） | `regression_logs/mail_regression.log` |
| quest | 0 | 23 / 0（17+6） | `regression_logs/quest_regression.log` |
| quest save failure | 0 | 27 / 0 | `regression_logs/quest_save_failure_regression.log` |
| drop rewards | 0 | 40 / 0 | `regression_logs/test_drop_rewards.log` |

汇总：**8 项测试，7 项 exit 0，1 项 exit 1；181 通过 / 1 失败**。完整日志位于 `data/proto_3_8_1/regression_logs/`，汇总 JSON 为 `data/proto_3_8_1/regression_results.json`。

### security 唯一失败的根因（真实失败，未隐藏）

- 用例：`22643 返回真实场景 id (8)`，实际 `vjn=0`。
- 真实 3.8.1 客户端 `NetDefine.js` 的 response MsgID **17440 → `proto.IC_`**，而 `IC_` 在 `Protocol.js` 中是空消息；旧 schema 因历史大小写/解析原因把 17440 映射为 `iC_` 并带 5 个字段。
- 本轮 Gate 按真实客户端映射 `.Aki.Protocol.IC_`，所以 handler 22643 返回的 `vjn` 等字段被实际客户端空类型忽略；旧 `security_check.js` 仍期望旧映射的 `vjn=8`，导致该断言失败。
- 该失败属于真实协议纠正后暴露的旧测试契约差异，已记录；本轮未修改业务代码，也未改测试来掩盖失败。

## 9. 实际命令与退出码（本轮）

```bash
# 真实客户端解码独立交叉验证
node scripts/proto_decode_crosscheck_3_8_1.js --protocol-js <3.8.1 APK .../Protocol.js> \
  --manifest data/proto_3_8_1/client_protocol_3_8_1.json --out data/proto_3_8_1/decode_crosscheck.json
# exit 0; 5595 types / 13779 encode / 13779 decode / 0 mismatch / 0 unresolved

# 强化 Gate
python3 scripts/proto_gate_3_8_1.py --out data/proto_3_8_1/gate_report.json
# exit 0; passed=true; issueCount=0; 5595 schema types / 13779 schema fields / 5595 proto / 13779 proto fields

# 旧协议基线负向（仓库内快照）
python3 scripts/proto_gate_3_8_1.py --protocol-dir data/proto_3_8_1/baseline_old_protocol \
  --out data/proto_3_8_1/gate_report_baseline.json --enum-report /tmp/baseline_enum_completeness.json \
  --types-report /tmp/baseline_types.json --no-hash-check
# exit 1; 5094 located issues

# 六项故障注入
python3 scripts/proto_gate_fault_injection_3_8_1.py --out data/proto_3_8_1/fault_injection_report.json
# exit 0; 6/6 matched

# 基线分层校验
python3 scripts/verify_official_baseline.py
# exit 0; PASS; checks pass=673 fail=0

# C# 构建/自测（当前 schema）
DOTNET_gcServer=0 DOTNET_GCHeapHardLimit=0x40000000 /root/.dotnet/dotnet build -c Release
# exit 0; 9 warnings / 0 errors
WUWA_SELFTEST_SEQ=1 .../wuwa-server.dll  # exit 0; 23/23
WUWA_SELFTEST_WIRE=1 .../wuwa-server.dll # exit 0; 4/4

# 八项服务端回归（dist 临时移开，使用 bin/Release + 新 schema）
# 结果见上表；security exit 1 (33/1)，其余 7 项 exit 0
```

## 10. 交付物

- 强化 Gate：`scripts/proto_gate_3_8_1.py`
- 全部类型/字段对照：`data/proto_3_8_1/type_field_comparison.json`（5595 类型 / 13779 字段）
- 13779 字段覆盖摘要：`data/proto_3_8_1/gate_report.json`
- decode/encode 交叉验证：`scripts/proto_decode_crosscheck_3_8_1.js`、`data/proto_3_8_1/decode_crosscheck.json`
- proto 与 Manifest 对照：`data/proto_3_8_1/gate_report.json` 的 `checks.protoDeclarationAndFields` + `type_field_comparison.json`
- Enum 完整性：`data/proto_3_8_1/enum_completeness.json`、`enum_analysis.json`
- 六项故障注入：`scripts/proto_gate_fault_injection_3_8_1.py`、`data/proto_3_8_1/fault_injection_report.json`
- 基线来源与差异：`data/proto_3_8_1/baseline_provenance.json`、`original_official_baseline_3_8.json`、`baseline_old_protocol/`、`gate_report_baseline.json`
- Handler 兼容性：`scripts/proto_handler_alias_audit_3_8_1.py`、`data/proto_3_8_1/handler_compat_audit.json`
- 服务端回归：`data/proto_3_8_1/regression_results.json`、`data/proto_3_8_1/regression_logs/`
- 输入来源/哈希/命令：`data/proto_3_8_1/input_manifest.json`、`client_protocol_3_8_1.json`、`run.log`
- 协议文件：`ProtocolData/protocol_final.proto`、`protocol_final.tsv`、`protocol_schema.json`
- 基线校验器：`scripts/verify_official_baseline.py`、`data/official_baseline_3_8.json`

## 11. 尚未解决 / 待验证

1. `security_regression.py` 1 项旧断言 `22643 返回真实场景 id (8)` 与真实 3.8.1 的 17440=`IC_` 空消息不一致；需要下一轮决定更新测试断言或调整 handler 响应契约，本轮保持真实失败记录。
2. 321 个 enum 仍无任何字段显式引用证据；schema.enums 保持 0，不把标量字段强行标成 enum 语义。
3. 字段语义名仍为 C 级候选；本轮只修结构/Gate/证据，未做语义改名。
4. 未连接真实 3.8 LIVE 官服抓包；Gate 证明的是真实客户端资源字段结构，不是服务器运行时行为。
