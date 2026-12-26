# R4-03 交付与审计整改报告：4.0 LIVE 角色经验道具真实使用效果

- **任务 ID：** `R4-03` + **R4-03 独立审计整改**（见 `docs/GEMINI_NEON_TASK_R4_03_ITEM_USE_EFFECTS.md`、`docs/GEMINI_NEON_TASK_R4_03_REMEDIATION_AUDIT.md`）
- **执行者：** `Gemini Neon`
- **当前状态：** **`READY_FOR_INDEPENDENT_REVIEW`**（不自称“审计通过”、“官服还原完成”或“客户端 E2E 完成”）
- **工作分支：** `upgrade/wuwa-4.0-live`（`main` 基线 `413e2df137677ab26b96f22f197a65d85777a3a5` 未修改，`ProtocolData/candidate_4_0/` 只读未改）
- **整改前审计基线 SHA：** `1cfec8e35aea500aa558b3cadf9d26c7f52648b7`（首次 R4-03 提交 `002fcadbd71abdb304a1918dedc9e0db84fb060a`）
- **日期：** `2026-12-26`

---

## 1. 审计整改核心变更与代码定位（Priority 1–3）

针对 ChatGPT 在 `docs/GEMINI_NEON_TASK_R4_03_REMEDIATION_AUDIT.md` 指出的溢出退款截断/不一致、突破范围界定与状态文档口径问题，本轮完成最小范围整改：

### 1.1 具体修改文件与精确代码位置

| 文件 | 代码位置 | 整改内容 |
|---|---|---|
| `scripts/export_role_growth40.py` | 全文（导出 `maxCapacity`、`maxStackableNum`、`bagSlotCapacity` 与 `Aki.Game.dll` IL 证据字段） | 从官方 4.0 `db_item.db :: iteminfo`（vtable 偏移 `38`=`MaxCapcity`、`40`=`MaxStackableNum`）与官方 4.0 `db_common_param.db :: commonparam`（`bag_size = 200`）导出真实容量参数 |
| `data/candidate_4_0/role_growth_4_0.json` | 顶层 `bagSlotCapacity`、`roleExpItems`、`refundRuleEvidence`（SHA-256 `e5d8fa66eee0ad1f495036d8c72652d52b4b50b064fb72bbb4df85e7edf5e574`） | 重新导出 4.0 LIVE 角色成长与退款容量配置 |
| `src/Services/ProtocolV4Service.cs` | `L15`、`L37-84`、`L360-372`、`L462-576` | 新增 `ErrPkgCapacityNotEnough = 200108`；移除旧静默截断 `BagAddWithCap`，新增 `SlotsFor`、`CountNormalBagSlots`、`TryAddBagExact`；在 `TryUpdatePlayer` 事务内按真实 `MaxCapcity`/`MaxStackableNum`/`bag_size` 计算可持久化退款，保证 `ItemMap == 磁盘持久化新增量`，可返还余量（`>= 1,000`）放不下时原子拒绝（`200108`），子单位残余（`0 < rem < 1,000`）显式校验守恒并打日志 |
| `src/V4SelfTest.cs` | `L207-210`、`L487-510`、`L525-568`、`L571-978` | 明确标注 `breach=1`/`6` 为边界测试夹具；加固 8 路并发与 `SaveCommitFault` 断言；新增 `RunRoleExpRefundRemediationTests()` 覆盖全部 7 类审计强制用例（`#1a/#1b/#1c`, `#2a/#2b/#2c`, `#3a/#3b/#3c`, `#4a/#4b`, `#5/#5b`, `#6a/#6b`, `#7`） |
| `docs/FEATURE_STATUS.md` | `L51`、`L91-106` | 区分 3.8 LIVE（`15211`）与 4.0 LIVE（`15964`/`22518`），新增 §6 诚实记录 4.0 当前实现边界、角色突破（`PbOverRoleRequest`）未实现缺口及验证口径分层 |
| `docs/audit/R4_03_ITEM_USE_EFFECTS.md` & `docs/audit/R4_03_REMEDIATION_VALIDATION_RAW_20261226.log` | 本文档与新归档原始日志 | 记录整改设计、价值守恒证明、原子性说明、持久化检查字段清单及本轮新鲜执行的完整原始输出 |

---

## 2. 退款价值守恒与官方 4.0 LIVE 规则证据

### 2.1 官方 4.0 二进制与 ConfigDB 证据链

