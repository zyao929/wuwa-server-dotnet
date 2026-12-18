# 审计问题 → 修复对照（.NET 9 / C# 版）

> 对应上一轮《鸣潮3.8私服_服务端_全面检查报告_20261218》中的 P0 / P1 / 主要 P2 项。

## P0（数据丢失 / 越权 / 经济漏洞 / 抽卡规则）

| 审计项 | 修复位置（C# 版） | 修复方式 | 回归证据 |
|---|---|---|---|
| P0-1 新角色覆盖存档 `100000001` | `src/Store.cs` `PlayerStore.LoadAll/Create/Save` | 启动扫描全部 `*.json` 取 `max(playerId)+1`；`next_id.txt` 持久化；分配时跳过已存在文件/缓存；临时文件 + `File.Move(overwrite)` 原子替换 | 安全回归：2 个存档时新账号建角得 `100000003`，未覆盖旧档 |
| P0-2 103 无效 token + 角色名接管 | `src/Services/LoginRole.cs` `103` | 仅接受 `/api/login` 签发且未过期 token；查不到直接 `Cvs=7`；去掉 token 回退；角色只按 token 解析出的账号查找；忽略请求里的角色名 | 安全回归：无效 token → Cvs=7；有效 token + 他人角色名 → 仍绑定本账号 `100000001` |
| P0-3 105/107 凭请求 playerId 越权 | `LoginRole.cs` `105`/`107` | 只使用会话已验证的 `PlayerId` 并校验 `accountId` 归属；请求 `M7n/W5n` 不参与绑定；107 的 `W5n` 非 0 且不等于会话玩家时返回 `Q4n=26` | 安全回归：匿名 105→Cvs=32、匿名 107→Q4n=26、已登录 107 他人 ID 被拒 |
| P0-4 15211 负数量刷道具 | `InventoryService.cs` `15211` | `need` 必须为正整数且 ≤ 1,000,000，校验持有量后扣减；0 按 1 | 安全回归：`m9n=-100` → G9n=1，50001 仍 100 |
| P0-4 16929 兑换无消耗 | `InventoryService.cs` `16929` | 官方表无消耗字段，默认关闭兑换（Q4n=2）；提供 `data/exchange_costs.json` 时按规则校验并扣减 | 安全回归：返回 Q4n=2 |
| P0-4 29332 任意物品注入 | `InventoryService.cs` `29332` | 无礼包/发放表支撑，入口关闭（Q4n=1），不再把请求 gps 当物品 ID | 安全回归：返回 Q4n=1 |
| P0-4 25904 副本无限结算 | `CombatService.cs` `17415`/`25904` | 结算必须 `curInstId == 请求副本`（否则 Q4n=3）；结算清零 `curInstId`；300ms 防重放；掉落用服务端 `dropunit.json` | 安全回归：未进入直接结算 → Q4n=3；`test_dungeon_chain` 5/5 |
| P0-4 25666 声骸升级无材料/放大 | `PhantomService.cs` `25666` | 素材必须存在于经验表、数量为正，按重复条目汇总后对照持有量扣减；`wxu` 也消耗 1 个真实物品；每级重新查经验曲线；应用品质 `LevelLimit` | 安全回归：999999 素材 → 拒绝；单次 wxu → 扣 1 个并到 Lv3（按官方曲线） |
| P0-4 17476 谐振空材料免费 | `WeaponService.cs` `17476` | 材料为空直接拒绝（Q4n=4）；`cjn/tHn` 条目必须正数、汇总校验并扣减；校验贝币 | 安全回归：无材料 → Q4n=4 且 hOs=1 |
| P0-4 27747/27203/21223/25622/17121 洗练/精炼免费或计数放大 | `PhantomService.cs` | 服务器固定成本（`data/phantom_costs.json` 可覆盖，默认 50003×200 主洗、×100 副洗、×200 批量）；27747 每个声骸仅 1 次并拒绝已弃置/已装备；27203 每次 +1 上限 5；21223 锁位按 1-based 校验 | 安全回归 + 代码审查 |
| P0-4 17360 自动建角色 + 重复材料 N 倍经验 | `LoginRole.cs` `RoleService` `17360` | 只查已拥有角色；材料按 itemId 汇总后一次性校验/扣除，必须存在于 `roleexpitem`，负数拒绝 | `test_role_chain` 10/10 |
| P0-4 17152/25868/17339 免费或任意 skillId | `LoginRole.cs` `RoleService` | 突破扣贝币（下一阶×5000）；技能校验 skillId 正整数、等级点上限、贝币成本、上限 10；共鸣链每级扣 50003×1000×(阶数)、上限 6 | `test_role_chain` 10/10 |
| P0-4 21385 武器复制、slot 越界 | `WeaponService.cs` `21385` | 角色已拥有、武器存在、slot 1..5；清除武器在其他角色/槽位占用后再装配 | 代码审查 |
| P0-4 25608 声骸装备越权/pos 越界 | `PhantomService.cs` `25608` | 角色已拥有、声骸存在且未弃置、pos 1..5；同角色同槽唯一 | 代码审查 |
| P0-4 皮肤全解锁 | `PhantomService.cs` `22400/27489/20817`、`WeaponService.cs` `16426/25017` | 皮肤必须已拥有（背包含皮肤道具或拥有记录）；20817 只返回已拥有；不存在的皮肤 ID 拒绝 | 代码审查 |
| P0-5 5★ 保底 off-by-one | `GachaService.cs` `RollOne/FiveStarRate` | 自增后用 `fiveStarRate(pity5)`（修正 `pity5+1` 双加）；曲线 1-65 0.8%、66-70 +4%、71-75 +8%、76-78 +10%、79 起 100%；4★ 第 10 抽；新手池 50 封顶 | 代码 + 抽卡回归 |
| P0-5 常驻武器池按角色池 | `GachaService.cs` `WeaponPool/IsWeaponType/CostOf` | 类型查 `gachaviewinfo.Type`：武器池 = 3,5,6,8,10,12,14；限定 = 2,3；新手 = 1；常驻武器池扣 50002、从 `weaponconf` 出武器 | 安全回归：pool 31 十连全部为武器 |
| P0-5 任意池号/过期池可抽 | `GachaService.cs` `19232/29160` | 池号必须在白名单；限定池校验时间窗，过期 Q4n=40；字段缺失时默认池/1 抽保持兼容 | 安全回归：100088 过期→40，999999→1 |
| P0-5 抽到的武器进不了武器栏 | `GachaService.cs` `ApplyResults` | `weaponconf` 物品写入 `p.weapons[incrId]`；满 6 链重复角色转 50003×20；UP 逻辑按池定义 | 安全回归：pool31 结果全部为武器 |
| P0-5 每日抽数不更新 | `GachaService.cs` | `st.day/today` 按日累计，`25069._9n` 返回当日抽数 | 代码审查 |

