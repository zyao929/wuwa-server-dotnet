# 鸣潮 3.8 私服服务端 · .NET 9 / C# 重构版

> 对 `鸣潮3.8私服_服务端_2026-11-18_完整备份(1).zip` 的全面重构：按上一轮审计报告修复了全部 P0/P1 问题，并把服务端技术栈迁移到 **.NET 9 + C#**（与鸣潮 3.6 起客户端业务层更换后的 `.NET / Aki.*.dll` 技术同代）。
>
> 原 Node.js 版本保留在解包审计目录中作为对照；本项目独立构建、独立运行，数据格式（协议、配表、存档、CDN index）与原版兼容。

> **功能实现/未实现清单（必读）**：[docs/FEATURE_STATUS.md](docs/FEATURE_STATUS.md)（含 996 条缺口交叉核查、82 个真实 handler 与 1242 个骨架的边界、下一优先补全项）。
>
> **仓库现在是自包含的**：`vendor/` 里以压缩包保存了 2353 张配表（48MB）、Linux/Win 自包含程序（41MB/43MB）与测试证书；克隆后执行 `./scripts/bootstrap.sh` 即可恢复到 `Tables/`、`dist/`、`data/cert/`。下一位接手者先读 [HANDOFF.md](HANDOFF.md)（更短的 Agent 版是 [AGENTS.md](AGENTS.md)）。运行期的 `Tables/`、`dist/`、`data/cert/` 仍被 `.gitignore` 忽略，避免二进制/大数据重复占用 Git 历史。

---

## 一、技术与版本对照

| 项 | 原 Node.js 版 | 本版（.NET 9 / C#） |
|---|---|---|
| 运行时 | Node.js 24（包内 Windows 专用 node.exe） | .NET 9（跨平台，Linux/Windows 自包含发布） |
| 语言 | JavaScript (CommonJS) | C# / .NET 9 |
| 协议编解码 | protobufjs 动态类型 | 自研动态 protobuf 编解码器（读取同一份 `protocol_schema.json`，3919 条消息 / 5265 个类型） |
| 游戏传输 | UDP 13100 + 纯 JS KCP（含实验性 TCP 网关） | UDP 13100 + KCP（C# 移植）+ 可选 AES-256-ECB / xor 会话加密；去掉了实验性 TCP 端口与原始帧落盘 |
| 登录层 | HTTP 5500 / HTTPS 443（Node http/https） | ASP.NET Core Kestrel（HTTP 5500 / HTTPS 443，自动降级 8443） |
| 配表 | `split(',')` 简易 CSV | RFC 4180 引号/换行感知解析器 + 确定性重名表选择 + 主键索引缓存 |
| 存档 | 单文件同步写、ID 按缓存计数（会覆盖） | 扫描全部存档取 max+1、`next_id.txt` 持久化、临时文件+rename 原子写 |
| 并发 | 单线程事件循环 | 统一调度锁（单写入者）+ 会话级串行，保证经济操作原子性 |
| 部署脚本 | 写死 `10.110.3.108`、`127.0.0.1` 等 | 参数化 `WUWA_HOST`；无硬编码 IP；systemd 模板 |

### 为什么是 .NET 9 / C#

鸣潮 3.6 版本起客户端业务逻辑更换为 C#/.NET（客户端资源区 `Aki.Game.dll`、`Aki.Core.dll`、`Aki.Protocol.dll`，PE 元数据 `.NET 9.0`，见原包 `5_文档/鸣潮3.8私服-项目综合技术报告-20261116.md` §2.2、§8.5 与 `0_先读我.md` 的数据来源表）。本服务端因此整体迁移到 .NET 9，保持与客户端的协议契约（`Aki.Protocol` 消息名/字段名/msgId）一致，协议仍然从服务端包内的 `protocol_final.proto`/`.tsv` 动态编译，不依赖客户端私有 DLL。

