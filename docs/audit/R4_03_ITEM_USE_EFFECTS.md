# R4-03 交付报告：4.0 LIVE 角色经验道具真实使用效果

- **任务 ID：** `R4-03`（见 `docs/GEMINI_NEON_TASK_R4_03_ITEM_USE_EFFECTS.md`）
- **执行者：** `Gemini Neon`
- **当前状态：** **`READY_FOR_INDEPENDENT_REVIEW`**（不自称“官服还原完成”或“独立审计通过”）
- **工作分支：** `upgrade/wuwa-4.0-live`（`main` 未修改，`ProtocolData/candidate_4_0/` 只读未改）
- **起始基线 SHA：** `5591b4e2b98e2f6308729d891be4df7988411f24`（最终提交 SHA 见本轮交付回读记录）
- **日期：** `2026-12-26`

---

## 1. 关键协议核查发现（按 §2 核对 4.0 真实 Schema 与官方客户端 IL，非 3.8 猜测）

在实现前核查 `ProtocolData/candidate_4_0/protocol_schema.json`、`ProtocolData/candidate_4_0/netdef.json`、`data/candidate_4_0/runtime_catalog.json` 及官方 4.0.11 `Aki.Game.dll`（SHA-256 `2e91779af58e3d2a1a62c038cb86c1ec0e7582d2c76b7c5e7411eabfe63ef5a2`）后确认：

1. **`15964 ItemUseRequest` → `25131 ItemUseResponse` 不含 `RoleId` 字段：**
   - 请求 `ItemUseRequest` 仅有 `Count`（tag `8`, `int32`）和 `ItemId`（tag `13`, `int32`）；响应 `ItemUseResponse` 仅有 `ErrCode`（tag `3`, `ErrorCode`）。
   - 官方 4.0 `db_item.db :: iteminfo` 显示全部 4 种角色经验道具（`43010001..43010004`）与抽卡券（`50001..50003`）的 `ShowUseButton = false`，无法通过背包 `15964` 直接对目标角色生效。
   - **本轮整改：** 原 `ProtocolV4Service` 对 `15964` 放行任意 catalog 物品并执行无效果扣减（如空耗抽卡券 `50001`）。按 §0 / §3.1 要求，现对无实证支持效果的 `15964` 请求统一返回 `ErrorCode.ErrItemUseFail (200105)`（非法参数 `200103`、持有不足 `200099`），**零扣除、零状态变更、记录诊断日志**。
2. **4.0 LIVE 角色使用经验道具升级的真实协议链路为 `22518 PbUpLevelRoleRequest` → `23120 PbUpLevelRoleResponse` + `20088 PbRoleExpNotify` + `24142`/`19931` 背包推送：**
   - `Aki.Game.dll :: RoleController::SendPbUpLevelRoleRequest` 实证调用 `Net.Call(22518, PbUpLevelRoleRequest)`，并在回调中按 `23120 PbUpLevelRoleResponse` 的 `Code`、`RoleId`、`Level`、`Exp`、`ItemMap` 更新角色等级与溢出返还物品；`RoleController::OnRegisterNetEvent` 实证注册 `20088 PbRoleExpNotify`。

| 消息 | MsgID | 真实 4.0 字段与 Tag（来自 `ProtocolData/candidate_4_0/protocol_schema.json`） |
|---|---:|---|
| `PbUpLevelRoleRequest` | `22518` | `ItemList` (tag `2`, `repeated ArrayIntInt { Key=1, Value=2 }`), `RoleId` (tag `9`, `int32`) |
| `PbUpLevelRoleResponse` | `23120` | `Level` (tag `4`, `int32`), `Code` (tag `9`, `ErrorCode`), `RoleId` (tag `11`, `int32`), `Exp` (tag `14`, `int32`), `ItemMap` (tag `15`, `map<int32, int32>` 溢出返还经验道具) |
| `PbRoleExpNotify` | `20088` | `Exp` (tag `1`, `int32`), `Level` (tag `3`, `int32`), `RoleId` (tag `5`, `int32`) |
| `NormalItemUpdateNotify` | `24142` | `NormalItemList` (tag `4`, `repeated NormalItem { Id, Count }`), `NoTips` (tag `14`, `bool`) |
| `NormalItemRemoveNotify` | `19931` | `NormalItemIdList` (tag `14`, `repeated int32`) |
| `ItemUseRequest` / `ItemUseResponse` | `15964` / `25131` | 请求：`Count` (tag `8`), `ItemId` (tag `13`)；响应：`ErrCode` (tag `3`, `ErrorCode`) |

