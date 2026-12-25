# 独立审核：鸣潮 4.0 LIVE 资源、协议与服务端迁移交付

- **审核任务：** WUWA-4.0-MIGRATION-001
- **审核对象分支：** `upgrade/wuwa-4.0-live`
- **审核对象快照：** `39d835a90b816856e872fe83a512e53501dffc58`
- **审核日期：** 2026-12-25（UTC+8）
- **审核方式：** GitHub 提交差异、代码、生成物、报告与保存的运行日志静态核验；本审核者未能在独立本机环境重新 clone/build/run（运行环境无法解析 github.com），且该分支未返回 CI 状态/Workflow Runs。不得将 DeepSeek 保存的日志称为本审核者独立重跑。

## 一、审核结论

**结论：阶段 A/B 交付可作为有边界的基础成果；阶段 C 协议候选有较强结构证据，但仍是跨平台/版本候选；阶段 D 只完成数据库完整性盘点和奖励链部分解析；阶段 E 代码级功能实现有实际状态流，但不能验收为真实客户端可玩或 4.0 官服行为还原完成。整体：部分通过，暂不批准合并 main。**

分支当前比 `main` ahead 10 commits。该分支未发现对应的 4.0 migration PR；现有 PR #1–#3 属于其他工作分支。审核期间不修改/合并 main。

### 阶段验收矩阵

| 阶段 | 审核状态 | 理由 |
|---|---|---|
| A 客户端基线 | **有条件通过** | APK Manifest、签名证书、Product/CN_release、内嵌 OBB 哈希与官方 4.0 LIVE 公告时间线相互佐证；但 APK 是用户提供文件，官方下载直链与精确 build 187841710 尚未独立一一对应。 |
| B APK/OBB 基础包拆包 | **报告证据通过；本审核者未重跑** | 保存的 verifier log 记录 64,918 逻辑资源、0 解包失败，并逐资源重算哈希、pak stored SHA-1；scope 明确限于基础 APK+OBB，不冒充完整热更资源。 |
| C 协议候选生成 | **有条件通过** | 从官方 PC 4.0.0 LIVE Aki.Protocol.dll 反射得到消息 ID/字段/枚举，生成可编译 proto、deterministic hashes；Android 4.0.1 对应协议一致性未做真机验证，presence/optional 原始语义与 proto/config version 仍未知。 |
| D ConfigDB/奖励 | **部分通过** | 956 SQLite 完整性与行/表清点、8,184 个 DropPackage 解析有实证；101 个候选组包未解析，且大部分业务表仍仅做索引/行数盘点，不是完整字段语义还原。 |
| E 服务端业务 | **部分通过（代码级）** | 12 个 handler 与 46 项代码级断言，含角色/背包状态和重启后 JSON 存档；未做真实 Android/PC E2E，4.0 模式仍加载 3.8 Config、1,324 个 fallback skeleton，业务链覆盖窄。 |

## 二、必须修正/补证的问题

以下为基于已读取代码的审核发现。修复后请逐条提交代码与测试，不能只改报告措辞。

### R4-01 — [P1] 存档写入失败仍向客户端返回成功

**位置：** `src/Services/ProtocolV4Service.cs` 中 101 CreateCharacter、105 EnterGame、15964 ItemUse。

这些 handler 调用 `rt.Store.Save(p)` 后忽略 bool 返回值。若磁盘写入/原子替换失败，101/15964 仍可能回复成功，内存状态与持久化状态分叉。现有 46 项测试只覆盖正常文件系统，没有写入失败注入。

**要求：**
- 对关键写操作检查 Save 返回值；失败时不得返回成功或发送成功状态 push。
- 定义写失败的响应/回滚策略，保证内存状态和磁盘状态一致。
- 添加可控保存失败测试：创建角色、道具消耗、进入游戏状态写入失败时，响应不得假成功，玩家状态不得被错误保留。

### R4-02 — [P1] 建角流程不是完整原子事务，可能留下“空角色”存档

**位置：** `src/Store.cs: PlayerStore.Create` 与 `ProtocolV4Service.Register` 的 101 handler。

