# R4-02 独立审计报告：角色创建原子性

- 审计对象：`upgrade/wuwa-4.0-live`
- 被审实现 commit：`406408620a1d7df3f0315157ee1899dfb468b99b`
- 运行验证记录 commit：`db20795ea621203600bfb9c60b5bda1473703502`
- 审计日期：2026-12-26
- 范围：仅 handler 101 / PlayerStore 建角原子性、相关 Store 逻辑及聚焦测试；不审计 4.0 官服 starter grant 数值真实性。

## 结论

**审计通过（R4-02 scoped acceptance），附验证环境限定。**

实现解决了原先的关键不一致：不再先把基础玩家和索引写入，再由 handler 补 starter grants 并二次保存。当前流程先在 Store 锁内做 name/account 检查并构造完整玩家，预留并持久化 next ID，原子写入完整玩家 JSON，成功后才发布内存索引。失败路径没有留下可查询的半成品玩家文件或 account/name 索引。

此结论不代表鸣潮 4.0 LIVE 官服行为整体还原完成，也不代表真实客户端 E2E 已通过。

## 代码审查依据

### 1. 原子提交及索引可发现性

`src/Store.cs` 的 `TryCreateInitialized`：
- name 唯一检查、账号唯一检查、ID 分配、initializer、ID metadata 持久化、玩家 Save、索引 Publish 均在同一个 `_gate` 临界区。
- 玩家 Save 成功前未发布 `_byId/_byName/_byAccount`。
- starter initializer 在任何持久化 mutation 前执行；异常返回 `InitializationFailed`。
- 玩家 JSON 写入仍采用既有 `Save` 的 temp-file + `File.Move(tmp, path, true)` 替换方式。
- Save 失败后保留已提交的 next ID reservation，形成可接受的 ID 空洞；LoadAll 以 max saved ID 和 persisted next ID 的最大值恢复，避免回退/碰撞。
- 失败 Save 清理该次临时文件；启动清理残留 player/next-id temp files。

### 2. 3.8 main 复用审查

对比 main 基线 `413e2df137677ab26b96f22f197a65d85777a3a5`：
- 复用 `PlayerStore.NewPlayer` 数据结构、`Save` 原子替换模式、`LoadAll` 文件扫描重建索引/next-ID恢复方式、Store `_gate` 锁模式。
- 3.8 `PlayerStore.Create` 原本先发布索引，再持久化 next ID 和基础玩家；3.8 handler 101 随后加 starter grants、再 Save。该双阶段流程不能满足 R4-02 原子建角，4.0 采取直接必要的适配而非重构通用存档模型。
- 3.8 QuestService 的 snapshot/RestorePlayer 只回滚内存 JsonObject，不撤销已落盘的 player file 或已发布索引，不能作为建角原子性方案。
- 具体复用证据及方法清单见 `docs/audit/R4_02_REUSE_AND_DESIGN.md`。

### 3. 变更范围

被审 commit 改动 4 个文件：
- `docs/audit/R4_02_REUSE_AND_DESIGN.md`（新增）
- `src/Services/ProtocolV4Service.cs`
- `src/Store.cs`
- `src/V4SelfTest.cs`

未发现 handler 105/15964、协议定义、配置或 main 分支的修改。starter grant 的现有代码值保持不变。

## 验证记录审阅

DeepSeek 提交的原始日志：`docs/audit/R4_02_VALIDATION_RAW_20261226.log`，测试目标 SHA 与被审实现 SHA 一致。

| 验证项 | 日志结果 |
|---|---:|
| Release build | exit 0；9 warnings / 0 errors |
| `WUWA_SELFTEST_V4=1` | 78 passed / 0 failed；exit 0 |
| Seq selftest | 23 passed / 0 failed；exit 0 |
| Wire CRC selftest | 4 passed / 0 failed；exit 0 |
| Security regression | 34 passed / 0 failed；exit 0 |
| Encryption regression | 5 passed / 0 failed；exit 0 |

R4-02 自测覆盖 pre-write Save failure、temp写入后/atomic move前的 commit failure、next_id metadata failure、starter initializer exception、失败后新 Store 重启发现检查、ID gap 安全重试、成功完整 starter save、重复 name/account、各 8 路同账号及同名并发、启动 temp cleanup。对应断言同时检查文件和 Store 的内存/索引状态。

## 限定与剩余风险

1. 运行验证来自 DeepSeek 提交的原始日志；本次审计独立审阅了代码、日志、提交 SHA 和变更范围，但未在本审计环境重新 checkout 并执行相同运行命令。
2. 验证环境为 Android aarch64 / Ubuntu proot，运行时对本地 `libhostpolicy.so` 做了环境 workaround；日志声明仓库代码未受该 patch 修改。该环境资格应保留在验证证据中。
3. 这些 failure injection 验证逻辑中断/异常路径，不等价于断电级持久性验证（如 OS/设备缓存、目录/文件 fsync 语义），也不等价于真实 4.0 客户端建角 E2E。
4. 并发测试覆盖单个 PlayerStore 实例内部并发请求；未覆盖多个独立 PlayerStore 实例/多进程同时共享同一存档目录。当前 server 的常规运行假设是单一 Store 实例。
5. 本任务不验证 starter grants 对 4.0 LIVE 官服的数值准确性。

## 验收判断

在任务定义的范围和已提交的 failure-injection/restart 测试边界内，关键原子性要求、3.8 复用审查及 scope gate 均满足。**R4-02 可标记 scoped accepted；不要据此宣称 4.0 LIVE 还原完成或已通过真实客户端 E2E。**
