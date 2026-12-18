# 3.8 LIVE 审计报告（第 1–13 轮）整改记录

基线：`0a59bec48c44777ba5d9b2d13e4a610a9b3287ce`（附件 `wuwa_server_3_8_live_audit_report_rounds_01_13.docx`）。
本文件只记录**已由源码 + 本次复跑测试确认**的改动；未列出的报告问题仍处于待整改/待官方证据确认状态。官方规则仍待 3.8 客户端/数据证据，不把仓库测试记录当作官服一致性证明。

## 本轮已修复

| 问题 | 改动 | 验证 |
|---|---|---|
| NET-01 解码失败被当成空对象派发 | `GameLink.OnFrame` 解码失败发送 `TYPE_EXCEPTION` 帧（原 rpcId，message=`decode error`），不再进入 handler | `security_check.js`：畸形 protobuf 收到 Exception 帧（31 项回归新增 4 项） |
| NET-02 缺少 Seq 防重放 | `Session.AcceptSeq` 64 帧滑动窗口记录已处理 seq，拒绝重复/过旧请求（处理 int32 回绕）；`GameLink.ReplayRejected` 计数 | 同 seq 发送两次 22643 只收到 1 个响应 |
| NET-05/06 登录默认共享身份 | `/api/login` 现在要求 `userId`（缺失返回 `code=1`）；`userName` 缺省使用 `userId`，不再默认 `100000001`/`dev`。外部账号票据链仍未实现 | 安全回归新增断言 |
| NET-09 未注册 handler 无拒绝响应 | `Dispatcher` 未找到 handler 或 handler 抛异常时发送 `TYPE_EXCEPTION`（`unhandled request` / `handler error`） | 随 NET-01 验证路径 |
| NET-11 管理发信未检查保存结果 | `/admin/mail/send` 在 `Store.Save` 失败时返回 HTTP 500 + `code=500`，且不推送新邮件 | 源码检查；邮件回归通过 |
| QUEST-01/02/21 任务节点/根节点校验 | 21759/17608 校验任务状态必须为进行中、节点父节点存在且处于激活状态；`StartTree` 在 RootId 缺失时不创建任务树并记录告警 | `quest_regression.py` 17/17 + 6/6 通过 |
| QUEST-03 未知节点类型默认成功 | 未知类型节点改为失败结算并输出 WARN（不再默认 `CompleteNode(true)`） | 同上 |
| QUEST-04 存档失败仍成功（部分） | 21759/17608 在变更前快照玩家状态；`Store.Save` 失败时恢复快照、返回错误码 `BEs/Q4n=1` 且不推送 | 同上 |

## 仍未解决（报告中其余问题）

- **NET-03/04/07/08/10**：AES-ECB+XOR 无 AEAD、零 CRC 默认策略、同账号多 token/多会话、KCP 建立前认证、1324 个骨架默认响应/字段回显的假成功（骨架清单与真实业务清单分离尚未落地）。
- **QUEST-17/18/19/20**：空奖励包仍可完成任务、溢出邮件失败无补偿队列、ConditionSelector 无匹配回退首子节点、Sequence 按 NodeId 排序未证官服；其它任务接口的 Save 检查尚未统一铺开。
- **ECON/INV/MAIL/ROLE/WEAPON/ECHO/GACHA/SHOP/COMBAT/EVENT/STAMINA/ACHIEVE/COLLECTION/EXPLORE**：报告列出的成本硬编码、最终属性聚合、原子事务、抽卡规则、战斗状态机、活动/体力/成就/探索闭环等均保留为待整改。
- **配置**：运行时版本/哈希校验、重复表审计清单、严格 CSV 校验仍待做；drop 奖励专项已在本轮之前单独复核（`docs/DROP_REWARD_AUDIT.md`，40/40 测试）。
- **测试性质**：仓库脚本重跑属于本机隔离动态验证，仍非官方客户端对照，不能据此宣称 3.8 LIVE 官服一致。
