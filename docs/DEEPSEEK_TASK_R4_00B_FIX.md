# DeepSeek 任务：R4-00B-FIX 独立审计整改

> 分支：`upgrade/wuwa-4.0-live`  
> 审计依据：`docs/audit/INDEPENDENT_REVIEW_R4_00B_20261226.md`  
> 目标：修复/补证 R4-00B 的独立审计问题。不是重新拆包大项目，不是关闭 4.0 协议阶段。

## 0. 强制约束

1. 只在 `upgrade/wuwa-4.0-live` 工作；严禁修改或合并到 `main`。
2. 保留 `ProtocolData/candidate_4_0/` 原样，不得覆盖或删除。
3. 不得伪造 PC 4.0.11、Android 4.0.0 Base 或任何原始输入证据。无法取得就明确标记 `NOT_AVAILABLE` / `NOT_VERIFIED`。
4. 不得把 IL 静态证据表述为真实官服线上抓包证据。E4 仍为 `NOT_RUN`，除非真实抓包证据实际取得。
5. 不要仅通过修改报告措辞来消除审计问题；必须交付代码、逐字段数据或可复核来源证据。
6. 每轮提交后回读验证，报告提交 SHA、文件清单和验证命令。
7. 已有可靠证据支持的服务端业务开发不得因此停摆；本任务不得把协议修复变成无限期阻塞。

## 1. R4B-01：IL wire-type 分析器独立校验

当前 `ProtocolIlInspect/Program.cs` 的 IL 扫描采用整数常量窗口，不是完整 evaluation-stack / control-flow 数据流分析。请先审查并明确当前算法的适用边界。

必须完成：

1. 对每个字段关联的 IL 证据增加来源定位信息：方法完整名、IL offset、调用目标、原始常量/tag、推导 wireType、推导 Protobuf 类型。
2. 对每条字段证据增加强校验：推导 Protobuf 类型与 wireType 必须相容；对 map key/value 分开校验。冲突、缺失、无法确定必须显式报错或降级，不得计入 confirmed。
3. 评估常量窗口的栈污染风险。若继续使用窗口法，必须证明不会把无关常量误关联到后续写入调用；否则改用具备基本栈/控制流处理的解析方法，或采用可审计的保守策略。
4. 以已知类型做自测：`NetTestData` 的 sint/fixed 字段、`DamageShowNotify.Damage`、`RoleTowerRankScoreRange`、至少两个 map 字段、至少 10 个不同 tag 范围的普通字段。
5. 对全部 16 个非默认整型修正逐项给出证据和复核结果。
6. 在报告中区分 `IL_CONFIRMED`、`IL_CONFLICT`、`IL_MISSING`、`IL_UNVERIFIED`。不得继续默认所有字段 100% confirmed。

交付测试结果、原始证据片段和修复后的工具代码。不能仅凭当前工具自己重新运行并输出同样的 100% 数字作为独立验证。

## 2. R4B-02：生成真正的逐字段 wire evidence ledger

当前 `ProtocolData/extraction_4_0_rerun/reports/field_wire_evidence_ledger.json` 主要是汇总、16 条修正和 unresolved 列表，不是完整逐字段账本。

新增机器可读完整账本，建议 JSONL 或 CSV，覆盖全部 14,609 个字段。至少包含：

- message/type full name
- field name
- field number/tag
- repeated/map/optional/oneof
- CLR key/value type
- IL key/value/proto type
- raw wireType
- packed 状态
- IL method、call target、IL offset 或原始证据引用
- evidence status
- conflict/missing/unverified reason

必须提供独立校验脚本：
- 账本记录数与 schema 字段总数一致；
- 唯一键 `(message_full_name, field_number)` 无重复；
- 无 schema 字段遗漏；
- 原 R4-00 的 7,605 个歧义整型字段可准确筛选并逐项统计；
- 不允许把同一个 map field 的 key 和 value 混成一条不可区分的证据。

保留压缩原始 IL 数据，但完整账本必须可直接读取和审阅。

## 3. R4B-03：严格限定跨平台一致性结论

当前已提取的主要协议 DLL 来自 Android 4.0.11 LIVE 热更。报告声称 Android 4.0.0 Base 与 PC 4.0.0 DLL 逐字节一致，但来源清单没有完整收录该 Base pak 的来源与输入哈希；同时没有 PC 4.0.11 对照。

