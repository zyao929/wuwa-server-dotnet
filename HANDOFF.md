# HANDOFF — 给下一位接手的 Agent / 开发者

## 1. 先做什么（零到可运行，约 1 分钟）

```bash
git clone https://github.com/zyao929/wuwa-server-dotnet.git   # 私有仓库，需要凭据
cd wuwa-server-dotnet
./scripts/bootstrap.sh          # 校验并解包 vendor/（配表 48MB、Linux/Win 自包含程序、测试证书）
./scripts/run.sh --dev         # 本地回归兼容模式（tok + 明文；只用于测试）
```

生产模式（局域网/公网，必须是显式配置）：

```bash
export WUWA_HOST=<对外可达 IP 或域名>
export WUWA_HTTP_BIND=0.0.0.0 WUWA_KCP_BIND=0.0.0.0
./dist/linux-arm64/wuwa-server
```

Windows：`dist\win-x64\wuwa-server.exe`（同样先设上述三个环境变量；不要加 `WUWA_DEV_MODE`）。
默认值：只监听 `127.0.0.1:5500`（HTTP）/`127.0.0.1:13100`（KCP），生产默认 `h5n=2`（AES-256-ECB + xor）。
端口：5500/tcp（HTTP）、13100/udp（KCP）、443/tcp（HTTPS，有证书时启用，无权限降到 8443）。

## 2. 怎么构建 / 跑测试

```bash
# 需要 .NET 9 SDK（本容器装在 /root/.dotnet/dotnet；普通环境直接用 dotnet）
DOTNET_gcServer=0 DOTNET_GCHeapHardLimit=0x40000000 /root/.dotnet/dotnet build -c Release
DOTNET_gcServer=0 DOTNET_GCHeapHardLimit=0x40000000 /root/.dotnet/dotnet run -c Release --project WuwaServer.csproj

# 自带的两套生产模式回归（不依赖外部仓库；使用 tools/node_ref_client 里的精简 Node 协议客户端 + dist 程序）
python3 scripts/security_regression.py     # 27 项：鉴权/越权/经济/抽卡/存档ID/动态index；结果 /tmp/wuwa_security_regression.log
python3 scripts/encryption_regression.py   # 5 项：默认 h5n=2 握手 + 双向 AES；结果 /tmp/wuwa_encryption_regression.log
python3 scripts/e2e_stress.py              # 13 项：生产模式登录→拉表→9 路加密并发→重启恢复；详见 docs/E2E_STRESS_REPORT.md
python3 scripts/mail_regression.py          # 32 项：邮件 4 请求+3 推送、错误码、过期扫描；详见 docs/MAIL_SYSTEM.md
python3 scripts/quest_regression.py         # 23 项：主线状态机/行为树/奖励/重启恢复；详见 docs/QUEST_SYSTEM.md
python3 scripts/quest_save_failure_regression.py # 7 项：任务存档失败回滚/重试
python3 scripts/login_hmac_regression.py    # 8 项：可选 HMAC 登录（含 nonce 重放）
python3 scripts/feature_audit.py            # 全项目 A/B/C/D/E 统计（102 dedicated / 1222 skeleton）
WUWA_SELFTEST_SEQ=1 dotnet bin/Release/net9.0/wuwa-server.dll  # 23 项：Seq 窗口自测
WUWA_SELFTEST_WIRE=1 dotnet bin/Release/net9.0/wuwa-server.dll # 4 项：FrameParser CRC 模式自测
python3 scripts/test_drop_rewards.py        # 40 项：掉落奖励包审计/递归/诊断；详见 docs/DROP_REWARD_AUDIT.md
```

当前结果见 `docs/TEST_RESULTS.md`（27/27、5/5，以及原协议链测试与审计数据）。

## 3. 仓库里有什么