1. **背包槽位与堆叠模型（`Aki.Game.dll` + `db_item.db` + `db_common_param.db`）：**
   - `Aki.Game.dll :: InventoryModel::GetInventoryItemGridCountByMainTypeBase`（IL 131B）与 `CommonItemData::GetMaxStackCount`（IL 40B）实证：普通物品占用的背包格数为 `sum(Ceiling(count / MaxStackableNum))`。
   - `db_item.db`（PC 4.0.0 `pakchunk44`, SHA-256 `341668a477805cf8...`）表 `iteminfo` 实证：4 种角色经验道具 `43010001..43010004` 均为 `ItemType = 1`、`MaxStackableNum = 9,999`、`MaxCapcity = 999,999,999`、`ShowUseButton = false`；贝币 `2` 为 `ItemType = 0`（货币，不占普通背包格）。
   - `db_common_param.db`（Android 4.0.1 APK `pakchunk1`, SHA-256 `87c5abcd27a6ed06...`）表 `commonparam` 实证：`ExpConversionCount = 350`、`bag_size = 200`（注：本轮未解包 4.0 `db_bag.db :: packagecapacity`，因此以实证 4.0 `bag_size = 200` 作为普通背包格上限，并在 `role_growth_4_0.json` 中显式配置）。
   - `ProtocolData/candidate_4_0/protocol_schema.json` 实证：`NormalItem` 仅有 `{ Id=1, Count=2, ExpireTime=4 }`（按 `Id` 聚合总数量，`Count` 为 `int32`）；`ErrorCode.ErrPkgCapacityNotEnough = 200108`。
2. **溢出折算与 `< 1,000` 子单位残余规则（`Aki.Game.dll` IL 实证）：**
   - `Aki.Game.dll :: RoleModel::CalculateExpBackItem`（IL `0000..0066`）按 `BasicExp` 降序（`43010004: 20,000 → 43010003: 8,000 → 43010002: 3,000 → 43010001: 1,000`）执行贪心整除 `Math.Floor(overExp / BasicExp)` 与取模 `overExp %= BasicExp`。
   - **数学必要性证明：** 全部 4 种经验道具面额均为 `1,000` 的整数倍，而 `db_role_level.db :: rolelevelconsume` 中 Lv1→Lv20 累计需要 `33,300` EXP（`33,300 mod 1,000 = 300`）。因此从 Lv1（Exp=0）升满 Lv20 时，任意合法经验道具组合都必然产生 `rem = 700 < 1,000` 的子单位残余（无法折算为任何经验道具）。官方规则仅丢弃 `< minBasicExp (1,000)` 的不可折算子单位残余；所有 `>= 1,000` 的可返还经验必须完整入包，否则不可静默丢失。

### 2.2 事务内价值守恒与 `ItemMap` 1:1 一致性证明（`ProtocolV4Service.cs` L467-522）

在 `PlayerStore.TryUpdatePlayer` 锁内对深拷贝 `working` 执行：
1. 先按请求扣除消耗的经验道具（`spent[id]`）与贝币 `shellCost = ceil(effectiveExp * 350 / 1000)`。
2. 对 `overExp = rawGainExp - effectiveExp > 0`，统计扣除后当前普通背包占用格数 `usedSlots = CountNormalBagSlots(working, ...)` 与剩余空闲格 `freeSlots = bagSlotCapacity - usedSlots`。
3. 按 `BasicExp` 降序遍历 4 个经验道具档位 `ri`：
   - 计算当前物品可容纳的精确上限 `maxAddable = min(capRoom, partialRoom + extraSlotRoom)`，其中 `capRoom = ri.MaxCapacity - curCnt`，`partialRoom = SlotsFor(curCnt, ri.MaxStack) * ri.MaxStack - curCnt`（复用已有未满堆叠不增新格），`extraSlotRoom = max(0, freeSlots) * ri.MaxStack`（防溢出上界保护）。
   - `actualAdd = min(rem / ri.BasicExp, maxAddable)`。当某高档位触达 `MaxCapcity` 或无空闲格时，未容纳的经验自动向更小面额滚降（roll-down）。
   - 仅当 `TryAddBagExact(working, ri.Id, actualAdd, ri.MaxCapacity)` 返回 `true`（严格断言 `post - pre == actualAdd`，无任何静默截断）后，才更新 `freeSlots -= slotsDelta`、写入 `refundMap[ri.Id] = (int)actualAdd`、更新 `rem -= actualAdd * ri.BasicExp` 与 `refundedExp += actualAdd * ri.BasicExp`。
