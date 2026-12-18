# 迁移说明：为什么改为 .NET 9 / C#（鸣潮 3.6 之后的技术换代）

## 1. 背景证据

- 原包 `5_文档/鸣潮3.8私服-项目综合技术报告-20261116.md` §2.2「双版本契约」记录了 3.8 客户端结构：
  - APK 内：`libUE4.so` / `UnrealEngine.dll`（绑定层）
  - 资源区：`Aki.Game.dll` / `Aki.Core.dll` / `Aki.Protocol.dll`（业务层）
- 同文档 §5.4 标题为「切栈（C# → Zig 官方同构）」：此前已有 C# 服务端，因缺会话加密层被换成 Zig 版，再后来被 Node 版替代。
- 同文档 §8.5 记录客户端资源区 DLL 的 PE 元数据为 **.NET 9.0**（`BSJB`、`monodis` 不支持 .NET 9）。
- 客户端协议来源（`0_先读我.md`/`5_文档/数据来源与工具索引.md`）同样是 `Aki.Protocol.dll` 反编译。

结论：鸣潮 3.6 版本之后客户端业务层的技术换代方向是 **.NET / C#（.NET 9）**。本服务端随之迁移到 .NET 9 + C#，协议契约仍遵循 `Aki.Protocol` 消息名/msgId/字段（由原包 `protocol_final.proto`/`.tsv` 与 `protocol_schema.json` 驱动）。

## 2. 迁移策略

1. **协议层**：保留原 3919 条 msgId 与 5265 个类型；导出 `protocol_schema.json`（messages/types），C# 实现动态 protobuf 编解码器（varint/fixed/string/bytes/repeated/packed/map/nested），与 protobufjs 的默认值语义对齐。
2. **传输层**：UDP 13100 + KCP（C# 移植自原纯 JS 实现，保持 MTU 1400、窗口 256/256、NoDelay(1,10,2,1)、stream 分帧行为一致）；帧格式 `u24 len + type + seq + rpcId/msgId + CRC32` 与 Push 14 字节头保持一致；AES-256-ECB + xor 扰动会话加密由 .NET `Aes` 实现。
3. **登录/HTTP**：ASP.NET Core Kestrel（.NET 9）实现 `/api/ping`、`/api/login`、`/api/CopyUserLogin`、动态加密 `index.json`、`/config.json`、`/api/getResourcePackageInfo`、`/health`。
4. **配置与存档**：RFC4180 CSV 解析 + 索引；存档 JSON 保持与原版完全兼容（可直接读取 `data/players/*.json`）。
5. **业务层**：核心域按 C# 服务重写并修复全部审计问题；其余接口由 `handler_plan.json` 自动注册通用骨架，后续可按 `Register(msgId, ctx => ...)` 逐个替换为强类型业务实现。

## 3. 后续如何直接接入 Aki.Protocol（可选）

如果拿到与目标客户端匹配的 `Aki.Protocol.dll`，可以：

- 用 `ilspycmd`/`dotnet` 反射列出 `NetMessageAttribute` 对应的消息 ID 与类型；
- 在 `ProtocolData/protocol_schema.json` 的同结构下生成 schema，或引入 `protoc` 生成强类型 C# 消息；
- 本项目的 `PbSchema`/`PbCodec` 与 handler 签名只依赖 `JsonObject`，可以逐步替换为强类型消息而不改传输层。

## 4. 未采用的路径

- 不复用旧 Node.js/JS 运行时，不保留旧的同步 raw 帧日志与实验 TCP 网关；
- 不在仓库内携带客户端 613MB 裸 DB / 43MB JS 等素材目录（只保留运行所需的 2353 张配表、协议文件与少量解码 JSON）。