---

## 2. 本轮支持的 ItemId、数值参数与 4.0 LIVE 证据来源

所有规则由可复现导出脚本 `scripts/export_role_growth40.py` 按官方 4.0.11 `Aki.Generated.dll` 的精确 FlatBuffers vtable 偏移从官方 4.0 SQLite ConfigDB 导出至 `data/candidate_4_0/role_growth_4_0.json`（SHA-256 `ddb59cd56f53d00d0193abf3d49faf02bb7c4f07ee91ab893ad23aafc505d560`）：

### 2.1 唯一支持的 4 种角色经验道具（仅此 4 项，其他一切 ItemId 明确拒绝）

| ItemId | `BasicExp` | `MaxStackableNum` | `ShowUseButton` | 4.0 LIVE 证据来源 |
|---:|---:|---:|---|---|
| `43010001` | `1,000` | `9,999` | `false` | `db_role.db` (`6c1addaebb65a1b0...`) 表 `roleexpitem` + `db_item.db` (`341668a477805cf8...`) 表 `iteminfo` |
| `43010002` | `3,000` | `9,999` | `false` | 同上 |
| `43010003` | `8,000` | `9,999` | `false` | 同上 |
| `43010004` | `20,000` | `9,999` | `false` | 同上 |

### 2.2 角色经验曲线、等级上限、突破门槛、贝币消耗与溢出返还规则

- **角色配置（`db_role.db :: roleinfo`，169 条记录）：** 例如初始角色 `1402`：`QualityId=4, RoleType=1, MaxLevel=90, LevelConsumeId=10002, BreachId=1402`。
- **等级经验曲线（`db_role_level.db`，SHA-256 `5f7c99c9884f6094...`，表 `rolelevelconsume`）：** 完整导出 `ConsumeGroupId` `10001`/`10002`/`10003`（Lv `1..100`）；例：Lv1→2 `400`、Lv2→3 `400`、Lv3→4 `500`、Lv4→5 `600`、Lv1→20 累计 `33,300` EXP、Lv20→40 累计 `175,500` EXP。
- **突破等级上限（`db_role_level.db :: rolebreach`，105 个分组）：** 所有可玩角色为 `breach 0 → 20, 1 → 40, 2 → 50, 3 → 60, 4 → 70, 5 → 80, 6 → 90`；实际可用上限 `min(roleinfo.MaxLevel, rolebreach.MaxLevel)`；达到上限后继续投喂返回 `ErrRoleLevelMax (200015)` 且不扣任何道具或贝币。
- **贝币消耗公式（`Aki.Game.dll :: RoleModel::GetMoneyToLevelUp` + `db_common_param.db` SHA-256 `87c5abcd27a6ed06...` 表 `commonparam` 键 `ExpConversionCount = 350`）：**
  - 按实际有效经验计算贝币（`ItemId = 2`）消耗：`ceil(effectiveExp * 350 / 1000.0)`（整数精确计算 `(effectiveExp * 350 + 999) / 1000`）。贝币不足时返回 `ErrItemNotEnough (200099)` 且不扣经验道具。