4. **双门禁显式守恒校验：**
   - **可返还完整性门禁：** 若遍历完 4 档后 `rem >= minBasicExp (1,000)`，说明存在可折算为经验道具的价值无法被背包容量或持有上限容纳，立即 `return (false, Reject(ErrPkgCapacityNotEnough=200108))` 原子回滚整个事务。
   - **总价值守恒不变量：** 严格校验 `rem >= 0 && effectiveExp + refundedExp + rem == rawGainExp`（否则以 `ErrRoleExpInvalid=200020` 回滚）。
   - 若 `0 < rem < 1,000`，仅在落盘提交成功后通过 `Log.Info` 显式输出 `overExp`、`refundedExp` 与 `discardedSubUnitExp`，杜绝静默丢弃。
5. **物品数量精确恒等式：** 对每个经验道具 `id`，落盘后磁盘数量与内存数量均严格满足 `after[id] == before[id] - spent[id] + ItemMap[id]`，且 `ItemMap` 仅含正整数增量。

---

## 3. 原子持久化与并发安全说明

- `src/Store.cs :: PlayerStore.TryUpdatePlayer<TResult>` 在 `PlayerStore._gate` 互斥锁内：
  1. 对内存对象 `live` 深拷贝得到隔离工作副本 `working`；
  2. 所有业务校验、扣除、角色升级、跨堆叠/容量退款计算均在 `working` 上完成；
  3. 仅当业务回调返回 `commit = true` 时执行 `SaveUnlocked(working)`（写 `.tmp` 文件 → 原子 `File.Move(..., overwrite: true)` 替换目标玩家 JSON）；
  4. **仅在磁盘提交成功后**通过 `CopyObject(live, working)` 同步回内存对象；若业务拒绝或 `SaveFault`/`SaveCommitFault` 触发，丢弃 `working`、清理临时文件、不发任何推送，保证角色、消耗道具、贝币、退款物品在内存与磁盘上零变更。

---

## 4. 关键协议与业务范围边界（Priority 2 明确界定）

1. **4.0 真实协议链路：**
   - `22518 PbUpLevelRoleRequest` → `23120 PbUpLevelRoleResponse`（`Code`, `RoleId`, `Level`, `Exp`, `ItemMap`）+ `20088 PbRoleExpNotify` + `24142 NormalItemUpdateNotify` / `19931 NormalItemRemoveNotify`。
   - `15964 ItemUseRequest` → `25131 ItemUseResponse` 不含 `RoleId` 字段；本轮所有无实证支持的道具均返回 `ErrItemUseFail (200105)`（非法参数 `200103`、数量不足 `200099`），零扣减、零状态变更。
2. **仅支持的 4 种角色经验道具（其余全部明确拒绝）：** `43010001` (1,000)、`43010002` (3,000)、`43010003` (8,000)、`43010004` (20,000)。
3. **角色突破业务链缺口（明确未实现 / 未验收）：**
   - 4.0 角色突破（`PbOverRoleRequest`）**未在本轮实现，也不在 R4-03 验收范围内**。
   - 玩家角色在当前突破门槛（如初始 `breach=0 → Lv20`）处会被 `ErrRoleLevelMax (200015)` 拦截，无法通过业务请求突破至更高等级上限。
   - `src/V4SelfTest.cs`（L487-509）中直接修改存档 `breach=1` / `breach=6` **仅用于测试等级门槛边界条件**，不得将其视为可玩突破功能或完整角色成长链。
4. **其他未实现项：** 礼包自选箱（`17468`）、体力回复、料理/Buff（`16971`）、月卡/优惠券/任务交付道具、武器/声骸经验道具、角色属性重算推送（`27346 PbRolePropsNotify`）、升级预览（`23782 RoleLevelUpViewRequest`）。

---

## 5. 整改新增与回归验证用例清单（逐项列出检查的持久化字段）

以下全部用例运行于**服务端集成 / selftest 路径**（真实 `GameRuntime` + 4.0 `PbCodec` Encode/Decode + `Dispatcher.Dispatch` + `PlayerStore` 磁盘 JSON 读写 + 重启新 `GameRuntime` 回读），**均检查请求前后内存与磁盘持久化状态及响应 `ItemMap`**：

