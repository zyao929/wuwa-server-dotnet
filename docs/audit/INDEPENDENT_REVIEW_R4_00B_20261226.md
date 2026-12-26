# R4-00B 独立审计报告：Android 4.0 LIVE 协议重新提取

- 审计日期：2026-12-26
- 审计对象：`upgrade/wuwa-4.0-live`
- 被审计提交：`3ab3d6ebd750bcc8322f135b1734583875d8d715`
- 被审计提交说明：`feat(protocol-4.0): complete R4-00B reproducible Android 4.0 LIVE extraction & IL audit (Executor: Antigravity)`
- 审计结论：**PARTIAL — 有实质成果，但 R4-00B 暂不通过独立验收**
- 本报告不关闭 4.0 协议阶段，不授权替换 `ProtocolData/candidate_4_0/`。

## 1. 审计范围与方法

本轮通过 GitHub 回读检查了分支头、提交元数据、提交文件清单、提取报告、来源清单、提取脚本、IL 检查器、差异脚本、Proto/JSON 产物、wire evidence ledger、执行日志及环境记录；并比较 `main` 与 `upgrade/wuwa-4.0-live` 的分支关系。

本轮没有取得仓库外原始 APK、热更 pak、解包 DLL 的字节副本，也没有在独立审计环境中重新运行整套提取程序。因此，本报告能核验仓库内交付的一致性、静态实现和报告之间的关系，但不能声称已独立复现 APK 解包或 IL 扫描。

## 2. 已核验通过的部分

### 2.1 分支保护

- `main` 当前 HEAD：`413e2df137677ab26b96f22f197a65d85777a3a5`。
- `upgrade/wuwa-4.0-live` 当前 HEAD：`3ab3d6ebd750bcc8322f135b1734583875d8d715`。
- GitHub compare 显示开发分支相对 main：ahead 28、behind 0；merge-base 等于 main HEAD。
- 本次 R4-00B 提交没有把改动合入 `main`。当前分支仍是独立开发分支。

### 2.2 交付物确实存在

本次提交新增了重新提取产物、来源/提取清单、Proto、差异报告、日志、环境信息、提取脚本、APK 元数据解析工具和 IL 检查器代码。没有发现本次提交直接覆盖 `ProtocolData/candidate_4_0/`。

### 2.3 提取结果的静态一致性

回读 `protocol_schema.json` 并重新统计得到：

- MsgID 映射：4,147
- 类型：5,912
- 真实枚举：371
- 字段：14,609
- 字段状态：14,609 条均标记为 `il_confirmed`
- 显式 optional：119
- packed=true：1,011
- 两个嵌套真实枚举均出现在 schema：
  - `Aki.Protocol.PbMapMarkType.Types.ENUMS`（17 个成员）
  - `Aki.Protocol.SceneMonsterState.Types.ENUMS`（3 个成员）

这些结果与 `extraction_manifest.json` 的统计相符。该核验确认的是仓库产物内部一致，不等于已经证明 IL 分析器对所有字段都正确。

### 2.4 真实修正有明确候选价值

报告列出的 16 个非默认整型修正中，包含：
- `DamageShowNotify.Damage: sint32`
- `RoleTowerRankScoreRange.MaxScore/MinScore: fixed64`
- `BoardGridDynamicConfig` 的 sint32/sint64 字段
- `NetTestData` 的 sint/fixed 测试字段

这些差异若经独立验证，确实会影响序列化兼容性，不是单纯增加 Proto 文件数量。

### 2.5 可复跑记录有价值

仓库提供两套 Python venv、输入哈希、工具版本、命令、运行日志和确定性产物哈希比较。报告记载 9 个确定性产物在两次运行间一致，manifest 的差异限于耗时/构建时间字段。该证据支持“执行者曾进行第二套环境复跑”的判断，但由于审计方未取得原始输入和 Run 2 原始输出目录，本轮不能独立重演这一结果。

## 3. 未通过项与主要风险

### R4B-01（重大）：IL wire-type 结论尚缺少独立算法验证

`ProtocolIlInspect/Program.cs` 的 `ScanMethodIl` 采用简单的整数常量窗口收集 IL 参数，再按 `WriteRawTag`、`WriteTag`、`FieldCodec.For*`、`MapField` 调用推断 tag 和类型。它不是完整的 IL evaluation-stack / control-flow 数据流分析。