- **溢出经验道具返还（`Aki.Game.dll :: RoleModel::CalculateExpBackItem`）：**
  - 当投喂经验超过当前突破上限所需 `expNeededToCap` 时，角色精准停在 `Level = effectiveCap, Exp = 0`，溢出经验 `overExp` 按 `BasicExp` 降序（`43010004 → 43010003 → 43010002 → 43010001`）贪心折算返还至背包并写入 `PbUpLevelRoleResponse.ItemMap`。

---

## 3. 原子持久化与并发安全设计

- 在 `src/Store.cs` 新增 `PlayerStore.TryUpdatePlayer<TResult>`：在 `PlayerStore._gate` 锁内对玩家存档执行深拷贝（`working = live.DeepClone()`）→ 全量业务校验与状态修改 → 原子落盘（`SaveUnlocked(working)` 写临时文件并 `File.Move(..., overwrite: true)`）→ **仅在落盘成功后**同步提交回内存对象 `live`。
- 任何业务校验失败、`SaveFault` 或 `SaveCommitFault` 均不会污染内存对象或磁盘文件，也不会发送成功推送；8 线程并发竞争同一份仅余 1 个的 `43010001` 时，严格保证恰好 1 次成功、7 次被拒（`ErrRoleItemListNoEnough = 200030`）、零超扣。
- 存档向后兼容：未新增不兼容字段，兼容读取已有 4.0 玩家 JSON（缺失 `level`/`exp`/`breach` 时安全取默认值 `1`/`0`/`0`）。

---

## 4. 成功业务链路前后状态样例（来自真实 `V4SelfTest` 执行）

### 样例 A：单次跨级升级（`1× 43010001`）
- **前置状态：** 角色 `1402`：`Level=1, Exp=0, Breach=0`；背包：`43010001=5`, `2(贝币)=20,000`
- **请求：** `22518 PbUpLevelRoleRequest { RoleId: 1402, ItemList: [{ Key: 43010001, Value: 1 }] }`
- **响应：** `23120 PbUpLevelRoleResponse { Code: 0, RoleId: 1402, Level: 3, Exp: 200, ItemMap: {} }`
- **推送：**
  - `20088 PbRoleExpNotify { RoleId: 1402, Level: 3, Exp: 200 }`
  - `24142 NormalItemUpdateNotify { NormalItemList: [{ Id: 2, Count: 19650 }, { Id: 43010001, Count: 4 }], NoTips: true }`
- **落盘后状态：** 角色 `1402`：`Level=3, Exp=200`；背包：`43010001=4`, `2=19,650`

### 样例 B：突破上限 + 溢出返还 + 重启保持（`3× 43010004` 冲 Lv20 突破门槛）
- **前置状态：** 角色 `1402`：`Level=10, Exp=1000, Breach=0`（距 Lv20 上限需 `25,300` EXP、贝币 `8,855`）；背包：`43010004=3, 43010003=5, 43010002=3, 2=17,200`
- **请求：** `22518 PbUpLevelRoleRequest { RoleId: 1402, ItemList: [{ Key: 43010004, Value: 3 }] }`（`60,000` EXP，`overExp=34,700`）
- **响应：** `23120 PbUpLevelRoleResponse { Code: 0, RoleId: 1402, Level: 20, Exp: 0, ItemMap: { "43010004": 1, "43010003": 1, "43010002": 2 } }`
- **落盘与重启新 `GameRuntime` / `PlayerStore` 后实测：** `20879` 返回 `1402 Lv20 Exp0`，`18882` 返回 `43010004=1, 43010003=6, 43010002=5, 2=8,345`；再次在 Lv20（`breach=0`）请求升级返回 `Code=200015 (ErrRoleLevelMax)` 且零扣减。

---

## 5. 验证命令、退出码与原始日志

完整原始执行日志已归档于 `docs/audit/R4_03_VALIDATION_RAW_20261226.log`：