| 审计要求 | `V4SelfTest.cs` 用例 | 检查的持久化与响应字段 |
|---|---|---|
| 1. 退款目标物品达到上限，`ItemMap` 与实存一致 | `R4-03-REM #1a`（`43010004=999,999,999` 满额滚降）、`#1b`（`43010004=999,999,998` 仅余 1 格，`ItemMap["43010004"]==1` 而非 `2`）、`#1c`（`43010004=9,999` 单堆叠满且 `200/200` 满包，滚降至已有未满堆叠） | 前后磁盘+内存 `roles["1402"].level/exp`、4 种经验道具 `items[43010001..04].count`、`items["2"].count`、响应 `ItemMap` 1:1 等式（`after == before - spent + ItemMap`）、总返还 EXP 精确等于 `overExp`、内存 JSON == 磁盘 JSON |
| 2. 退款跨多个堆叠 / 多个背包槽位 | `R4-03-REM #2a`（`43010003: 9,998 + 2 → 10,000` 跨 2 槽 + `43010001: 0 → 1`）、`#2b`（`43010003: 9,999 + 2 → 10,001` 新开第 2 堆叠）、`#2c`（重启新 `GameRuntime` 后经 `18882` 查包回读 `10,000` 与 `10,001`） | 前后磁盘+内存角色 `level/exp`、消耗与退款道具 `count`、贝币 `2`、响应 `ItemMap`、`24142` 推送 `NormalItemList`、重启后 `18882` 线协议返回值 |
| 3. 背包空间不足，原子拒绝零部分变更 | `R4-03-REM #3a`（`200/200` 满槽）、`#3b`（`199/200` 仅余 1 槽：首档 `43010003` 可入但次档 `43010001` 无槽，验证首档暂存退款也被完整回滚）、`#3c`（4 档全达 `MaxCapcity=999,999,999`） | 响应 `Code == 200108`、`ItemMap` 空、`Pushes.Count == 0`、磁盘与内存 `level/exp`、`43010001..04`、贝币 `2` 及整份玩家 JSON 与请求前逐字节一致 |
| 4. 非零子单位残余明确处理不静默丢失 | `R4-03-REM #4a`（纯子单位溢出 `overExp=700 < 1,000`，`ItemMap={}`，`4,000 = 3,300 + 0 + 700`）、`#4b`（混合溢出 `overExp=34,700 → 34,000 + rem=700`，`60,000 = 25,300 + 34,000 + 700`） | 响应 `ItemMap`、前后磁盘+内存 `level/exp`、4 种经验道具与贝币 `2`、总价值守恒等式 `rawGainExp == effectiveExp + refundedExp + rem`、服务端显式日志记录 `discardedSubUnitExp=700` |
| 5. 多种退款面额组合与总价值守恒 | `R4-03-REM #5`（4 档全覆盖 `overExp=32,000 → 1×43010004 + 1×43010003 + 1×43010002 + 1×43010001`，`rem == 0`）+ `#5b`（重启回读） | 响应 `ItemMap`（4 档齐全且 `sum == 32,000`）、`20088`/`24142` 推送、前后磁盘+内存角色与全部道具/贝币、重启后 `20879`/`18882` 一致性 |
| 6. 注入存档提交失败全量回滚 | `R4-03-REM #6a`（对 4 档退款升级注入 `SaveCommitFault`）+ `#6b`（清故障后同请求重试成功）+ 保留 `R4-03 #8` / `R4-01` | 故障时 `Code == 2600148`、`ItemMap` 空、0 推送、0 `.tmp` 文件、磁盘与内存角色/全部 4 档经验道具/贝币逐字节不变；清故障重试后 4 档退款与磁盘状态精确一致 |
| 7. 并发重复请求防双花 | 保留并加固 `R4-03 #7`（8 线程屏障同步并发抢 1 个 `43010001`） | 恰好 1 次 `Code=0`（含 `19931` 移除推送、空 `ItemMap`）+ 7 次 `Code=200030`（0 推送、空 `ItemMap`），内存与磁盘 `level=3, exp=200, 43010001=0, credits=19650` 一致 |

---

## 6. 本轮新鲜验证结果与分层口径（严格区分 4.0 服务端 / 真实客户端 E2E / 3.8 回归）

