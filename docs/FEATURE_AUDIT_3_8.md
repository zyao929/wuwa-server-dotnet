# 鸣潮 3.8 LIVE 全项目行为一致性审计（当前 HEAD：24e4f6d 之后第二轮整改）

> 审计基准：目标版本严格为 3.8 LIVE；Zigrika `lts` 只作为上游参考，不自动视为官服行为；4.0 BETA 不作为规则依据。
> 本报告为**源码静态审查 + 本机隔离动态回归**，没有连接真实 3.8 LIVE 客户端，也没有官方服抓包样本；因此凡“官方行为”列只记录能从官方 3.8 客户端 JS / 官方配表 / 协议 Schema 直接证明的部分，其余均标注“待官方验证”。
> 数据化清单见 `data/feature_audit_3_8.json`，口径校验脚本 `scripts/feature_audit.py`。

## 一、量化统计（明确分母）

| 指标 | 数量 | 分母/口径 |
|---|---:|---|
| 协议请求/响应映射（netdef） | 1324 | 1324 个 requestId |
| 运行时注册的 handler 条目总数 | 1324 | 102 dedicated + 1222 skeleton fallback（Dispatcher 字典最终大小） |
| 有专门 C# handler 的协议 ID | **102** | 100 个字面量 d.Register + 2 个循环注册（15779/26395） |
| 仅骨架/默认/回显的协议 ID | **1222** | 1324 − 102 |
| 102 个 dedicated handler 中真正读写业务状态的 | **84** | A+B+C = 0+33+51 |
| 102 个 dedicated 中仅接口/空响应/固定成功/单字段 D | **18** | D=18 |
| A：官方证据确认一致 | **0** | dedicated 分母 102；全协议分母 1324 => 0 |
| B：部分一致 | **33** | 占 dedicated 32.35%，占全部协议 2.49% |
| C：自行模拟/硬编码/简化实现 | **51** | 占 dedicated 50.00% |
| D：接口存在、业务未实现（dedicated） | **18** | 占 dedicated 17.65% |
| D：纯骨架（skeleton-only） | **1222** | 占全部协议 92.30% |
| D 合计 | **1240** | 18 + 1222，占全部协议 93.66% |
| E：证据不足无法判断 | **0** | 每个 dedicated 当前实现都可读并已归入 B/C/D；官方规则缺口逐项列入，不使用 E 稀释分类 |
| 当前可认定为 3.8 LIVE 官服一致的功能比例 | **0.00%** | A/102 = 0/102；A/1324 = 0/1324 |

补充口径：
- “真正实现业务逻辑的处理器数量”：102 个 dedicated handler（其中 84 个含非 D 状态/数据业务；18 个虽 dedicated 但只返回固定码/单字段/空字段）。
- “只有部分业务逻辑”：B=33（核心有官方配置/协议依据，但环节不完整）；C=51 是能运行的简化/模拟业务，不能算官服一致。
- “纯骨架/空响应/默认成功/字段回显”：1222 个 skeleton + 18 个 dedicated D = 1240 个协议 ID。
- **B/C/D/E 均不计入“已实现官服一致”**。所有测试通过数都只是测试数量，不等于官服一致功能数。

## 二、证据等级与限制

- **官方客户端数据（3.8）**：`client38` 中配置类与协议 JS（如 `DropPackage.js`、`Net.js`、`QuestController.js`、`GeneralLogicTree/*`、`AwakeAndLoadEntityNode.js`、`QuestFailedBehaviorNode.js`），以及官方表 Schema/CSV。用于确认字段、状态位、枚举、客户端触发条件、任务/奖励表。
- **官方配表数据**：`Tables/db_*` 与 `db_drop.db`；表存在/字段存在不等于业务规则已实现。
- **上游 Zigrika lts**：仅作结构参考，本次未把任何上游代码自动判为官服一致。
- **当前 C# 源码**：逐 handler 阅读 `src/Services/*.cs`。
- **仓库测试/本次动态验证**：本次实跑了构建、Seq/Wire 自测、安全/任务/存档失败/加密/邮件/并发/掉落审计/原协议链路；仍不是官方客户端对照。

## 三、逐领域审计（回答 3.8 规则 / C# 行为 / 配置 / 模拟点 / 闭环 / 差异 / 测试 / 是否一致）

### 3.1 登录、账号身份、会话、协议、消息分发（dedicated：14；B4 C1 D1 + role 8 另列）
- **3.8 规则证据**：客户端 `Core/Net/Net.js` `OX()`（请求 Seq 从 1 递增，Int32Max 回绕到 1）、`SetEnType(2,111/112)`（加密握手）、`Connect(..., DisableCrc)`（CRC 开关）；协议 `netdef.json` 给出 1324 对请求/响应 ID；111/112 的 `h5n/Z4n` 与 103/104/105/106/107/108 字段来自官方协议 Schema。官方登录账号票据流程没有在本仓库实现，也没有官方抓包。
- **当前 C# 行为/位置**：`src/Services/LoginRole.cs`；`src/Net.cs`（GameLink/Dispatcher/Session）；`src/HttpServer.cs`；`src/Wire.cs`。111 发随机 32 字节 key + h5n；103 按 token 绑定 accountId 查角色；105/107 校验会话账户/角色并推送邮件、任务快照；`/api/login` 为自定义 HTTP 入口。
- **模拟/硬编码**：`/api/login` 默认信任客户端 userId（可选 HMAC 为自定义模式）；创建角色 101 初始角色 1402/物品 50001/50002/50003/2 等硬编码；`1650` 空 handler；`103` token 存储/无效 token 错误码为自定义实现；`111` key 生命周期未证；`105/107` 的推送内容受未完成系统影响。
- **闭环**：登录/建角/进世界有响应与 Save，但多数 handler 未检查 Save；消息分发默认严格骨架会把 1222 个未实现请求返回 Exception（不再假成功）。
- **差异/未知**：官方账号认证/登录票据、111 key 协商的官方服务端语义、真实客户端重连 Seq 重发窗口均待验证；101/部分密钥值来自自定义。
- **本次测试**：`security_regression.py` 34/34、`encryption_regression.py` 5/5、`login_hmac_regression.py` 8/8、`WUWA_SELFTEST_SEQ=1` 23/23、`WUWA_SELFTEST_WIRE=1` 4/4、原协议链路 enter-world 18/0。
- **3.8 LIVE 一致？** 否；登录/握手/进世界为 B，建角与身份后端为 C。