`Store.Create` 先构建基础玩家并写入 JSON 文件/索引；handler 随后才添加初始角色、物品和武器并进行第二次 Save。进程在两次写入之间崩溃，或第二次 Save 失败，会留下已绑定账号但无初始角色/道具的存档；登录后该账号又会被“已创建角色”判断阻挡。自测把这称作 “atomically” 不准确：单次文件替换原子不等于整个建角+starter grant 原子。

**要求：**
- 将建角设计为单次提交：先完整构造含 starter grants 的玩家对象，再写入并在成功后发布 Store 索引；或实现可恢复事务。
- 为中途失败/崩溃恢复增加测试，验证不会出现账号被占用但无角色的半成品存档。
- 修正测试名称与报告用词。

### R4-03 — [P1] Reconnect 允许空 token，测试未覆盖该分支

**位置：** `src/Services/ProtocolV4Service.cs` 107 handler：
`tokOk = string.IsNullOrEmpty(token) ? true : ...`

代码在 token 为空时直接允许通过；测试只验证错误非空 token 被拒绝，因此报告中“token binding/invalid token rejection”的覆盖不完整。

**要求：**
- 依据 4.0 客户端契约确认 ReconnectToken 是否必需；若必需，空 token 必须拒绝。
- 增加空 token、过期 token、其他账号 token、错误 PlayerId、PlayerId=0 等边界测试。
- 只有具备源证据时，才允许把特定边界作为合法情况。

### R4-04 — [P1] Starter role/items/weapon 的 4.0 LIVE 来源证据不足

**位置：** 101 handler 硬编码 `RoleId=1402`、`50001×100`、`50002×100`、`50003×1000`、`2×20000`、`WeaponId=21010013`。

这些初始化值与旧 3.8 LoginRole 代码相同。本轮 4.0 runtime catalog 能证明一些 ID 存在，但当前交付没有证明它们的初始数量、选择规则与 4.0 LIVE 官服一致；请求的 `Sex` 也只写入玩家档案，未影响初始角色选择。此处先判“来源未证明”，不直接断言具体 ID 必然错误。

**要求：**
- 从 4.0 LIVE ConfigDB、客户端初始化/建角逻辑、可核验官服行为等取得证据，逐项记录初始角色/武器/物品 ID、数量、性别映射。
- 若 4.0 官服规则与 3.8 不同，修正实现；若相同，提交来源与验证证据。
- 添加 Sex 两种选择的测试及初始化完整性测试。

### R4-05 — [P1] ItemUse 目前是“通用扣物”，不是实际道具使用功能

**位置：** 15964 handler。

实现只检查 item ID 是否存在于 `runtime_catalog.items`，然后扣减数量、回包和推送；没有检查物品是否属于可使用类型，也没有执行经验书、礼包等实际效果。报告已承认效果未实现，因此不应把该能力标记为“道具使用功能完成”。

**要求：**
- 将能力命名/矩阵标注为“受限扣物测试链”，除非具备真实 4.0 物品使用语义。
- 至少选择一类明确由 4.0 数据定义、且可验证的 consumable，完成类型校验、效果/状态变化、回包/push、持久化和失败回滚。
- 非可使用道具不得被 15964 任意扣除；测试误用、未知 ID、超量和实际效果。

### R4-06 — [P2] 4.0 模式仍使用 3.8 GameConfig 做 starter stack cap

**位置：** `src/Runtime.cs` 中 4.0 分支仍初始化旧 `GameConfig`；101 使用 `S.BagAdd(..., rt.Config)`。`BagAdd` 的 `MaxStackableNum` 取自 `cfg.ById("iteminfo", itemId)`。

这会让 4.0 玩家初始化依赖 3.8 配表值，存在跨版本错误。报告虽披露旧 Config 仍加载，但其影响已直接进入 4.0 handler。

**要求：**
- 从 4.0 官方 ConfigDB 解析必要的 MaxStackableNum/物品类型等语义，或实现 4.0 专用 item catalog 并让 v4 业务调用。
- 对 4.0 item stack cap 进行源表与输出的逐项校验，不得静默 fallback 到旧数据。

### R4-07 — [P2] 初始化/角色数据响应仍是最小化字段，缺少真实客户端契约验证