完整可复现命令与未经删改的原始输出日志见 **`docs/audit/R4_03_REMEDIATION_VALIDATION_RAW_20261226.log`**（本轮全部 7 步均真实新鲜执行，退出码均为 `0`）：

### 6.1 4.0 LIVE 目标构建与服务端集成 / selftest（`WUWA_PROTOCOL=4.0`）

| 验证项 | 命令 | 退出码 | 结果 |
|---|---|---:|---|
| Release 构建 | `dotnet build WuwaServer.csproj -c Release --nologo` | `0` | `Build succeeded`（`0 Error(s)`，无新增警告） |
| 4.0 服务端集成 / 故障 / 并发 / 重启 / 审计整改自测 | `WUWA_ROOT=$(pwd) DOTNET_ROLL_FORWARD=Major WUWA_SELFTEST_V4=1 dotnet bin/Release/net9.0/wuwa-server.dll` | `0` | `[v4-selftest] PASS passed=212 failed=0` |

### 6.2 真实 4.0 客户端端到端联调（E2E）

- **状态：** **`NOT RUN`（未执行）**。
- **说明：** 本环境无真实 4.0 LIVE 客户端实机接入，尚未执行真机客户端 UI 渲染、网络收包、退款弹窗或突破交互联调；不得将构建通过或 `V4SelfTest` 通过等同于官服完全兼容或客户端 E2E 完成。

### 6.3 3.8 LIVE 主线回归（仅确认 3.8 冻结基线未退化，与 4.0 协议行为分开口径）

| 3.8 回归项 | 命令 | 退出码 | 结果 |
|---|---|---:|---|
| 3.8 Seq 窗口回归 | `WUWA_ROOT=$(pwd) DOTNET_ROLL_FORWARD=Major WUWA_SELFTEST_SEQ=1 dotnet bin/Release/net9.0/wuwa-server.dll` | `0` | `[seq-selftest] 23 通过 / 0 失败` |
| 3.8 Wire CRC 回归 | `WUWA_ROOT=$(pwd) DOTNET_ROLL_FORWARD=Major WUWA_SELFTEST_WIRE=1 dotnet bin/Release/net9.0/wuwa-server.dll` | `0` | `[wire-crc-selftest] 4 通过 / 0 失败` |
| 3.8 AES 加密回归 | `DOTNET_ROLL_FORWARD=Major python3 scripts/encryption_regression.py` | `0` | `[encryption] 5 通过 / 0 失败` |
| 3.8 邮件回归 | `DOTNET_ROLL_FORWARD=Major python3 scripts/mail_regression.py` | `0` | `[mail] 30 通过 / 0 失败` + `[mail-sweep] 2 通过 / 0 失败` |
| 3.8 任务回归 | `DOTNET_ROLL_FORWARD=Major python3 scripts/quest_regression.py` | `0` | `[quest-phase1] 17 通过 / 0 失败` + `[quest-phase2] 6 通过 / 0 失败` |

> **透明披露（本机 3.8 时序说明）：** 在 `R4_03_REMEDIATION_VALIDATION_RAW_20261226.log` 中，首次执行 `quest_regression.py` 时 phase1 17/17 全过、phase2 重启后 3.8 `quest_restart_check.js` 固定短 `sleep` 窗口早于 `EnterWorld` 异步加载推送（`17608`/`27030`/`600067` 均通过，证明树状态已正确恢复），紧接其后的 `v38_quest_regression_rerun` 在同一日志中完整通过 17/17 + 6/6（`EXIT_CODE=0`）。该时序抖动属于 3.8 既有测试脚本固定 `sleep` 行为，与本轮 4.0 改动无关；本轮未修改任何 3.8 业务文件或测试脚本。

---

## 7. 仍存限制

1. **真实 4.0 客户端 E2E 未执行（`NOT RUN`）。**
2. **4.0 角色突破业务链（`PbOverRoleRequest`）未实现、未验收**，角色升级在当前突破等级门槛（默认 `breach=0 → Lv20`）处停止。
3. **4.0 普通背包格数上限使用实证 4.0 `db_common_param.db :: bag_size = 200`**；如后续提取官方 4.0 `db_bag.db :: packagecapacity`（按 `ItemMainType` 分页容量），可在 `role_growth_4_0.json` 中平滑升级为分页容量模型。
4. **其余 4.0 道具类型（礼包、体力、Buff、月卡、武器/声骸经验等）未实现**，目前统一明确拒绝且零扣减。