### 3.2 角色创建、升级、突破、技能、共鸣链、最终属性（8 个）
- **3.8 规则证据**：`Tables/db_role/*`（roleinfo/baseproperty/rolepropertygrowth/rolelevelconsume/roleexpitem/rolebreach 等）与客户端角色界面/协议；但升级/突破/技能/共鸣链的具体数值公式必须来自官方表或官方行为；`RoleAttrPairs` 官方完整公式（技能/武器/声骸/共鸣链/Buff 聚合）未找到完整直接证据。
- **当前 C# 位置**：`LoginRole.cs` RoleService（101 建角，29438/22437/22639/29283 读取，17152/25868/17360/17339 修改）；属性在 `src/Services/Util.cs` `RoleAttrPairs`。
- **配置/模拟**：17360 读角色经验表（B）；其余：突破 `nextLv*5000`、技能上限 10 与 `100*(lv+1)`、技能点=等级、共鸣链 `50003*1000*(chain+1)`、max6 全部硬编码（C）；29283 只做 base*growth，不含武器/声骸/技能/共鸣链/Buff；22437/22639/29438 字段裁剪/空数组；101 初始物品硬编码。
- **闭环**：17152/25868/17360/17339 有扣材料与写角色，但 Save 返回值全部未检查；无并发事务/回滚；角色升级路径没有奖励/推送完整闭环证据。
- **差异**：硬编码成本可能直接违背官服数值；最终属性缺少多项加成；技能树/共鸣链效果未执行；已读列表字段不完整。**待证据**：3.8 `rolelevelconsume/rolebreach/skill/chain` 官方表及公式、官方属性聚合规则、角色创建初始奖励表。
- **测试**：`test_role_chain.js` 10/0、security 部分断言（29438 基础属性）只证明当前代码行为。
- **一致？** 仅 17360 为 B（表驱动部分）；其余 C；无 A。

### 3.3 武器（8 个）
- **证据**：官方表 `weaponconf/weaponlevel/weaponexpitem/weaponbreach/weaponreson` 及协议字段；官方突破材料/调谐/皮肤规则未完整。
- **C#**：`WeaponService.cs`；19242 升级读 level/exp 表，16833 突破读 breach，17476 调谐读 reson，21385 装备；16426/25017/28824 皮肤；18527 交互。
- **模拟点**：19242 跳过未知经验材料；16833 只检查金币/材料不完整；17476 先扣材料后检查金币（部分扣除 bug）；18527 固定成功；皮肤/装备用自定义 `weaponSkin`/slot0→1 映射；全部 Save 未检查。
- **闭环**：有角色/武器/金币/材料校验与状态修改，但突破阶段/材料校验与 Save 失败回滚不完整；无推送验证。
- **差异/待证据**：官方武器突破/调谐公式及材料配置、装备槽位语义、皮肤归属规则。
- **测试**：`test_weapon_chain` 相关回归在原协议链路中通过；安全 25666/17476 断言通过；仅证明当前代码。
- **一致？** B4（19242/16833/17476/21385），C3，D1；无 A。

### 3.4 声骸（18 个）
- **证据**：官方表 `db_phantom/*`（phantominfo/phantomlevel/phantommainproperty/phantomsubproperty/phantomcustomizeitem 等）与协议；客户端声骸词条权重/锁定/精炼规则未完整提取。
- **C#**：`PhantomService.cs`；25666 表驱动升级（B）；25608 装备；25130 自动装备；25622/17121/21223 洗练使用 `Random.Shared`（C）；27747/26204/27203 简化标记/计数；22400/27489/20817 皮肤；其余管理/礼赠简化。
- **模拟点**：主/副词条随机无权重、稀有度/槽位/去重/数值/锁定规则缺失；洗练成本常量；精炼/鉴定只改计数；17463 回退 `rarity*10`；27251 存任意 blob；29403 返回全部声骸；全部 Save 未检查。
- **闭环**：有消耗材料/修改声骸/响应，但多数关键结果随机模拟，无官方掉落/属性聚合/精炼转换完整链。
- **测试**：`test_inventory_chain`、`test_core_domains`（声骸列表）与安全回归部分断言；本次未针对所有声骸接口逐项动态测。
- **一致？** B5（25666/25608/22400/27489/20817），C13；无 A。