> 说明：上一轮审计所用 Node.js 版本身份为工作区参考。本版不加载 Node、不复用 Node 运行时；两者只在协议/数据文件级兼容。

---

## 二、目录结构

```
wuwa-server-dotnet/
├── WuwaServer.csproj          # .NET 9 Web SDK（Kestrel + 控制台）
├── Program.cs                 # 入口：加载 -> 启动 KCP + HTTP -> 优雅退出
├── src/
│   ├── Common.cs              # JSON 帮助函数、路径解析、日志
│   ├── Pb.cs                  # 动态 protobuf 编解码器（encode/decode/packed/map）
│   ├── Config.cs              # RFC4180 CSV 解析 + 配表索引（不区分大小写、重名表优先策略）
│   ├── Store.cs               # 存档存储（原子写、ID 分配防覆盖）+ TokenStore
│   ├── Wire.cs                # 帧格式、CRC32、FrameParser（CRC 校验失败丢弃）、AES 会话加密
│   ├── Kcp.cs                 # KCP（与原 JS 实现行为一致）
│   ├── Net.cs                 # Session、Dispatcher、骨架注册、GameLink、UDP KCP 服务端
│   ├── Runtime.cs             # 运行时装配与环境变量
│   ├── HttpServer.cs          # Kestrel HTTP/HTTPS：/api/ping、/api/login、动态 CDN index
│   └── Services/
│       ├── Util.cs            # 背包/角色/声骸/属性公式等公共函数
│       ├── LoginRole.cs       # 111/103/101/105/107、进世界推送、角色养成
│       ├── InventoryService.cs
│       ├── GachaService.cs
│       ├── ShopSocialWorld.cs # 商店/社交/世界/副本
│       ├── WeaponService.cs
│       └── PhantomService.cs
├── ProtocolData/              # protocol_final.proto/.tsv + protocol_schema.json（3919 条）
├── Tables/                    # 2353 张配表（来自原包 3_配表数据）
├── data/
│   ├── netdef.json, handler_plan.json, dropunit.json, phantom_mainprop_real.json
│   ├── cert/login.pfx, cert/pass.txt
│   ├── cdn_cache/index_official.b64
│   ├── players/               # 存档目录（已清空，开服后自动写入）
│   ├── exchange_costs.json    # 可选：物品兑换消耗规则（未提供时兑换关闭）
│   └── phantom_costs.json     # 可选：声骸洗练消耗规则（有安全默认值）
├── scripts/                   # bootstrap、启动、部署、回归脚本
├── vendor/                    # 运行数据/自包含程序的压缩归档 + SHA256SUMS
├── tools/node_ref_client/     # 精简 Node 协议客户端（供自带回归脚本使用）
├── HANDOFF.md / AGENTS.md     # 下一位 Agent/开发者接手说明
├── dist/                      # 自包含发布产物（bootstrap 或 package_dist.sh 生成）
└── docs/
    ├── SECURITY_FIXES.md      # 审计问题 → 修复对照（逐条）
    └── MIGRATION_3.6_TECH.md  # 3.6 技术变更与本次迁移说明
```

---

## 三、快速开始

### 第一步：从仓库恢复运行数据（克隆后执行一次）

```bash
./scripts/bootstrap.sh
```

### Linux（构建）

```bash
cd wuwa-server-dotnet
./scripts/bootstrap.sh
# 需要 .NET 9 SDK
export DOTNET_gcServer=0            # 仅本容器/低内存环境需要；普通服务器可省略
export DOTNET_GCHeapHardLimit=0x40000000
: # 本容器中 dotnet 位于 /root/.dotnet/dotnet；普通环境直接用 dotnet
DOTNET_gcServer=0 /root/.dotnet/dotnet build -c Release
DOTNET_gcServer=0 /root/.dotnet/dotnet bin/Release/net9.0/wuwa-server.dll
```