## P1（安全/稳定/数据/部署）

| 审计项 | 修复 |
|---|---|
| 默认 0.0.0.0 + 明文 | `WUWA_HTTP_BIND`/`WUWA_KCP_BIND` 默认 `127.0.0.1`；生产模式默认 `WUWA_ENCRYPT_TYPE=2`；开发模式才默认明文；`/api/login` 返回 `tcpHosts: []`，移除无鉴权实验 TCP 端口。 |
| 443 降级 / 证书口令 | Kestrel 使用 `login.pfx` + `pass.txt`/`WUWA_PFX_PASS`，无 `wuwa-local` 回退；低端口无权限尝试 8443；无证书自动关闭 HTTPS。 |
| `/health` 泄露 | 只返回 `{code:0,msg:ok,sessions,players}`。 |
| P1-2 TCP 加密不兼容 | 不再启动旧 TCP 网关/游戏服（HTTP(S)+KCP）；111 在 KCP 上统一支持 h5n=2。 |
| P1-3 会话/连接/日志 DoS | KCP：最小 24B 包才建会话、全局 2000、单 IP 16、空闲 600s 清理、重复 conv 短宽限重建；Kestrel 512 连接、64KB 请求体；零 raw/echo 日志；每帧不写 info；登录 60s/30 次；token 上限逐出；删除 `pendingKey`、rl Map 过期清理。 |
| P1-4 CSV 引号/换行/重名表 | `Config.cs` RFC4180 解析；`lang_*` 最低优先级；确定性排序；`activitysign` 钉到 `db_activity`（21 行）；`ById` 字典缓存。 |
| P1-5 部署地址写死 | `HttpServer.cs` 动态解密 `index_official.b64` → 按 `WUWA_HOST/WUWA_HTTP_PORT/WUWA_KCP_PORT` 改写 → 重新 AES-256-CBC 加密返回；无 `10.110.3.108`。 |
| P1-6 22643 vjn=1 | `WorldService.cs` 用 `ctx.OwnPlayer()` 的 `sceneId`；回归 `vjn=8`。 |
| P1-7 不带环境变量起不动 | 不依赖 Node；`Paths.ResolveRoot` 自动探测项目根；默认相对路径正确。 |
| P1-8 稳定性 | 统一调度锁保证经济操作原子；存档索引启动时建立；原子写；HTTP/KCP 优雅停止；端口错误记录日志；KCP conv 重连宽限；handler 异常不崩进程。 |
| P1-9 文档/测试口径 | 新 README 如实说明覆盖（核心域完整 + 其余通用骨架）；回归用真实协议客户端对拍（`docs/TEST_RESULTS.md`）。 |