### 3.5 背包、物品使用、销毁、兑换（15 个）
- **证据**：`iteminfo` 表（MaxStackableNum 等）与协议；使用效果执行器/兑换成本表在官方客户端数据中缺失（`itemexchangecontent` 有兑换内容但成本需其它数据/服务端）。
- **C#**：`InventoryService.cs`；17423/22706 真读存档（B）；16256 读 itemexchangecontent（B）；16929 依赖自定义 `data/exchange_costs.json`（C）；15211 只扣物品无效果执行（C）；26576/17570 销毁启发式（C）；25405 取前 30 项（C）；28901/24954/17597 字段裁剪（C）；21324/15779/26395/29332 固定码（D）。
- **模拟点**：BagAdd 截断到 MaxStackableNum、无多堆叠/溢出补偿；BagSpend 可能部分扣；uniqId 使用随机数；使用/销毁/兑换非原子；全部 Save 未检查。
- **闭环**：背包读取真实，消耗/发货链路多为局部修改，缺官方效果/成本/事务；无奖励推送一致性。
- **差异/待证据**：物品效果执行器、官方兑换成本表、批量销毁官方规则、堆叠/溢出规则、购买/使用原子性。
- **测试**：安全回归 15211/16929/29332 断言、原 inventory/core-domains 链路；通过数不代表官服一致。
- **一致？** B3，C8，D4；无 A。

### 3.6 抽卡、卡池、概率、保底、UP、四星机制、历史、重复角色补偿（4 个）
- **证据**：客户端 `gachaviewinfo`/协议字段（池展示、抽卡请求/响应）可确认；但概率曲线、80 保底、UP 规则、四星机制、各池独立状态、时间窗需 3.8 官方数据/行为。当前 `PROB_TEXT` 文本只能作线索。
- **C#**：`GachaService.cs`：25069 信息返回自建 `Pools38` 硬编码池列表+日期窗；21264 `lvs=[]`（D）；29160 只存 lastPoolId（D）；19232 抽卡硬编码 5★/4★概率、保底、`UP_CHANCE=0.5`、四星全局候选、无四星 UP、池状态按 poolId 自建、Save 未检查、扣票/发货/发历史非原子。
- **模拟点**：几乎全套规则硬编码/模拟（C）；官方池 ID/UP 列表/时间窗/概率未由 3.8 数据证明；重复角色仅升链或满链给 50003×20（固定值）。
- **测试**：安全回归验证多个池抽取/扣票/过期池，原 core-domains 卡池 24 等；仅证明当前逻辑。
- **一致？** C2、D2；无 A/B。

### 3.7 商店、商品价格、限购、货币、商品发放（4 个）
- **证据**：官方 `shopfixed` 表（ShopId/ItemId/ItemNum/LimitNum/价格字段等）；每日重置时区/周期无官方 3.8 行为证明。
- **C#**：`ShopService`（`ShopSocialWorld.cs`）：29540/17187 读取 tagged shops；28078 购买校验商品/数量/货币/限购并发货；22235 月卡只读自定义状态（D）。
- **模拟/缺口**：UTC 日期重置日限购（官方时区待验证）；重复角色购买补偿仅部分；Save 失败仍可能响应成功；货币扣款/发货非原子；月卡购买/每日领取未实现；商品列表字段映射部分不完整。
- **测试**：`test_shop_chain` 9/0、安全回归商店价格/扣费断言；当前隔离动态验证。
- **一致？** B3、D1；无 A。

### 3.8 邮件、附件领取、过期、删除、收藏（4 个）
- **证据**：客户端邮件协议状态位（bit0 已读/bit1 已领/bit2 收藏）与错误码、`MailController` 客户端逻辑；官方邮件模板/上限/过期策略表未完整取得。
- **C#**：`MailService.cs`：20227 已读、15409 附件领取（全量预检/容量模拟/失败回滚在内存预检）、20816 收藏、23960 删除；过期扫描推送 29079；全部 Save 未检查返回值。
- **模拟/缺口**：`mail_config.json`（mailSize=1000/favoriteSize=100/takeLimit=100）为自定义值；mail_templates 由 multitext `Mail_*` 模板生成；附件发放用 `BagAdd` 有堆叠截断；Save 失败不回滚；跨玩家/并发锁仅调用者 Gate 范围未完全审计。
- **测试**：`mail_regression.py` 30/30 + 2/2 覆盖读写/收藏/领取/过期/匹配错误码；仅本机协议客户端。
- **一致？** B4（核心协议/状态位有官方客户端依据，配置值/事务/部分错误路径待验证）；无 A。