若使用自包含发布产物（目录下 `dist/linux-arm64/wuwa-server` 或 `dist/win-x64/wuwa-server.exe`）则不需要安装 .NET：

```bash
./dist/linux-arm64/wuwa-server
```

### Windows

```cmd
set WUWA_HOST=192.168.1.10
set WUWA_HTTP_BIND=0.0.0.0
set WUWA_KCP_BIND=0.0.0.0
dist\win-x64\wuwa-server.exe
```

### 客户端接入（与原版一致）

1. `/api/login?loginType=0&userId=...&userName=...` 获取随机 token 与 `udpHosts`；
2. 客户端连 UDP `13100`，111 握手拿到 32B key（默认 `h5n=2` AES-256-ECB + 每帧 xor 扰动）；
3. CDN 首跳：任意 `/<8..64位路径>/index.json` 或 `/prod/client/<路径>/index.json` 会**按当前 `WUWA_HOST/WUWA_HTTP_PORT/WUWA_KCP_PORT` 动态生成并加密**返回，不再写死任何 IP；
4. 若换版本协议/配表，重跑原 Node 侧 `proto_extract*.js` / `decode_all.py` 并替换 `ProtocolData/`、`Tables/` 即可；`protocol_schema.json` 用 Node 导出脚本生成（见 `scripts/export_schema.js` 的来源说明）。

---

## 四、环境变量（全部可选，默认值即安全值）

| 变量 | 默认值 | 说明 |
|---|---|---|
| `WUWA_ROOT` | 自动探测（含 `ProtocolData`/`data` 的目录） | 项目根目录 |
| `WUWA_HOST` | `127.0.0.1` | **下发给客户端**的登录/网关 IP；局域网/公网部署必须设为服务器可达 IP/域名 |
| `WUWA_HTTP_BIND` | `127.0.0.1` | HTTP/HTTPS 监听地址；局域网开服设 `0.0.0.0` |
| `WUWA_KCP_BIND` | `127.0.0.1` | KCP UDP 监听地址；局域网开服设 `0.0.0.0` |
| `WUWA_HTTP_PORT` | `5500` | 登录 HTTP 端口 |
| `WUWA_HTTPS` | 有证书时启用 | `0` 关闭 HTTPS |
| `WUWA_HTTPS_PORT` | `443` | HTTPS 端口（非 root 无权限绑低端口时自动尝试 8443） |
| `WUWA_PFX_PASS` | 读 `data/cert/pass.txt` | PFX 口令（代码中无硬编码回退） |
| `WUWA_ENCRYPT_TYPE` | 生产 `2`（AES）；开发模式 `0` | 会话加密：`2`=AES-256-ECB+xor；`0`=明文（仅本地调试） |
| `WUWA_KCP_PORT` | `13100` | 游戏 KCP UDP 端口 |
| `WUWA_LOGIN_RPM` | `30` | 每 IP 每分钟 `/api/login` 上限，`0` 关闭 |
| `WUWA_TOKEN_TTL_MS` | `43200000` | token 有效期（默认 12h） |
| `WUWA_TOKEN_MAX` | `5000` | token 表上限（LRU 淘汰） |
| `WUWA_IDLE_MS` | `600000` | KCP 会话空闲回收（默认 600s） |
| `WUWA_MAX_SESSIONS` | `2000` | 全局 KCP 会话上限 |
| `WUWA_MAX_SESSIONS_PER_IP` | `16` | 单 IP KCP 会话上限 |
| `WUWA_DEV_MODE` | 未设 | `1` = 本地回归兼容模式（见下） |
| `WUWA_DEV_TOKEN` | 未设 | 开发模式下允许的固定 token（如 `tok`），生产模式必须不设 |
| `WUWA_TABLES` | `./Tables` | 配表目录覆盖 |
| `WUWA_PLAYERS_DIR` | `./data/players` | 存档目录覆盖 |
| `WUWA_NO_HTTP` | 未设 | `1` = 只启 KCP（自测用） |
| `WUWA_VERBOSE` | 未设 | `1` 输出调试日志 |