## P2 / 其他

| 项 | 修复 |
|---|---|
| 背包函数不一致 | 统一 `S.BagAdd/BagSpend/BagCount`，堆叠上限取 `iteminfo.MaxStackableNum`；17570 销毁校验输入与整堆语义；26576 预览只累计正数。 |
| 29283 属性回退最高级 | 统一 `S.RoleAttrPairs` 官方公式，不回退最高级；29438/17579/29283 同源。 |
| 22639 字段占位 | `F6n=exp, U8n=level` 对齐 `enter_world`。 |
| 20767 无解锁/取消弃置 | 增加 `q9n=3` 解锁、`q9n=4` 取消弃置；21039 只回实际生效 id。 |
| 25069 `_9n`、21264、29160 | 日计数更新；池详情合法空结构；切池校验并持久化 lastPoolId。 |
| 任务/世界/社交/副本补全 | 核心链路 C# 实现并通过回归；其余保留协议通路的通用骨架。 |
| 脚本硬编码 IP/端口漏项 | `scripts/run.sh`、`scripts/run.cmd`、`scripts/deploy.sh` 参数化；部署默认环境含 `WUWA_HOST`、`WUWA_HTTP_BIND=0.0.0.0`、`WUWA_KCP_BIND=0.0.0.0`、`WUWA_ENCRYPT_TYPE=2`；安全组 13100/udp + 5500/tcp + 443/tcp（8443 备用）。 |
| 测试存档/归档/乱码 | 新项目不携带 `_archive_src_src` 与客户端素材目录；`data/players` 仅初始测试档，部署前清空；源码全 UTF-8。 |

## 残留与说明

1. 约 60 个原“补全世界化”小接口目前走通用骨架（`handler_plan.json` 默认值 + 同名字段回显，`Q4n=0`），没有逐个迁移配表映射语义；不会崩溃或产生经济漏洞，功能深度低于核心域。
2. 原版证书与口令沿用；公网部署务必替换。
3. 真实客户端 `pakchunk999` 与真机联调未在本环境验证（与上一轮一致）；传输/协议与 Node 版兼容，9 条协议级链路回归通过。