### 3.9 任务、任务树、节点状态、前置条件、奖励（16 个）
- **证据**：官方 `questdata.csv`（1930 条）、`questnodedata.csv`（27157 节点）、`drop_rewards.json` 的 `DropPreview` 固定奖励；客户端 `QuestController.js`/`GeneralLogicTree/*` 推送/请求字段、`AwakeAndLoadEntityNode.js`、`QuestFailedBehaviorNode.js`、错误码枚举；任务节点树真实语义（Sequence/ParallelSelect/AlwaysFalse/Action/WaitUntilTrue/Repeater/ConditionSelector）仍有近似实现。
- **C#**：`QuestService.cs`；21759/17608 提交节点（含父/状态/类型校验与保存回滚）；26774/25878 追踪（25878 已修官方 LM0 字段）；16174/15853/25258 专注；23749 deter（C）；28280 红点（C）；27030 放弃（B）；15909 QuestFailed 节点上报（C，已改成 QuestFailed 校验/保存回滚）；5 个固定成功 D（17217/19428/23000/29936/18051）。
- **模拟/简化**：`ProvideCondition` 中 ExploreLevel/OpenDate/PreLevelPlay/SystemState/PreDungeon/Gender 宽松为 true；PreQuest/PreChildQuest/Item 严格；Action 只记录不执行；WaitUntilTrue 不周期重估；Repeater 不循环；Sequence 按 NodeId 排序；ConditionSelector 无匹配回退首子节点；AlwaysFalse/ParallelSelect 近似；17608 未强制 Condition.Type=AwakeAndLoadEntity；15909 的 g9n 服务端效果待验证；空奖励包（1319 个 drop package 候选链未确认）仍可能完成不发奖；奖励溢出邮件失败只日志。
- **闭环**：本轮已为全部有状态修改任务接口加 Save 失败快照回滚与响应/推送后置；但 `17217/19428/23000/29936/18051` 无状态；奖励分组链路未确认；节点引擎近似。
- **测试**：`quest_regression.py` 17/17 + 6/6；`quest_save_failure_regression.py` 27/27（覆盖 25258/21759/17608/15909/26774/25878/16174/15853/23749/28280/27030 存档失败回滚与重试；15909 类型/缺失节点/缺失树错误）；仅本机协议客户端。
- **一致？** B8、C3、D5；无 A；主任务固定预览奖励有官方表证据，但任务引擎/条件不能认定 A。

### 3.10 世界地图、区域、传送、探索进度（8 个）
- **证据**：协议字段与部分 `exploreprogress` 表；区域解锁/坐标合法性/探索率公式/传送语义无官方客户端行为证据（官方 `area`/场景状态未完整接入）。
- **C#**：`WorldService`（`ShopSocialWorld.cs`）：22643 读 sceneId（B）；22737 任意 areaId 写入；17907 只计数；19745 置原点；16184 Sps=false/OPs=键数；27457 信任客户端位置与角色；23144 队伍数组仅长度<=10；27225 空数组（D）。
- **模拟/缺口**：位置/区域/阵容客户端可伪造；无区域存在/解锁/碰撞/速度校验；探索率非官方公式；导航空；Save 未检查；无事件记录。
- **测试**：原 `test_world_chain` 7/0、安全回归场景 22643；只证明当前逻辑。
- **一致？** B1、C6、D1；无 A。

### 3.11 副本进入、战斗、通关、结算、奖励（5 个）
- **证据**：官方 `instancedungeon` 表的场景/奖励相关 ID 可读，但真实战斗/胜利/体力/次数/掉落规则未接；官方掉落链（dropgroup/dropunit）与副本奖励关系未确认（见 `DROP_REWARD_AUDIT.md`）。
- **C#**：`CombatService`（`ShopSocialWorld.cs`）：17415 只检查 config ID、写 curInstId；25904 只验进入+300ms 冷却就随机从全局 `dropunit.json` 抽 5/3 个物品、随机评分 2250..4249；18872 仅清 curInstId；20682 固定成功/返回当前 instId（D）；25485 记录 claimed 无实际发奖（C）。
- **模拟/缺口**：无战斗/击杀/目标完成/评分公式/体力/解锁/次数/队伍；奖励随机非副本配置；无 Save 检查/回滚。
- **测试**：`test_dungeon_chain.js` 5/0、安全回归 25904 未进入副本；只证明当前逻辑。
- **一致？** C4、D1；无 A/B。

### 3.12 好友、聊天、社交、战令等（6 个）
- **证据**：协议字段存在；官方好友/聊天/战令/周活跃规则未在本仓库实现或提取。
- **C#**：`SocialService`（`ShopSocialWorld.cs`）：23383 读取自定义 social JSON 好友；19323 简单 add/remove；20338 空聊天历史（D）；22649 战令读配置但固定状态/无升级领取（D）；21361 付费商品列表重复循环输出（C）；18731 肉鸽 buff 取前 6/前 4 行（C）。
- **模拟/缺口**：无好友申请/互加/在线/聊天消息存储；战令等级经验来源/领取缺失；活动轮换缺失；Save 未检查。
- **测试**：原 `test_social_chain.js` 6/0；仅当前逻辑。
- **一致？** C4、D2；无 A/B。

### 3.13 体力、结晶波片、自然恢复、每日/周期刷新、签到、活动、战令（非 dedicated，主要是 skeleton/D）
- **证据**：官方体力/波片参数可能存在 `commonparam`/`instancedungeon`，本仓库未实现；签到表（activitysign）有数据但 handler 未接。
- **C#**：`Util.RoleAttrPairs` 的 EnergyEfficiency 是角色属性非波片；没有 stamina/体力字段/恢复/消耗/购买/每日刷新；活动/签到/战令无状态机（22649 只读战令基础字段，D）；每日限购 UTC 自定义。
- **一致？** 未实现（D，1222 skeleton 中大部分相关协议）；不在 102 dedicated 分类中。

## 四、不符合官服行为的全部 dedicated 功能（C/D 清单、原因、所需证据、处理建议）

> A=0、B=33、C=51、D=18；本表列出全部 69 个 C/D dedicated handler（102 个全量见附录 A，含 B 与逐项原因）。
> **停止使用当前模拟实现**：C 中明显随机/硬编码的（Gacha 19232、聲骸洗练 25622/21223/17121、副本 25904、世界 22737/17907/19745/16184/27457、武器皮肤/声骸管理等）；**保留现有代码补官方规则**：B 类及部分表驱动的 C；**必须重写**：抽卡规则/卡池模型、角色最终属性、声骸词条与精炼、战斗/副本、世界探索、活动/签到/战令、体力、成就/图鉴/探索奖励。