> **安全默认**：HTTP 与 KCP 默认都只绑 `127.0.0.1`，且生产默认开启 AES 握手。要让手机/远程客户端接入，必须显式设置 `WUWA_HOST`、`WUWA_HTTP_BIND=0.0.0.0`、`WUWA_KCP_BIND=0.0.0.0`，并在防火墙只放行 13100/udp、5500/tcp、443/tcp。

---

## 五、开发/测试模式与回归

原 Node 回归脚本用固定 token `tok` 免签名登录。为不弱化生产鉴权，本版加了仅由环境变量开启的兼容模式：

```bash
WUWA_DEV_MODE=1 WUWA_DEV_TOKEN=tok WUWA_ENCRYPT_TYPE=0 WUWA_KCP_BIND=127.0.0.1 \
  ./dist/linux-arm64/wuwa-server
```

- 生产（`WUWA_DEV_MODE` 未设）：103 必须携带 `/api/login` 签发且未过期的 token；角色严格按账号归属绑定；101 每账号仅一个角色；105/107 只接受已绑定且属于本账号的玩家。
- 开发模式：允许 `WUWA_DEV_TOKEN` 直接登录、允许同一账号多角色（兼容旧回归脚本跑 101 建角），并且默认明文（`WUWA_ENCRYPT_TYPE=0`）。**不要把 `WUWA_DEV_MODE` 带到线上。**

已验证（对 C# 服务端跑原 Node 回归客户端，客户端仅用协议）：

- `test_enter_world.js` → **18 通过 / 0 失败（收到 16 帧，含新增 20632 邮件列表与 18320/16786/25995 任务推送）**
- `test_inventory_chain.js` → **7 / 7**
- `test_role_chain.js` → **10 / 10**
- `test_shop_chain.js` → **9 / 9**
- `test_social_chain.js` → **6 / 6**
- `test_task_chain.js` → **8 / 8**
- `test_world_chain.js` → **7 / 7**
- `test_dungeon_chain.js` → **5 / 5**
- `test_gacha_chain.js` → 扣费正确（50001 从 100 → 99）
- `test_core_domains.js` → **17 / 17**
- `test_skeleton_payload.js` → **有内容 7 / 空包 1 / 无响应 0**
- `test_handler_sweep.js` → exit 0（667 个 service handler 普查；3 个旧接口不回包、编码失败 0）
- `test_repeated_guard.js` → 检查 666 个响应，无 repeated 类型错误
- `test_handler_audit.js` → 669 个 handler：有数据 616 / 空包 47 / 配对错误或解码失败 0
- `scripts/security_regression.py`（生产鉴权+经济规则）→ **27 / 27**
- `scripts/encryption_regression.py`（默认 AES 握手）→ **5 / 5**
- `scripts/mail_regression.py`（邮件 4 请求 + 3 推送 + 过期扫描）→ **30 / 30 + 2 / 2**
- `scripts/quest_regression.py`（主线任务状态机 + 行为树 + 重启恢复）→ **17 / 17 + 6 / 6**

> 注意：`test_gacha_chain.js`、`test_shop_chain.js` 里有直接从 Node 版 `data/players` 读存档做断言的代码；对 C# 服务端运行时，需要把 `WUWA_PLAYERS_DIR` 指到同一目录（本报告测试即如此），否则文件断言会读到旧目录。这是测试脚本的路径假设，不是服务端行为差异。

### 本版自带的回归脚本

```bash
# 1) 准备隔离存档（脚本自动做）
python3 scripts/security_regression.py
```

