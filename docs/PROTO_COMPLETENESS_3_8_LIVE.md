# 3.8 LIVE Proto 全量性补全与自动验收报告

- 基线：`main` `413e2df137677ab26b96f22f197a65d85777a3a5`，参考 PR #2 分支 `audit/proto-3.8-live` 提交 `ef377a850ef7a44f7477d57494317ed1b74407f6`。
- 本轮分支：`feat/proto-3.8-live-completion`；业务 C# 代码未修改。
- 输入：真实 3.8.1 APK `Protocol.js` SHA-256 `3356189638b3c531a2ff3b249dc2b07f1fbc0943f4b2ca9674d5bcb0790eed31`；`NetDefine.js` SHA-256 `41b6e24268a9917bca8bfae43dea453a4ce3112278024b456a004009f49d15b8`；Zigrika lts `634582037e9bc806d10fa5d6decea251e5280e7f`；`master`/4.0 `ba15a941b7baea5bfad15325096f6827c491a90d` 仅作排除说明。

## 完成内容

| 项目 | 补全前 | 补全后 | 证据 |
|---|---:|---:|---|
| 真实客户端 MsgID（NetDefine messageDefine） | 3919 | **3951 / 3951** | 真实 3.8.1 APK `NetDefine.js` |
| `protocol_final.tsv` 行数 | 3919 | **3951** | `data/proto_3_8_1/gate_report.json` |
| `protocol_schema.json` messages | 3919 | **3951** | 同上 |
| schema types | 5265 | **5595** | 同上 |
| schema fields | 12711 | **13779** | 同上 |
| proto message declarations | 5400 | **5595** | 同上 |
| proto fields | 13057 | **13779** | 同上 |
| proto enums / enum values | 321 / 7293 | **321 / 7293**（保留声明，schema enums 仍为 0） | `enum_analysis.json` |
| 提取器 unresolved | 199（旧提取器） | **0** | `unresolved_fields.tsv` / manifest |
| 旧自动补齐 message（空/Q4n 占位） | 221 | **0 个占位；305 个真实空客户端类单独留证** | `placeholder_structures.json` / `empty_client_types.tsv` |
| 真实客户端字段号差异 | 143 缺字段/123 MsgID，13 双方差异，8 多字段 | Gate 检查 0 差异 | `gate_report.json` |
| namespaced 客户端 MsgID | 使用猜测 R/S 占位 | **44 个保留真实 namespaced 类型名** | Gate `namespacedTypes` |
| Gate 基线问题数 | 1518（旧文件运行 Gate 实测） | **0** | `gate_report_baseline.json` / `gate_report.json` |
| baseline 校验器 | 因协议 hash/count 变化失败 | **PASS，659 checks pass**（已同步 `data/official_baseline_3_8.json` 的协议 hash/count/trace） | 实际命令 |

## 真实客户端提取器

- 脚本：`scripts/proto_extract_3_8_1.js`，版本 `2026-12-20-r2`。
- 修复项：
  1. 支持字段/类型名中的 `$`；
  2. 修复 map<key, scalar> / map<key, message> 正则捕获组索引错误（旧提取器因此产生 199 个 unresolved）；
  3. 递归遍历 namespaced 类（`Ai.*`、`Debug.*`、`CombatMessage.*`、`Summon.*`），保存真实客户端类型名；
  4. 输出真实客户端 `messageDefine`、Kind、全部字段（字段号、原始名、类型、repeated/map/keyType/valueType）、321 个 enum/7293 值，并记录 `unresolved` 数组。
- 实测输出：5595 个 message 类型、13779 个字段、3951 个 MsgID 映射、321 个 enum、7293 个 enum 值、`unresolved=0`。
- 旧 199 个 unresolved 字段全部保留在 `data/proto_3_8_1/baseline_unresolved_fixed.tsv`，逐项标记 `fixed_by_extractor_r2`，没有隐藏。

## 生成器与结构决策

- 生成器：`scripts/regen_proto_3_8_1.py`；从冻结的 `data/proto_3_8_1/client_protocol_3_8_1.json` 重建三件套。
- `protocol_final.tsv` 的 `Message` 列保留真实客户端类型名，包括 `CombatMessage.$fs`、`Ai.r4n` 等 namespaced 名称；`FieldCount` 为真实字段数。
- `protocol_final.proto` 为合法 proto3：真实类型名按 `$ -> _D`、`.` -> `_N_` 扁平化为 proto identifier，并在文件头注明；原始终端类型名仍在 TSV/schema。枚举声明保留 321 个；对与 message 名冲突的枚举名加 `E_` 前缀并记录在 `enum_analysis.json`；重复枚举值名在枚举作用域内做稳定去重。
- `protocol_schema.json`：`messages` 3951 条、`types` 5595、字段 13779；`types` 的 `name` 与 MsgID 目标使用真实客户端类型名（含 `$`/`.`）；字段 `originalName` 保存真实客户端字段名。
- **C# handler 兼容别名**：旧 schema 已存在的 25 个字段名差异保留为 schema 字段 `name`（例如 `Q6n`、`_D_Rs`），真实客户端名放在 `originalName`；避免修改业务 handler。清单在 `input_manifest.json.handlerCompatibility`。
- 321 个 enum：真实客户端对象和 7293 个值存在；当前字段提取中 `0` 个字段显式引用 enum（客户端 encode 以标量 writer 输出），因此按证据充分性保留 `schema.enums={}`，不强行接入运行时；`enum_analysis.json` 记录该判断。