## 四、不符合官服行为的 dedicated C/D 功能全清单
| 协议 ID | 领域 | 级 | 功能 | 当前实现/不一致原因（需官方证据） |
|---:|---|---|---|---|
| 101 | login | C | 101 create character | starter role 1402/items/weapon hardcoded |
| 1650 | login | D | heartbeat | empty no-op handler |
| 15211 | inventory | C | 15211 use item | deducts item; no official effect executor |
| 15779 | inventory | D | 15779 item action ack | fixed G9n=0 |
| 15909 | quest | C | 15909 QuestFailed sneak report | official QuestFailed node/error codes; stores sneak bool, exact server effect unverified |
| 16184 | world | C | 16184 explore progress | OPs=exploredAreas count, Sps fixed false; not real exploration rate |
| 16426 | weapon | C | 16426 weapon skin equip | custom weaponSkin record; ownership heuristic |
| 16929 | inventory | C | 16929 exchange execute | requires custom data/exchange_costs.json; disabled otherwise |
| 17121 | phantom | C | 17121 batch main polish | random props |
| 17152 | role | C | role breach | cost nextLv*5000 hardcoded |
| 17217 | quest | D | 17217 recall accept/advance | fixed success |
| 17339 | role | C | resonance chain | max 6 / cost 50003*1000*(chain+1) hardcoded |
| 17415 | dungeon | C | 17415 enter dungeon | checks config id/records curInstId only; no unlock/stamina/team |
| 17463 | phantom | C | 17463 calabash absorb | uses calabash reward table but rarity*10 fallback heuristic |
| 17570 | inventory | C | 17570 destroy item | whole-stack heuristic only |
| 17597 | inventory | C | 17597 bag state | custom bagState structure |
| 17907 | world | C | 17907 teleport | increments count only |
| 18051 | quest | D | 18051 request abandon failed node | fixed success |
| 18527 | weapon | D | 18527 weapon interact | fixed Q4n=0 |
| 18731 | social | C | 18731 rogue buff list | takes first 6 config rows / first 4 entries heuristic |
| 18872 | dungeon | C | 18872 leave dungeon | only clears curInstId |
| 19232 | gacha | C | 19232 draw | hardcoded rates/pity/pool maps, global 4-star candidates, no 4-star UP, Save ignored |
| 19323 | social | C | 19323 friend action | add/remove only; no mutual/request rules |
| 19428 | quest | D | 19428 recall NPC move end | fixed success |
| 19745 | world | C | 19745 teleport reset | sets position to origin |
| 20338 | social | D | 20338 chat history | fixed empty response |
| 20682 | dungeon | D | 20682 retry | only returns current instId / fixed success |
| 20767 | phantom | C | 20767 phantom lock/discard | simple flag toggle |
| 21039 | phantom | C | 21039 batch lock/discard | simple batch flags |
| 21223 | phantom | C | 21223 vice prop polish | uniform random props; no rarity/slot/weight/lock rules |
| 21264 | gacha | D | 21264 pool detail | lvs empty array |
| 21324 | inventory | D | 21324 bag state reply | fixed BEs=0 |
| 21361 | social | C | 21361 paid goods list | custom list; duplicate-item loop bug |
| 22235 | shop | D | 22235 monthly card status | read-only custom state; purchase/claim missing |
| 22437 | role | C | role list | minimal list; missing official progression data |
| 22639 | role | C | role favor/list | mostly empty derived fields |
| 22649 | social | D | 22649 battle pass state | fixed false/0/empty fields |
| 22737 | world | C | 22737 area change | writes arbitrary areaId with no existence/unlock check |
| 23000 | quest | D | 23000 quest resource confirm | fixed success |
| 23144 | world | C | 23144 set formation | stores arbitrary team array with length <=10 only |
| 23383 | social | C | 23383 friend list | custom social JSON; no official friend lifecycle |
| 23749 | quest | C | 23749 deter flag | custom bool state; official rule unverified |
| 24025 | phantom | C | 24025 phantom manage list | derived simplified list |
| 24954 | inventory | C | 24954 phantom list | minimal fields / empty arrays |
| 25017 | weapon | C | 25017 weapon skin check | ownership check only |
| 25069 | gacha | C | 25069 gacha info | hardcoded pools 38 list/time windows/rate text; merged config |
| 25130 | phantom | C | 25130 auto equip | rarity/level sort heuristic |
| 25405 | inventory | C | 25405 bag gift preview | arbitrary first 30 inventory entries |
| 25485 | dungeon | C | 25485 dungeon reward claim | records claimed ids; no reward grant |
| 25622 | phantom | C | 25622 main prop polish | uniform random prop; no weights/cost rules |
| 25868 | role | C | skill upgrade | max 10 / cost 100*(lv+1) / skill points=role level hardcoded |
| 25904 | dungeon | C | 25904 settle | entry+300ms cooldown only; random global dropunit rewards/random score |
| 26204 | phantom | C | 26204 identify phantom | flags/count only; no real identification rule |
| 26395 | inventory | D | 26395 item action ack | fixed G9n=0 |
| 26576 | inventory | C | 26576 destroy preview | client-count heuristic; official preview formula absent |
| 27203 | phantom | C | 27203 batch refine | only increments refined count up to 5 |
| 27225 | world | D | 27225 navigation | empty array fixed |
| 27251 | phantom | C | 27251 phantom manage config | stores arbitrary config blob |
| 27457 | world | C | 27457 save position/role | trusts client pos/rotation and role ownership only |
| 27747 | phantom | C | 27747 refine phantom | marks discarded + generic counts only |
| 28280 | quest | C | 28280 red dot | stores redDots map; no official red-dot condition computation |
| 28824 | weapon | C | 28824 weapon skin list | simplified skin list fields |
| 28901 | inventory | C | 28901 weapon list | simplified/guessed fields |
| 29160 | gacha | D | 29160 switch pool | only stores lastPoolId |
| 29283 | role | C | role attributes | base*growth only; no weapon/echo/skill/chain/buff |
| 29332 | inventory | D | 29332 role gift | fixed Q4n=1 (disabled) |
| 29403 | phantom | C | 29403 gift preview | returns all owned phantoms, not official gift rule |
| 29438 | role | C | role detail | partial fields; final attributes = base*growth only |
| 29936 | quest | D | 29936 abandon failed node | fixed success |