`security_regression.py` 会起一个**生产模式（非 DEV）**隔离实例，逐项验证上一轮审计的漏洞已修复：无效 token 被拒、105/107 越权被拒、按角色名绑定被拒、15211 负数被拒、16929/29332 不再发放、17476 无材料被拒、25666 材料不足被拒/升级曲线正确、过期卡池被拒、任意卡池被拒、常驻武器池出武器、25904 未进副本被拒、22643 返回真实场景、29438 属性正确。结果写到 `/tmp/wuwa_security_regression.log`。

```bash
# 2) 生产模式全链路 + 9 路加密并发 + 重启恢复（详见 docs/E2E_STRESS_REPORT.md）
python3 scripts/e2e_stress.py
```

- 实测记录：[docs/E2E_STRESS_REPORT.md](docs/E2E_STRESS_REPORT.md)（9 个 h5n=2 加密客户端、216 个并发请求 531ms/407 req/s、扣费 13/18 与 10/18 精确、杀进程重启后存档一致、新角色 ID=100000002）
- KCP 加密边界：[docs/TRANSPORT_CRYPTO.md](docs/TRANSPORT_CRYPTO.md)（AES-256-ECB 仅作旧客户端协议兼容，不等同强加密；公网建议外层 VPN/TLS）

---

## 五、任务系统

- 已按 3.8 客户端契约实现主线任务与行为树引擎（详情 [docs/QUEST_SYSTEM.md](docs/QUEST_SYSTEM.md)）：
  - 推送：18320 任务列表、25205 状态更新、17785 完成列表、25995 追踪、28873 专注、16786 创建行为树、23007 节点状态、22070 子任务状态、28831 删除行为树
  - 请求：21759 提交子任务节点、17608 唤醒节点、26774/25878 追踪、16174/15853/25258/23749 专注、28280 红点、27030 放弃、17217/19428/23000 等
  - 数据：`Tables/db_QuestData/questdata.csv`（1930 条）+ `Tables/db_QuestNodeData/questnodedata.csv`（27157 节点）+ `data/drop_rewards.json`（官方 DropPreview 固定奖励 + DropGroup/DropUnit 候选审计与诊断）
  - 默认自动接取官方主线起点 `139000025`，完成后按 PreQuest 自动接取 `139000026` 并发放官方奖励包；重启恢复 treeId 与节点状态
- 回归：`python3 scripts/quest_regression.py`（17 + 6 项）；`python3 scripts/test_drop_rewards.py`（40 项，掉落奖励审计，详见 [docs/DROP_REWARD_AUDIT.md](docs/DROP_REWARD_AUDIT.md)）

## 六、邮件系统与管理接口

- 已按 3.8 客户端契约实现邮件系统（20227/15409/20816/23960 + 推送 20632/21273/29079，含过期扫描），文档见 [docs/MAIL_SYSTEM.md](docs/MAIL_SYSTEM.md)。
- 运营发信接口（设置 `WUWA_ADMIN_TOKEN` 后生效）：

```bash
curl -X POST http://127.0.0.1:5500/admin/mail/send \
  -H "X-Admin-Token: $WUWA_ADMIN_TOKEN" -H 'Content-Type: application/json' \
  -d '{"playerId":100000001,"template":"compensation"}'
```

- 模板与限制配置：`data/mail_templates.json`、`data/mail_config.json`；`compensation` 模板使用官服 `multitext` 文案 `Mail_400037_*`。
- 邮件回归：`python3 scripts/mail_regression.py`（30 + 2 项）。

## 六点五、审计报告整改记录

- 第 1–13 轮审计报告首轮整改见 [docs/AUDIT_REMEDIATION.md](docs/AUDIT_REMEDIATION.md)：协议解码异常帧、Seq 防重放、登录身份默认值、未注册 handler 异常、管理发信存档检查、任务节点/根节点校验与存档失败回滚。
- 本机回归：security 31/31、quest 17/17 + 6/6、encryption 5/5、mail 30/30 + 2/2、drop audit 40/40；尚未完成官方客户端端到端验证。

## 六点七、第二轮审计整改（基线 c4076ca）