| 路径 | 内容 |
|---|---|
| `src/`、`Program.cs`、`WuwaServer.csproj` | 全部 C#/.NET 9 服务端实现；`src/Services/MailService.cs` 邮件系统、`src/Services/QuestService.cs` 任务/行为树系统 |
| `ProtocolData/` | `protocol_final.proto`/`.tsv`（3919 条）+ 导出好的 `protocol_schema.json` |
| `data/` | `netdef.json`、`handler_plan.json`、`dropunit.json`、`phantom_mainprop_real.json`、`vision_recommend_real.json`、`cdn_cache/index_official.b64`、`mail_config.json`、`mail_templates.json`、`drop_rewards.json`（官方 droppackage 奖励）、`quest_config.json`、空 `players/` |
| `vendor/` | 压缩后的运行数据与自包含程序：`tables.tar.gz`（2353 张 CSV，48MB）、`wuwa-linux-arm64.tar.gz`（41MB）、`wuwa-win-x64.tar.gz`（43MB）、`login-cert.tar.gz`（测试证书）与 `SHA256SUMS` |
| `tools/node_ref_client/` | 从原 Node 版抽出的协议客户端（`proto.js` + `transport/{kcp,wire,crypto}.js` + protobufjs），供自带回归脚本使用 |
| `scripts/` | `bootstrap.sh`、`run.sh`、`run.cmd`、`deploy.sh`、`package_dist.sh`、`export_schema.js`、`setup_local_data.sh`、回归脚本 |
| `docs/` | **`FEATURE_STATUS.md`（官服功能实现/未实现清单 + 缺口交叉核查 + 下一优先级）**、`SECURITY_FIXES.md`（审计问题→修复）、`TEST_RESULTS.md`、`E2E_STRESS_REPORT.md`（并发/重启实测）、`TRANSPORT_CRYPTO.md`（AES-ECB 边界）、`MIGRATION_3.6_TECH.md`、`ORIGINAL_AUDIT_REPORT.md` |

> `Tables/`、`dist/`、`data/cert/` 在 `.gitignore` 中，是为了避免把 370MB 原文/100MB+ 未压缩程序和证书每次提交进 Git；它们的**可恢复副本**都在 `vendor/`。`bootstrap.sh` 会还原到原路径。**改完 `src/` 后**如果发布物也要更新，请执行：
> ```bash
> ./scripts/package_dist.sh
> tar -C . -czf vendor/tables.tar.gz Tables                       # 仅配表有变化时需要
> tar -C dist/linux-arm64 -czf vendor/wuwa-linux-arm64.tar.gz wuwa-server
> tar -C dist/win-x64 -czf vendor/wuwa-win-x64.tar.gz wuwa-server.exe
> ( cd vendor && sha256sum *.tar.gz > SHA256SUMS )
> ```

## 4. 架构速查

- `Program.cs` → `GameRuntime`：加载 `PbSchema`（`ProtocolData/protocol_schema.json`）→ `GameConfig`（`Tables/`）→ `PlayerStore`（`data/players/`）→ `Dispatcher`（读 `data/netdef.json` 建 req→rsp 映射）→ 安装骨架（`data/handler_plan.json`）→ `Services.RegisterAll` 注册核心服务 → 启动 `UdpKcpServer`（13100）+ Kestrel（`LoginHttpServer`）。
- `Pb.cs`：动态 protobuf 编解码，默认值语义对齐 protobufjs；支持 packed / map / nested。
- `Net.cs`：`Session.SendFrame`（AES + wire 编码 + KCP）、`GameLink.OnFrame`（只接受 type=1，解密/解码，构造 `Ctx`）、`Dispatcher.Dispatch`（全局 `Gate` 锁，保证经济操作原子）、`UdpKcpServer`（按 IP:port 会话、conv、限流/上限/空闲清理、10ms tick）。
- `Wire.cs`：`u24 len + type + seq + rpcId/msgId + crc`；Push 14 字节头；`FrameParser` 校验 CRC（CRC=0 按客户端 `CrcCheckDisable` 合同放行，非 0 但错误直接丢帧）。
- `Services/`：`LoginRole`（111/103/101/105/107、enterWorld 推送、角色养成）、`InventoryService`、`GachaService`、`ShopSocialWorld`、`WeaponService`、`PhantomService`、`CombatService`。
- `HttpServer.cs`：`/api/ping`、`/api/login`、`/api/CopyUserLogin`、`/health`、`/config.json`、`/api/getResourcePackageInfo`、`/<path>/index.json`（解密官方缓存 → 改写地址 → AES-256-CBC 重新加密返回）。

## 5. 不可回归的约束（改代码前先看）