## 五、附录 A：102 个 dedicated handler 全量分级

| 协议 ID | 领域 | 级 | 功能 | 证据/缺口 |
|---:|---|---|---|---|
| 101 | login | C | 101 create character | starter role 1402/items/weapon hardcoded |
| 103 | login | B | 103 login token bind | official request/response fields; token/account backend is custom /api/login |
| 105 | login | B | 105 enter world | session/account validation + official pushes; push content depends incomplete systems |
| 107 | login | B | 107 reconnect | resumes mail/quest snapshots; not live-client verified |
| 111 | login | B | 111 key handshake | h5n=2/Z4n fields match 3.8 client contract; official server key lifecycle unverified |
| 1650 | login | D | heartbeat | empty no-op handler |
| 15211 | inventory | C | 15211 use item | deducts item; no official effect executor |
| 15409 | mail | B | 15409 take attachment | all-or-nothing precheck + stack simulation; Save ignored |
| 15779 | inventory | D | 15779 item action ack | fixed G9n=0 |
| 15853 | quest | B | 15853 cancel focus | focus cleared/pushed; save rollback |
| 15909 | quest | C | 15909 QuestFailed sneak report | official QuestFailed node/error codes; stores sneak bool, exact server effect unverified |
| 16174 | quest | B | 16174 focus quest | focus stored/pushed; save rollback |
| 16184 | world | C | 16184 explore progress | OPs=exploredAreas count, Sps fixed false; not real exploration rate |
| 16256 | inventory | B | 16256 exchange list | reads official itemexchangecontent; Exs/yxs semantics unverified |
| 16426 | weapon | C | 16426 weapon skin equip | custom weaponSkin record; ownership heuristic |
| 16833 | weapon | B | 16833 weapon breach | uses weaponbreach table; material/stage validation incomplete; Save ignored |
| 16929 | inventory | C | 16929 exchange execute | requires custom data/exchange_costs.json; disabled otherwise |
| 17121 | phantom | C | 17121 batch main polish | random props |
| 17152 | role | C | role breach | cost nextLv*5000 hardcoded |
| 17187 | shop | B | 17187 one shop | official shopfixed rows; daily state custom |
| 17217 | quest | D | 17217 recall accept/advance | fixed success |
| 17339 | role | C | resonance chain | max 6 / cost 50003*1000*(chain+1) hardcoded |
| 17360 | role | B | role level up | uses official role exp/level tables; Save ignored |
| 17415 | dungeon | C | 17415 enter dungeon | checks config id/records curInstId only; no unlock/stamina/team |
| 17423 | inventory | B | 17423 inventory list | real saved items; subset of protocol fields; single-stack model |
| 17463 | phantom | C | 17463 calabash absorb | uses calabash reward table but rarity*10 fallback heuristic |
| 17476 | weapon | B | 17476 weapon resonance | weaponreson cost table; spends materials before gold check; Save ignored |
| 17570 | inventory | C | 17570 destroy item | whole-stack heuristic only |
| 17597 | inventory | C | 17597 bag state | custom bagState structure |
| 17608 | quest | B | 17608 submit awake node | ChildQuest type checked; Awake condition type not enforced; save rollback |
| 17907 | world | C | 17907 teleport | increments count only |
| 18051 | quest | D | 18051 request abandon failed node | fixed success |
| 18527 | weapon | D | 18527 weapon interact | fixed Q4n=0 |
| 18731 | social | C | 18731 rogue buff list | takes first 6 config rows / first 4 entries heuristic |
| 18872 | dungeon | C | 18872 leave dungeon | only clears curInstId |
| 19232 | gacha | C | 19232 draw | hardcoded rates/pity/pool maps, global 4-star candidates, no 4-star UP, Save ignored |
| 19242 | weapon | B | 19242 weapon level up | official weapon level/exp tables; unknown material silently skipped; Save ignored |
| 19323 | social | C | 19323 friend action | add/remove only; no mutual/request rules |
| 19428 | quest | D | 19428 recall NPC move end | fixed success |
| 19745 | world | C | 19745 teleport reset | sets position to origin |
| 20227 | mail | B | 20227 read mail | official client state bits/error codes; custom mail config; Save ignored |
| 20338 | social | D | 20338 chat history | fixed empty response |
| 20682 | dungeon | D | 20682 retry | only returns current instId / fixed success |
| 20767 | phantom | C | 20767 phantom lock/discard | simple flag toggle |
| 20816 | mail | B | 20816 favorite mail | bit2 semantics from client; Save ignored |
| 20817 | phantom | B | 20817 calabash skin list | reads config + ownership; Save ignored |
| 21039 | phantom | C | 21039 batch lock/discard | simple batch flags |
| 21223 | phantom | C | 21223 vice prop polish | uniform random props; no rarity/slot/weight/lock rules |
| 21264 | gacha | D | 21264 pool detail | lvs empty array |
| 21324 | inventory | D | 21324 bag state reply | fixed BEs=0 |
| 21361 | social | C | 21361 paid goods list | custom list; duplicate-item loop bug |
| 21385 | weapon | B | 21385 equip weapon | owned weapon/role validation; custom slot0->1; Save ignored |
| 21759 | quest | B | 21759 submit node | official quest tables + tree engine; approximated node semantics/conditions; save rollback |
| 22235 | shop | D | 22235 monthly card status | read-only custom state; purchase/claim missing |
| 22400 | phantom | B | 22400 phantom skin equip | validates phantomcustomizeitem ownership; Save ignored |
| 22437 | role | C | role list | minimal list; missing official progression data |
| 22639 | role | C | role favor/list | mostly empty derived fields |
| 22643 | world | B | 22643 scene query | returns saved scene id only |
| 22649 | social | D | 22649 battle pass state | fixed false/0/empty fields |
| 22706 | inventory | B | 22706 inventory view | real saved items; alternate subset |
| 22737 | world | C | 22737 area change | writes arbitrary areaId with no existence/unlock check |
| 23000 | quest | D | 23000 quest resource confirm | fixed success |
| 23144 | world | C | 23144 set formation | stores arbitrary team array with length <=10 only |
| 23383 | social | C | 23383 friend list | custom social JSON; no official friend lifecycle |
| 23749 | quest | C | 23749 deter flag | custom bool state; official rule unverified |
| 23960 | mail | B | 23960 delete mail | client contract collection; Save ignored |
| 24025 | phantom | C | 24025 phantom manage list | derived simplified list |
| 24954 | inventory | C | 24954 phantom list | minimal fields / empty arrays |
| 25017 | weapon | C | 25017 weapon skin check | ownership check only |
| 25069 | gacha | C | 25069 gacha info | hardcoded pools 38 list/time windows/rate text; merged config |
| 25130 | phantom | C | 25130 auto equip | rarity/level sort heuristic |
| 25258 | quest | B | 25258 accept focus wait | starts READY quest; save rollback |
| 25405 | inventory | C | 25405 bag gift preview | arbitrary first 30 inventory entries |
| 25485 | dungeon | C | 25485 dungeon reward claim | records claimed ids; no reward grant |
| 25608 | phantom | B | 25608 equip phantom | owned role/phantom + slot 1..5; custom equipped map; Save ignored |
| 25622 | phantom | C | 25622 main prop polish | uniform random prop; no weights/cost rules |
| 25666 | phantom | B | 25666 phantom upgrade | official phantom exp/level tables + quality cap; Save ignored |
| 25868 | role | C | skill upgrade | max 10 / cost 100*(lv+1) / skill points=role level hardcoded |
| 25878 | quest | B | 25878 recall track | fixed to official LM0 field; save rollback |
| 25904 | dungeon | C | 25904 settle | entry+300ms cooldown only; random global dropunit rewards/random score |
| 26204 | phantom | C | 26204 identify phantom | flags/count only; no real identification rule |
| 26395 | inventory | D | 26395 item action ack | fixed G9n=0 |
| 26576 | inventory | C | 26576 destroy preview | client-count heuristic; official preview formula absent |
| 26774 | quest | B | 26774 track quest | official B5n/fHn fields; save rollback |
| 27030 | quest | B | 27030 give up | state deleted + tree removed; save rollback |
| 27203 | phantom | C | 27203 batch refine | only increments refined count up to 5 |
| 27225 | world | D | 27225 navigation | empty array fixed |
| 27251 | phantom | C | 27251 phantom manage config | stores arbitrary config blob |
| 27457 | world | C | 27457 save position/role | trusts client pos/rotation and role ownership only |
| 27489 | phantom | B | 27489 calabash skin equip | skin ownership validation; Save ignored |
| 27747 | phantom | C | 27747 refine phantom | marks discarded + generic counts only |
| 28078 | shop | B | 28078 buy | official price/limit rows; duplicate-role compensation incomplete; Save ignored; UTC reset |
| 28280 | quest | C | 28280 red dot | stores redDots map; no official red-dot condition computation |
| 28824 | weapon | C | 28824 weapon skin list | simplified skin list fields |
| 28901 | inventory | C | 28901 weapon list | simplified/guessed fields |
| 29160 | gacha | D | 29160 switch pool | only stores lastPoolId |
| 29283 | role | C | role attributes | base*growth only; no weapon/echo/skill/chain/buff |
| 29332 | inventory | D | 29332 role gift | fixed Q4n=1 (disabled) |
| 29403 | phantom | C | 29403 gift preview | returns all owned phantoms, not official gift rule |
| 29438 | role | C | role detail | partial fields; final attributes = base*growth only |
| 29540 | shop | B | 29540 all shops | official shopfixed rows; daily reset uses UTC not verified official timezone |
| 29936 | quest | D | 29936 abandon failed node | fixed success |