- Seq 防重放修复：仅 Int32Max 回绕、拒绝 Seq=0、前向跳变上限（待官方验证）、64 帧窗口边界自测 `WUWA_SELFTEST_SEQ=1`（23/23）。
- 任务节点校验与全任务接口存档回滚；新增 `scripts/quest_save_failure_regression.py`（7/7）、`scripts/login_hmac_regression.py`（5/5）；安全回归 34/34。
- 默认严格骨架：未实现接口返回 Exception 帧，`WUWA_LEGACY_SKELETON=1` 可回退旧默认/回显；可选 `WUWA_LOGIN_SECRET` HMAC 登录；CRC 模式按会话首帧锁定，`WUWA_ALLOW_ZERO_CRC=1` 回退。
- 详情见 [docs/AUDIT_REMEDIATION.md](docs/AUDIT_REMEDIATION.md)、[docs/SECURITY_AES_ASSESSMENT.md](docs/SECURITY_AES_ASSESSMENT.md)、[docs/FEATURE_AUDIT_3_8.md](docs/FEATURE_AUDIT_3_8.md)。

## 六点八、全项目 3.8 LIVE 行为审计

- [docs/FEATURE_AUDIT_3_8.md](docs/FEATURE_AUDIT_3_8.md) 与 `data/feature_audit_3_8.json`：1324 协议映射 / 102 dedicated（A0 B33 C51 D18 E0）/ 1222 skeleton D；官服一致比例 0.00%。
- 复算脚本：`python3 scripts/feature_audit.py`。

## 七、已知边界

1. **通用骨架仍覆盖部分补全接口**：本版完整实现了登录/进世界、抽卡、角色养成、背包与兑换、商店、武器养成、声骸养成/洗练/精炼、副本结算、社交基础、世界基础等核心域；原 Node 版中约 60 个“补全世界化”的小接口（大量只回默认值/回显）仍由 `handler_plan.json` 驱动的通用骨架响应（`Q4n=0` + 同名字段回显）。它们不会再出现崩溃/无限刷，但没有逐个迁移其配表映射语义。若需要，可按同样的 handler 模式逐个补齐。
2. **客户端真机验证**：服务端传输/协议行为与原 Node 版一致（原回归全部通过），但真实客户端 `pakchunk999` 注入与真机联调仍需按原 `5_文档/真机验证清单.md` 走一遍。默认加密模式为 `h5n=2`（与原版 `WUWA_ENCRYPT_TYPE=2` 相同）；如果 3.8 真机在该模式下握手失败，可设 `WUWA_ENCRYPT_TYPE=0` 回退。
3. **证书**：沿用原包 `data/cert/login.pfx`（口令来自 `pass.txt`），仅适合本地/测试；公网请替换自签证书并改 `pass.txt`/`WUWA_PFX_PASS`。
4. **存档兼容**：直接读取原 Node 版 JSON 存档结构；首次启动会把 `next_id.txt` 写到存档目录。本项目 `data/players` 已清空，不会携带测试存档。
5. **未启用的可选规则**：物品兑换 `16929` 在没有 `data/exchange_costs.json` 时返回 `Q4n=2`（缺消耗配表）；声骸/武器皮肤要求已拥有（`p.phantomSkins` 或背包内有皮肤道具）。原 Node 版的全解锁是直接写状态，属于审计中的越权点。
6. **TCP 端口**：原版的 10012/30001/30002 为实验/探针通道且无鉴权、逐包同步落盘；本版默认只开 HTTP(S) 与 KCP 13100（客户端的实际登录/游戏链路），`/api/login` 返回 `tcpHosts: []`。如确有旧客户端需要 10012，可另行加带鉴权的 TCP 网关。

---

## 七、部署

见 `scripts/deploy.sh`（Linux systemd，参数化 IP，无硬编码地址）与 `docs/SECURITY_FIXES.md` 的部署加固清单。