具体风险：
- 常量窗口并非完整的求值栈；普通非目标方法调用不会统一消费或清空窗口，存在前序常量残留并被误关联到后续调用的可能。
- 字段证据主要按字段编号归组；生成器在类型相同的情况下没有对每条证据的 wireType 与 Protobuf 类型预期 wireType 做强制一致性断言。
- Map codec 的 key/value 关联依赖最近两个 FieldCodec 调用及静态构造方法中的调用顺序，必须用原始 IL 和已知 map 样本验证，不能只凭汇总计数认定全量正确。

这不证明当前结果必然错误，但意味着 `14,609/14,609 il_confirmed` 仍是执行器算法给出的结论，尚未通过第二种独立实现或逐样本复核。

**整改要求：**
1. 为每个字段导出完整证据：完整类型名、字段名、tag、CLR 类型、IL 推断类型、wireType、packed、证据方法、调用目标和原始 IL offset/片段。
2. 增加 wireType 与 Protobuf 类型的硬性一致性检查；对 map key/value 分开检查。
3. 至少独立核对全部 16 个非默认整型修正、两个 map 样本、多个跨越单字节 tag 范围的字段，以及随机抽取的普通字段。
4. 对关键样本使用第二种方法验证，例如对照官方生成代码/描述符、另一套 IL 解析器或可验证的序列化测试；报告每种方法覆盖范围和差异。
5. 若无法证明某字段关联正确，应将该字段降级为 `UNVERIFIED`，不能继续保留全量 100% 通过口径。

### R4B-02（重大）：wire evidence ledger 不是逐字段证据账本

当前 `reports/field_wire_evidence_ledger.json` 只有汇总、16 条非默认整型修正和空的 unresolved 列表，没有列出 14,609 个字段各自的 wireType、IL 证据及状态。

`protocol_schema.json` 虽然为 14,609 个字段写入了 `wire_evidence_status`，压缩的 `raw_metadata/protocol_il_inspect.json.gz` 也包含详细原始结果，但这不等于交付了可直接审阅、可筛选、可逐项追责的字段证据账本。

**整改要求：** 新增未压缩的逐字段 JSONL/CSV（可以另保留 gzip 归档），至少覆盖全部 14,609 个字段；其中明确标识原 R4-00 的 7,605 个歧义整型字段。每条记录应包含字段身份、CLR 类型、IL 类型、wireType、optional、packed、证据来源、状态和失败/冲突原因。提供脚本验证账本记录数与 schema 字段数一致、无重复键、无缺失字段。

### R4B-03（重大）：4.0.11 LIVE 的跨平台一致性尚未证明

本轮实际提取的协议 DLL 是 Android 4.0.11 LIVE 热更包中的版本，SHA-256：
`f9deacaabcde7abbab0127e3878da1fca6beeb1f40c897cd7e7417876269f647`。

报告另外声称 Android 4.0.0 Base 的 DLL 与 PC 4.0.0 DLL 逐字节相同，但当前 `source_manifest.json`、`extraction_manifest.json` 和执行日志没有完整登记这份 Android 4.0.0 Base 热更 pak 的输入哈希、下载来源、解包记录及对应 PC DLL 的可审计来源链。

更重要的是：**PC 4.0.0 与 Android 4.0.0 Base 相同，不足以证明 PC 与 Android 4.0.11 LIVE 热更后的协议一致。** 当前提取的 4.0.11 产物比旧候选多出 2 个 MsgID、若干错误码和字段；这些差异可能确实来自 LIVE 热更，但缺少 PC 4.0.11 对照，不能把平台一致性结论外推到当前 LIVE 版本。

**整改要求：**
1. 补齐 Android 4.0.0 Base pak、其 ManifestResource 条目、DLL 哈希及 PC 4.0.0 对照来源的完整来源清单。
2. 尽可能取得 PC 4.0.11 LIVE 对应的协议程序集或等价官方来源，并与 Android 4.0.11 DLL 做逐字节哈希及结构化比较。
3. 如果 PC 4.0.11 来源不可取得，明确将结论限定为“4.0.0 Base 已验证一致；4.0.11 LIVE 跨平台一致性未验证”，不得写成已证明无平台差异。

### R4B-04（中等）：来源链可审计性仍需补强