## 六、分类处理与官服证据缺口（汇总）

### 应停止使用当前模拟实现（在拿到官方规则前不要把结果当官服）
- 抽卡全链路（25069/19232 的硬编码池/概率/保底/UP/时间窗；21264/29160 的空详情/只存池号）。
- 声骸词条与精炼（25622/21223/17121 随机词条；27747/26204/27203 只改标记计数；25130 自动装备启发式）。
- 副本与战斗（25904 随机全局 dropunit 奖励/随机评分；17415/18872 进/离只改 curInstId；20682 固定成功；25485 只记 claimed）。
- 世界/探索（22737 任意区域、17907 计数、19745 原点、16184 假探索率、27457 信任客户端、23144 任意队伍、27225 空导航）。
- 社交/战令/活动（23383/19323 自定义好友，20338 空聊天，22649 固定战令状态，21361 重复商品列表，18731 前 6 行启发式）。
- 角色/装备/背包/兑换中硬编码或自建规则的（101/17152/25868/17339；16426/25017/28824；16929 自定义成本；15211 无效果执行；26576/17570 销毁；25405/28901/24954/17597；Gacha 等）。

### 可保留现有代码、只需补官方规则和校验
- 登录/协议框架（111/103/105/107）保留结构，补官方账号票据、Seq/CRC 官方抓包确认、Save 检查。
- 表驱动的 17360、19242、16833、17476、25608、25666、22400、27489、20817、29540/17187/28078、任务 21759/17608/追踪/专注/放弃：保留当前实现，补官方规则缺口、Save 失败检查、原子事务与推送/幂等。
- 邮件 4 个：协议/状态位基础保留，补官方限额/模板/原子 Save。