必须：

1. 为 Android 4.0.0 Base pak、ManifestResource 条目、解包 DLL、PC 4.0.0 DLL 建立来源清单，记录文件名、版本、大小、SHA-256/SHA-1、来源路径和验证方式。
2. 如果这些原始文件/日志已经不存在，不得重建虚构哈希；将相应旧结论降级为 `EXECUTOR_REPORTED_NOT_INDEPENDENTLY_VERIFIED`。
3. 尝试取得 PC 4.0.11 LIVE 对应协议程序集或等价官方来源。若实际取得，做 DLL SHA-256 和结构化协议差异比较。
4. 若 PC 4.0.11 无法取得，最终报告必须明确限定为：
   - Android 4.0.0 Base 与 PC 4.0.0：按现存证据标注通过/未独立验证；
   - Android 4.0.11 LIVE：已提取；
   - PC 4.0.11 与 Android 4.0.11 跨平台一致性：`NOT_VERIFIED`。
5. 不得将 4.0.0 的一致性外推为 4.0.11 LIVE 的一致性。

## 4. R4B-04：补齐来源链

为当前 Android 4.0.11 热更 pak 补充可审计来源记录：

- APK 的 SHA-256 与内部版本元数据（保留现有值）。
- APK 内 KuroPublicConfig 的实际版本/路径信息。
- 官方 config/index/ManifestResource 的来源 URL、版本号、ChangeList、文件 SHA-256 或 SHA-1。
- ManifestResource 中对应 pak 条目的原始行、预期 SHA-1。
- 下载 pak 的实测 SHA-256/SHA-1。
- 解包后 Aki.Protocol.dll 的 SHA-256 和大小。
- 每一步的验证命令与结果。

不要把完整 APK、游戏 DLL 或密钥提交到 Git。可提交非敏感 manifest 摘录和哈希。

## 5. R4B-05：版本命名统一

在来源清单、提取清单、协议 schema meta 和审计报告中区分：

- APK version：4.0.1 / versionCode 187841710
- OBB/client build：AppVersion 4.0.0 / BuildNum 9813541
- LIVE resource hotfix：4.0.11 / ChangeList 10021710
- 实际用于本轮协议生成的 DLL：明确 SHA-256

当前协议候选应准确称为 Android 4.0.11 LIVE hotfix 协议数据，不要笼统称作 APK 4.0.1 协议或 PC 4.0.11 协议。

## 6. 不得做的事

- 不得把 `extraction_4_0_rerun` 直接复制覆盖到 `candidate_4_0`。
- 不得把 14,609 条 `il_confirmed` 当成算法正确性的自证。
- 不得把空的 unresolved 列表当成没有遗漏的证明。
- 不得将 PC 4.0.0 与 Android 4.0.0 的哈希相同写成 PC/Android 4.0.11 LIVE 一致。
- 不得只增加审计文档或统计数字，不修改代码、不补证据。
- 不得暂停已有业务功能开发。

## 7. 交付物与验收

至少提交：

1. 更新后的 `ProtocolIlInspect` 源码与可重复测试。
2. 完整逐字段 wire evidence ledger。
3. ledger/schema 完整性校验脚本及真实运行日志。
4. 来源链补充 manifest；无法补齐的旧证据明确降级。
5. 修订后的 `R4_00B_ANDROID_EXTRACTION_RERUN.md`，不得删去原始限制。
6. `docs/audit/R4_00B_FIX_RESULT.md`：逐项回应 R4B-01 至 R4B-05，列出通过、未通过和未验证。
7. 所有提交的 SHA 和回读验证记录。

验收必须满足：
- 逐字段账本覆盖率 100%，无重复、无遗漏；
- 16 项非默认整型修正逐项有可定位 IL 证据并通过 wireType 一致性校验；
- map key/value 独立有证据；
- 分析器对不确定证据能够降级，而不是强制确认；
- 跨平台结论没有超出实际证据；
- 来源链可复核，或缺失证据已诚实降级；
- `main` 和旧候选基线未被修改。

完成本任务后状态只能标记为 `READY_FOR_SECOND_INDEPENDENT_REVIEW`，不能自行宣布 R4-00B 独立审计通过或关闭 4.0 协议阶段。