APK 的 SHA-256、内部版本信息、签名证书摘要和 ZIP 完整性均已登记；热更 pak 也登记了 SHA-256/SHA-1。但热更下载链的原始 `ManifestResource.txt`、其 SHA-1/下载元数据、目标 pak 的完整来源 URL/资源条目没有作为可复核证据归档。报告提到的 Android 4.0.0 Base 对照输入也未进入本轮 source manifest。

**整改要求：** 保存不含密钥的来源证据快照或最小必要摘录、ManifestResource 文件哈希、资源条目名称/预期 SHA-1、下载文件实测哈希及对应版本号。无法留存的部分明确标注为来源声明而非独立验证事实。

### R4B-05（中等）：版本层级必须固定命名

本轮 APK 内部版本为 4.0.1 / versionCode 187841710；OBB 配置含 AppVersion 4.0.0 / BuildNum 9813541；热更配置为资源版本 4.0.11 / ChangeList 10021710。报告应在所有输出文件中统一明确：本轮用于生成候选协议的是 **Android 4.0.11 LIVE 热更 DLL**，而不是笼统称为“4.0.1 APK 协议”。保留 APK、客户端 build、资源热更版本三个独立维度。

## 4. 差异报告审计意见

差异汇总为 1,153 项：
- 18 `CONFIRMED_CORRECTION`
- 1,126 `NEWLY_EXTRACTED`
- 9 `POSSIBLE_VERSION_OR_PLATFORM_DIFFERENCE`

其中两个嵌套枚举和 16 个非默认整型修正具有清楚的候选修复价值。119 个 optional 和 1,011 个 packed 标志也值得保留。

但差异脚本本身将新增 MsgID/枚举默认归类为 `POSSIBLE_VERSION_OR_PLATFORM_DIFFERENCE`；报告正文进一步将 9 项全部解释为 4.0.0 → 4.0.11 LIVE 增量。该解释与热更版本线索相符，但在缺少完整 Android 4.0.0 Base 和 PC 4.0.11 对照证据前，应标注为“强烈支持的版本增量解释”，而不是已完成跨平台排除后的最终事实。

## 5. 当前验收判定

| 检查项 | 独立判定 |
|---|---|
| 提交与分支位置 | 通过 |
| main 基线未被本次提交修改 | 通过 |
| 新提取工程与主要产物存在 | 通过 |
| 两个嵌套枚举恢复 | 产物核验通过 |
| 16 项非默认整型修正 | 候选成果通过，算法独立验证待补 |
| 7,605 个字段逐项证据 | 部分通过：schema 有状态、压缩原始数据存在；可审阅账本不完整 |
| 全量 14,609 个 IL wire 结论 | 暂不独立通过 |
| 新旧结构化差异 | 产物存在，部分版本归因待补证 |
| 干净环境复跑 | 有执行者证据，本轮未独立重演 |
| 4.0.11 LIVE 跨平台一致性 | 未通过/未验证 |
| R4-00B 整体 | **PARTIAL** |

## 6. 下一轮整改任务建议

建立 `R4-00B-FIX`，仅针对上述 R4B-01 至 R4B-05 补证和修正，不重新开展无边界拆包，也不覆盖旧候选产物。

整改完成后重新提交并回读，再进行第二轮独立审计。当前新提取结果可以作为候选协议数据用于研究和有证据支持的业务开发，但在 wire-type 算法复核和跨平台边界澄清之前，不得直接宣布 4.0 协议阶段关闭或整体替换正式协议基线。

## 7. 证据路径

- `ProtocolData/extraction_4_0_rerun/source_manifest.json`
- `ProtocolData/extraction_4_0_rerun/extraction_manifest.json`
- `ProtocolData/extraction_4_0_rerun/proto/protocol_schema.json`
- `ProtocolData/extraction_4_0_rerun/reports/field_wire_evidence_ledger.json`
- `ProtocolData/extraction_4_0_rerun/reports/diff_vs_candidate_4_0.json`
- `ProtocolData/extraction_4_0_rerun/raw_metadata/protocol_il_inspect.json.gz`
- `scripts/protocol_extraction_4_0/extract.py`
- `scripts/protocol_extraction_4_0/tools/diff_candidate.py`
- `tools/protocol40/ProtocolIlInspect/Program.cs`
- `docs/audit/R4_00B_ANDROID_EXTRACTION_RERUN.md`
- `logs/protocol_extraction_4_0/`