### 必须重写（不是补字段即可）
- 角色最终属性聚合（技能/武器/声骸/共鸣链/Buff）+ 全部养成成本公式（角色/武器/声骸）。
- 抽卡概率/保底/UP/四星/池独立状态/历史/重复补偿。
- 声骸主副词条权重、洗练、鉴定、精炼、装备/回收。
- 战斗/副本权威循环、胜利条件、副本奖励配置、体力/次数/解锁。
- 世界地图/区域解锁/传送校验/探索率事件记录。
- 活动/签到/战令/每日周期刷新、成就/图鉴/收集、体力/波片自然恢复与消耗、全部未实现业务接口（1222 skeleton）。
- 任务行为树引擎中未知/近似语义（Action、WaitUntilTrue、Repeater、ConditionSelector fallback、Sequence 排序、条件宽松、奖励分组链）。

### 需要 3.8 LIVE 官方证据才能确认的项目
1. 3.8 LIVE 客户端抓包/官方服可重复行为：登录账号票据、111/112 密钥生命周期、Seq 回绕/重连重发、CRC 开关切换、未实现接口的官方错误语义。
2. 官方数值表：角色/武器/声骸升级突破技能共鸣链成本与属性聚合；声骸主副词条权重/数值/锁定/精炼；抽卡概率/保底/UP/四星/池时间窗与重复补偿；商店每日刷新时区/月卡/战令/活动/签到/体力参数。
3. 副本/世界：解锁/次数/体力/队伍、战斗胜利/评分/掉落对应关系；区域/传送/探索度公式；官方 `DropGroup/DropUnit` 发放链（见 DROP_REWARD_AUDIT.md）。
4. 任务：行为树节点精确语义、Action 执行、WaitUntilTrue、Repeater、ConditionSelector 规则、`AwakeAndLoadEntity` 条件类型约束、15909 `g9n` 服务端效果、空奖励包的真正含义。
5. 邮件/背包：官方邮件限额/模板/过期、物品使用效果执行器、销毁/兑换成本、堆叠溢出规则、所有持久化事务。
6. 1222 个 skeleton 对应接口的官方响应字段、业务状态机与错误码。

## 七、本轮/本轮之前的测试范围与性质（区分历史记录）

- 仓库历史记录（`docs/TEST_RESULTS.md` 早期段落）仅作历史材料，不等于本轮实跑。
- 本次实际运行见 `docs/TEST_RESULTS.md` 第 12 节：最终发布产物上 Seq 23/23、Wire 4/4、security 34/34、login-hmac 8/8、quest 17+6、quest-save-failure 27/27、encryption 5/5、mail 30+2、e2e 7+6、drop audit 40/40、feature_audit 口径通过、原协议链路 9 套全部 0 失败；均为本机隔离协议客户端/HTTP，不是 3.8 LIVE 官方客户端。
- **所有测试通过只证明“当前 C# 行为符合测试脚本预期”，不证明官服一致。**

## 八、结论（正面回答）

在 1324 个协议请求映射中，**有 102 个（7.70%）存在专门 C# handler，其中 84 个含非空业务代码；按 A/B/C/D/E 口径，A=0、B=33、C=51、D=18（dedicated）/1222（skeleton）、E=0。**
因此当前**可以严格认定为“3.8 LIVE 官服一致”的功能数量为 0（0.00%）**；33 个只是部分一致，51 个是能运行的自编/简化模拟，18 个 dedicated 只有接口/固定响应，1222 个协议只有骨架。项目仍处于“局部业务片段 + 大量简化模拟/骨架”的阶段，不能称为 3.8 LIVE 官服一致服务端。