## 自动验收 Gate

- 脚本：`scripts/proto_gate_3_8_1.py`。
- 命令：`python3 scripts/proto_gate_3_8_1.py --out data/proto_3_8_1/gate_report.json` → **exit 0，passed=true，issueCount=0**。
- 基线旧协议实测：`--protocol-dir /tmp/proto_old_3_8 --out data/proto_3_8_1/gate_report_baseline.json --no-hash-check` → **exit 1，1518 个定位 issue**；每条 issue 含 `check/msgId/messageType/fieldNumber/fieldName/expected/actual/reason`。
- 检查项：MsgID 覆盖率、MsgID→类型映射、字段号、字段类型、repeated/map/keyType/valueType 结构、真实字段名、unresolved、空/占位结构、namespaced 类型、enum 声明与引用覆盖、proto 类型声明、输入 hash。
- 新报告摘要：`clientMsgIds=3951`、`tsvMsgIds=3951`、`schemaMsgIds=3951`、`comparedFields=7401`（3951 个映射消息的字段）、`unresolvedFields=0`、`emptyClientTypes=305`、`unexplainedPlaceholderTypes=0`、`clientNamespacedMsgIds=44`、`clientEnums=321`、`schemaEnums=0`。

## 验证命令与实际结果

```bash
node scripts/proto_extract_3_8_1.js --protocol-js <3.8.1 APK .../Protocol.js> --netdefine-js <3.8.1 APK .../NetDefine.js> --out data/proto_3_8_1/client_protocol_3_8_1.json
# exit 0; 5595 message types / 13779 fields / 3951 messageDefine / 321 enums / unresolved=0

python3 scripts/regen_proto_3_8_1.py
# exit 0; proto sha 4c27df47...; tsv sha 4303aaa9...; schema sha 36105196...

python3 scripts/proto_gate_3_8_1.py --out data/proto_3_8_1/gate_report.json
# exit 0; passed=true; issueCount=0

python3 scripts/proto_gate_3_8_1.py --protocol-dir /tmp/proto_old_3_8 --out data/proto_3_8_1/gate_report_baseline.json --no-hash-check
# exit 1 (expected); 1518 located issues

# protobufjs parse + repo Node protocol loader -> exit 0
# stats {ids:3951, types:3951, missing:0}

DOTNET_gcServer=0 DOTNET_GCHeapHardLimit=0x40000000 /root/.dotnet/dotnet build -c Release
# exit 0 (9 warnings / 0 errors)
# boot log: [boot] proto 3951 messages; server started then timeout stop (exit 124 from timeout)
WUWA_SELFTEST_SEQ=1 ... -> exit 0; 23/23
WUWA_SELFTEST_WIRE=1 ... -> exit 0; 4/4
python3 scripts/verify_official_baseline.py -> exit 0; PASS 659 checks
```

完整命令和输出见 `data/proto_3_8_1/run.log`。未重新执行 service 回归脚本（security/encryption/mail/quest/e2e 等），历史结果不冒充本轮实测。

## 尚未解决 / 待验证

1. 字段语义名仍为候选 C 级映射；本轮只补结构，未批量改名；`confirmed_semantic_name` 仍需独立证据。
2. 321 个 enum 是否存在实际 enum 类型字段：当前静态 `Protocol.js` encode 只显示标量 writer，正式证据为“无字段显式 enum 引用”；若后续从客户端其它路径取得 enum 字段证据，再更新 schema.enums。
3. 305 个真实空客户端类已作为证据列出，但其中是否有客户端运行时不再使用的空壳类，仍需业务调用路径核对。
4. 4.0 BETA 只用于排除说明；本轮未使用其结构补全。
5. 真实 3.8 LIVE 客户端/官服抓包行为尚未取得；Gate 只证明协议结构与真实客户端资源字段一致，不证明官服业务行为一致。
6. 本轮未修改业务 C#；但 schema 字段兼容别名保留了旧 handler 键，后续若切换为真实字段名需做一次 handler 侧迁移和回归。