0. **审计整改**：见 `docs/AUDIT_REMEDIATION.md`（含第二轮）；默认严格骨架，`WUWA_LEGACY_SKELETON=1` 回退；可选 `WUWA_LOGIN_SECRET` HMAC 登录；CRC 首帧锁定，`WUWA_ALLOW_ZERO_CRC=1` 回退；`WUWA_SELFTEST_SEQ=1` 运行 Seq 自测；`/api/login` 必须带 `userId`（`userName` 缺省=userId）；Seq 64 帧防重放；解码失败/未注册 handler 发 Exception 帧；21759/17608 存档失败快照回滚。
1. **鉴权**：103 只能用 `TokenStore.Resolve` 的 token（或仅 dev 模式下的 `WUWA_DEV_TOKEN`）；角色只按账号查找；105/107 只用 `session.PlayerId` 并校验 `accountId`；生产模式 101 一账号一角色。不要恢复按 `J9n` 名字绑定或请求 playerId 入游戏。
2. **存档**：`PlayerStore.Create` 必须启动扫描全部 `*.json` 取 `max+1`、写 `next_id.txt`、跳过已存在槽位、临时文件+rename 原子写。`100000001` 被覆盖就是回归。
3. **邮件**：见 `docs/MAIL_SYSTEM.md`；4 请求（20227/15409/20816/23960）+ 3 推送（20632/21273/29079）；状态位 bit0 已读 / bit1 已领 / bit2 收藏；错误码按客户端枚举；邮件 ID 全局唯一递增（int32，`data/mail_next_id.txt`）；运营发信 `POST /admin/mail/send`（需 `WUWA_ADMIN_TOKEN`）；过期扫描 `WUWA_MAIL_SWEEP_MS`（默认 15000ms，推送 29079）。
4. **任务**：见 `docs/QUEST_SYSTEM.md`；推送 18320/25205/17785/16786/23007/22070/28831；21759/17608 提交节点；错误码 600067/500032/500033；默认 `data/quest_config.json` provisionTypes=[1]（主线）；PreQuest/PreChildQuest/Item 严格、所属未实现系统的条件宽松；奖励读 `data/drop_rewards.json`（audit v2，`items` 为官方 DropPreview 固定奖励，缺失 value=0 跳过；空预览包状态见 `docs/DROP_REWARD_AUDIT.md`；分组奖励仅为候选，尚未确认）；`trees` 持久化 treeId 与节点状态。
5. **经济/养成**：所有消耗由服务端配表/内置成本决定；数量必须正数且先汇总校验再扣；`25666/17476/27747/27203/16929/29332/25904` 的安全逻辑见 `docs/SECURITY_FIXES.md`。新增发奖接口时：不能信任请求里的物品 id/数量/成本。
6. **抽卡**：5★ 概率用自增后的 `pity5`（不要 `+1`）；池类型以 `gachaviewinfo.Type` 判定（武器=3,5,6,8,10,12,14）；池号白名单 + 限定池时间窗；抽到武器写 `p.weapons`。
7. **传输**：Push 必须 `TYPE_PUSH=4`；Push 头 14 字节，其它 16 字节；帧最大 `0xFFFFF`；加密顺序 AES→xor（`Wire.cs`）；111 的 112 响应发出后再挂 cipher。
8. **配表**：`GameConfig` 用 RFC4180 解析；`lang_*` 目录优先级最低；`activitysign` 固定 `db_activity`；不要改回 `split(',')`。
9. **部署**：无硬编码 IP；`WUWA_HTTP_BIND`/`WUWA_KCP_BIND` 默认 `127.0.0.1`；生产默认 AES。证书是沿用原包的测试自签证书（口令在 `pass.txt`），公网部署应替换。

## 6. 已知边界 / 待办

- 约 60 个原“补全世界化”小接口目前走 `handler_plan.json` 驱动的通用骨架（默认值 + 同名字段回显、`Q4n=0`），没有逐个迁移配表映射语义；核心域（登录/抽卡/角色/背包/商店/武器/声骸/副本/社交/世界）已实现。
- 真实客户端 `pakchunk999` 注入与真机联调尚未完成（与原项目一致）；传输/协议已用原 Node 协议客户端回归（结果见 `docs/TEST_RESULTS.md`）。
- 旧 TCP 10012/30001/30002 实验通道已按安全策略移除；`/api/login` 返回 `tcpHosts: []`。
- 测试证书为本地测试用自签证书（CN=login1-sh.aki-game.com，至 2029-11-16），非生产凭据；请勿用于公网信任。
- `data/players` 默认空；`next_id.txt`、`mail_next_id.txt` 首次运行时生成。
- 邮件系统：`docs/MAIL_SYSTEM.md`；运营发信 `POST /admin/mail/send`（需 `WUWA_ADMIN_TOKEN`）；邮件 ID 全局递增（int32），过期扫描 `WUWA_MAIL_SWEEP_MS`（默认 15000ms，推送 29079）。