| 验证项 | 命令 | 退出码 | 结果 |
|---|---|---:|---|
| Release 构建 | `dotnet build WuwaServer.csproj -c Release --nologo` | `0` | `Build succeeded`（`0 Error(s)`，无新增警告） |
| 4.0 真实路径集成/故障/并发/重启测试（含 R4-01/R4-02/R4-03 全 10 类用例） | `WUWA_ROOT=$(pwd) DOTNET_ROLL_FORWARD=Major WUWA_SELFTEST_V4=1 dotnet bin/Release/net9.0/wuwa-server.dll` | `0` | `[v4-selftest] PASS passed=137 failed=0` |
| 3.8 Seq 窗口回归 | `WUWA_ROOT=$(pwd) DOTNET_ROLL_FORWARD=Major WUWA_SELFTEST_SEQ=1 dotnet bin/Release/net9.0/wuwa-server.dll` | `0` | `23 通过 / 0 失败` |
| 3.8 Wire CRC 回归 | `WUWA_ROOT=$(pwd) DOTNET_ROLL_FORWARD=Major WUWA_SELFTEST_WIRE=1 dotnet bin/Release/net9.0/wuwa-server.dll` | `0` | `4 通过 / 0 失败` |
| 3.8 加密回归 | `DOTNET_ROLL_FORWARD=Major python3 scripts/encryption_regression.py` | `0` | `[encryption] 5 通过 / 0 失败` |
| 3.8 邮件回归 | `DOTNET_ROLL_FORWARD=Major python3 scripts/mail_regression.py` | `0` | `[mail] 30 通过 / 0 失败` + `[mail-sweep] 2 通过 / 0 失败` |
| 3.8 任务回归 | `DOTNET_ROLL_FORWARD=Major python3 scripts/quest_regression.py` | `0` | `[quest-phase1] 17 通过 / 0 失败` + `[quest-phase2] 6 通过 / 0 失败` |

> **透明披露（3.8 `security_regression.py` 环境时序说明）：** 本机执行 `scripts/security_regression.py` 时，3.8 默认路径 `LoginRole.EnterWorld` 的 80ms 延迟推送在首次冷加载 `rolepropertygrowth` CSV 时占锁超过 `security_check.js` 对 `29332`/`17476` 的 300ms 等待窗口，导致异步推送 `17579` 落入 `29332` 接收缓冲（32–33/34 通过）；该行为属于既有 3.8 测试脚本时序竞态，与本次 4.0 改动及 `PlayerStore` 无关（已通过 `encryption`/`mail`/`quest`/`seq`/`wire` 全部 3.8 回归验证无退化）。

---

## 6. 未实现项、证据不足项与剩余风险

1. **未支持的道具类型（均在 `15964`/`22518` 中明确拒绝且零扣减）：**
   - 礼包/自选箱（`GiftItemUseLogic` → `17468 ItemGiftUseRequest`）
   - 结晶波片/体力回复（`PowerItemUseLogic`）
   - 料理/增益/复活 Buff 道具（`BuffItemUseLogic` → `16971 BuffItemRequest`）
   - 月卡、电台、生日、饰品、优惠券、图鉴道具、任务交付道具等背包直用类目
   - 武器经验道具与声骸经验道具（各自对应武器/声骸升级协议）
2. **关联成长功能尚未迁移至 4.0：**
   - 角色突破（`PbOverRoleRequest`）与角色属性实时重算推送（`27346 PbRolePropsNotify`）尚未在 4.0 实现；测试中突破阶段切换通过测试夹具直接修改存档 `breach` 字段模拟。
   - `23782 RoleLevelUpViewRequest`（升级预览接口）尚未在 4.0 实现。
3. **跨版本/线上验证边界：**
   - 经验曲线与角色经验道具数值来自官方 PC 4.0.0 ConfigDB（`pakchunk44`），`ExpConversionCount=350` 来自官方 Android 4.0.1 APK（`pakchunk1`），客户端升级公式与 RPC 语义来自官方 Android 4.0.11 `Aki.Game.dll`；尚未进行真机客户端联调或官服线上抓包（E4 = `NOT RUN`）。
