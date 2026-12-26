# R4-02 3.8 复用审计与原子建角设计

任务：`docs/DEEPSEEK_TASK_R4_02_CHARACTER_CREATION_ATOMICITY.md`
分支：`upgrade/wuwa-4.0-live`

## 1. 3.8 `main` 复用审计

审计的 `main` commit：`413e2df137677ab26b96f22f197a65d85777a3a5`。

### `src/Store.cs`

复核方法：`LoadAll`、`PersistNextId`、`NewPlayer`、`Create`、`Save`、索引查找。

- **复用：** `NewPlayer` 的玩家 JSON 结构；`Save` 的 `File.WriteAllText(tmp) + File.Move(tmp, path, true)` 临时文件加原子替换模式；`LoadAll` 从 `*.json` 重建 `_byId/_byName/_byAccount` 及由 `maxId + 1` 推导 `_nextId` 的恢复方式；以 `_gate` 保护 Store 内存状态的锁模型。
- **未原样复用：** 3.8 `Create`（约 175-193 行）先发布 `_byId/_byName/_byAccount`、先持久化 `next_id.txt`，最后调用 `Save` 且忽略返回值。此时玩家 JSON 仅为基础玩家；starter grants 由 101 handler 随后修改并再次 `Save`。因此最终 `Save` 失败会留下可发现的空角色存档/账号索引；这不是原子建角，4.0 不能原样复用。
- **新增 `TryCreateInitialized` 的证据：** 需要在同一个 `_gate` 临界区内完成“检查名字/账号 → 分配 ID → 初始化完整角色 → 原子写玩家文件 → 最后发布索引”，并在失败时保留可证明安全的 ID 状态。该语义在 3.8 `Create + Save` 中不存在。

### `src/Services/LoginRole.cs`（3.8 101 handler）

复核位置：约 85-145 行。

- **复用：** starter grant 的参数与构造方式保持不变：角色 `1402`，道具 `50001×100`、`50002×100`、`50003×1000`、`2×20000`，武器 `21010013`（Lv1，Lv/Exp/Breach/Refine 初值不变）。
- **未原样复用：** 3.8 在 handler 内先 `NameExists/FindByAccount` 预检（约 101-110 行），再 `Store.Create`（约 111 行），之后才加 starter grants 并 `Save`（约 117-138 行）。名字/账号检查在 Store 锁外，且“基础玩家落盘”和“完整角色落盘”是两次写入。4.0 改为把 starter grants 作为 `TryCreateInitialized` 的初始化回调，在同一个 Store 锁内统一提交。
- 4.0 handler 原有“一账号一角色”在 4.0 下始终成立；本任务保持该约束，并传 `uniqueAccount=true` 让 Store 原子检查。

### `src/Services/QuestService.cs`

复核方法：`RestorePlayer`、`Commit`（约 814-825 行），以及 handler 中的 `snapshot = p.DeepClone()` → `Commit` 模式。

- **复用：** 内存快照回滚模式（R4-01 的 101/105/15964 也采用了同类模式）。
- **局限：** 快照只恢复 `JsonObject`，不删除已经持久化的基础玩家文件，也不撤销 `_byAccount/_byName` 发布；仅靠该模式不能实现 R4-02 要求的持久化原子建角。

## 2. 4.0 实现

`PlayerStore.TryCreateInitialized`：

1. 在 `_gate` 内检查名字重复（`NameTaken`）和 `uniqueAccount` 下的账号已有角色（`AccountExists`）。
2. 从当前 `_nextId` 起跳过已存在文件/缓存 ID，构造 `NewPlayer`；尚未发布任何索引。
3. 在同一个锁内执行 starter 初始化回调，生成完整角色对象。
4. 先把 `_nextId = id + 1` 原子写入 `next_id.txt`（`TryPersistNextId`）；失败则回滚内存 `_nextId` 并返回 `IdPersistFailed`，没有玩家文件/索引变更。
5. 调用既有原子 `Save` 写入完整玩家 JSON；失败返回 `SaveFailed`，保留已经持久化的 `next_id` 分配（允许 ID 空洞）。
6. 玩家文件提交成功后才 `PublishUnlocked` 发布 `_byId/_byName/_byAccount`，最后返回 `Created`。

**ID 空洞说明：** 分配先持久化于玩家文件提交；若玩家文件 `Save` 失败或进程在两者之间中断，`next_id.txt` 会领先于文件，产生未使用 ID 空洞。`LoadAll` 会取 `max(maxId+1, persisted next_id)`，因此重启后不会回退、不会与已有存档碰撞、也不会复用已有 ID；未分配的失败 ID 可被后续重启后的创建安全使用。`PlayerStore.LoadAll` 启动时清理 `*.json.*.tmp` 与 `next_id.txt.tmp` 遗留临时文件。

## 3. 失败注入与测试对应

V4 自测 `WUWA_SELFTEST_V4=1` 覆盖：

- 101/主测试：最终 Save 失败不再留下基础玩家或索引。
- pre-write Save 失败：`SaveFault`；无玩家文件/index，`next_id` 保留为空洞；重启后新 Store 不可发现半成品；新 Store 以预留 ID 创建不碰撞。
- commit 阶段失败：`SaveCommitFault` 在临时文件写入后、原子 move 前抛错；无玩家文件/临时文件/index；重启后无半成品；重试以预留 ID 完整创建。
- ID 元数据持久化失败：`NextIdFault`；无玩家文件/index，`next_id.txt` 不变，重启无半成品；重试无空洞成功。
- starter 初始化失败：初始化回调抛异常；无玩家文件/索引/`next_id` 变更；重启无半成品；下一次创建复用未分配 ID。
- 并发同账号与并发同名：各 8 路，`TryCreateInitialized` 在 `_gate` 内原子检查，恰好 1 个成功、其余正确失败、落盘 1 个玩家。
- 正常路径：完整 starter 角色/道具/武器落盘、重启后可由账号/名字查找。
- 启动临时文件清理。

**能在 pre-fix 7f09aa0 上失败的测试：** `R4-02 101 Save failure leaves no base/partial player or account/name index; ID is reserved as documented gap`（以及 pre-write/commit 两个版本）。旧实现先 `Store.Create` 落盘基础玩家并发布 `_byAccount`，再在 starter 初始化后的第二次 `Save` 失败；因此旧代码中 `FindByAccount` 非空、基础 `100000001.json`/`100000002.json` 存在，而测试断言要求两者均不存在。并发同账号测试也覆盖了旧 handler 在 Store 锁外预检账号的竞态风险。