**位置：** `RoleList`、27989 PlayerBasicInfo、105 EnterGame push。

`roleInfo` 仅填 RoleId/Name(空)/Level/Exp/Breakthrough/Star/Favor/CreateTime；其余 Skills、Phantom、BaseProp/AddProp、Models 等字段不构造。PlayerDetails 仅填少数字段。105 只发送 17182 角色列表 push。代码级 codec round-trip 只能证明字段可编码，不证明客户端接受这一初始化顺序/字段内容。

**要求：**
- 用 4.0 客户端源调用点、官方 PC/Android 实际请求响应或可复核抓包证据确定首轮初始化响应/push 契约。
- 完成真实客户端可观察的初始化链；明确各字段来自 4.0 存档或 ConfigDB，不能用空字符串/常数伪装已还原。
- 真实 E2E 未可运行时，按字段/消息列出未验证项，不得提升为 playable/官服完成。

### R4-08 — [P2] 3.8→4.0 协议差异统计把字段名称变化混入 changed

**位置：** `scripts/build_protocol40.py` diff classification。

当前 changed/unchanged 比较字段名称、编号、类型、rule/map/kind。3.8 混淆字段名与 4.0 CLR PascalCase 不同，因此 1,133 changed 不是纯 wire-format 变化计数；报告已有解释，但仍缺独立 wire signature 差异。

**要求：**
- 新增一份忽略字段名的 wire-level signature 对比：field number、wire type、scalar/message/enum 类别、repeated/map cardinality、map key type、oneof/field-presence 信息（可恢复部分）。
- 将“名称变化”和“wire 结构变化”分开统计；presence/optional 无法恢复项单列，不得推测补齐。

### R4-09 — [P2] 4.0 ConfigDB 的业务语义解析范围低于任务验收预期

**位置：** D 阶段交付 `configdb_manifest.json`、`runtime_catalog.json` 与报告。

956 DB 的 quick_check、表/行计数是有效完整性证据，但 runtime catalog 主要导出 item ID/type、role ID/quality/roleType、weapon ID、phantom ID；并未完整解析角色、武器、声骸成长/属性、任务树等服务端业务所需字段。奖励链有 101 unresolved 候选，不应按完整解析通过。

**要求：**
- 不重新陷入无边界的 Proto/DB 研究。选择一个具体服务端功能纵切（建议角色/背包初始化与一类 consumable），只解析该功能真正需要的 4.0 字段。
- 每字段附源库/表/FlatBuffers 类布局/原始记录和校验样例，导出 4.0 runtime data，接入 handler 并测试状态变化。
- 101 个 unresolved DropGroup candidate 继续保留未决状态，只有客户端逻辑/真实来源确认后才能提升为确定奖励。

## 三、下一轮 DeepSeek 执行任务（按优先级）

1. **先修 R4-01/R4-02：存档写失败与建角事务一致性**，补 fault-injection/rollback 测试。
2. **修/证 R4-03/R4-04：Reconnect token 边界、4.0 starter grants/sex 规则来源**。
3. **做一个真实 4.0 业务纵切**：从官方 4.0 DB 解析可使用物品的必要语义，选一个 consumable 实现实际效果、扣减、响应/push、持久化和拒绝分支；不再把通用扣物写成 item-use 完成。
4. 把 4.0 角色/玩家初始化响应补齐到有来源的真实契约，并尽可能进行真实客户端联调；若缺设备/资源，明确阻塞。
5. 补 wire-level protocol delta 和必要的 4.0 runtime item catalog 数据。不要继续扩展只计数型文档/Proto工作。
6. 每项修复单独 commit 到 `upgrade/wuwa-4.0-live`；提交报告包含代码文件、来源证据、运行命令、原始测试结果、实际功能行为、耗时与 DeepSeek 实际额度/费用消耗。**禁止合并 main。**

## 四、验收要求

- 每条 R4 finding 标记 fixed / evidence-confirmed / not-fixed，并链接具体代码/测试/源证据。
- 不接受仅更改文档或测试名称；测试必须覆盖指出的错误路径。
- 本审核报告不构成 main 合并批准。真实客户端 E2E 与跨平台协议一致性仍是单独的未通过 Gate。
