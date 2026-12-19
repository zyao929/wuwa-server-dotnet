# 3.8 LIVE 传输加密与消息认证评估（第二轮）

依据：3.8 客户端 `Core/Net/Net.js` 与客户端帧格式（`Net.js` 中 `SetEnType(2,111/112)`、`SetK(key)`、`Connect(..., DisableCrc)`），以及服务端 `src/Wire.cs` / `src/Services/LoginRole.cs` / `tools/node_ref_client/transport/*`。

## 已确认的协议事实（源码/客户端）

- 111 请求/112 响应会协商加密：112 返回 `h5n=2` 与 32 字节 `Z4n`（服务端 `LoginRole`）。
- 帧格式：`u24 len + u8 type + u32 seq [+ u16 rpcId] + u16 msgId + u32 crc + payload`；Request/Response/Exception 头 16 字节，Push 头 14 字节（`Wire.cs`、客户端格式注释）。
- 加密：AES-256-ECB(PKCS7) + 单字节 XOR 流（`Wire.SessionCipher`），key 长度 32，XOR 索引由 `seq % len` 决定；CRC32 覆盖的是**加密后的 payload**（`Session.SendFrame` 先加密再 `Wire.EncodeFrame`）。
- 客户端请求 `SeqNo`：`Net.js OX()` 使用 `hX < Int32Max ? ++hX : (hX = 1)`，首帧为 1，到 2147483647 后回到 1；底层 KCP 流为有序模式（`SetKcpStream(true)`）。
- `DisableCrc`：客户端从 `KuroVariableFunctionLibrary.GetBoolValue("DisableCrc")` 取值并传给 KCP connect；KCP 错误码 `-4` 时也会把 `DisableCrc` 置真。零 CRC 既可能表示禁用校验，也可能是空 payload 的 CRC32(empty)=0。

## 缺少认证的影响

- AES-256-ECB 无 IV/nonce、无完整性标签；XOR 流仅依赖 `seq` 明文；CRC32 不是 keyed MAC。
- 攻击者即使不知道 key，也可以在不知道明文的情况下翻转密文位并重新计算 CRC32；AES-ECB 还允许块重排/块替换（相同明文块得到相同密文）。在拿到握手 112 的 `Z4n` 时（当前 112 中 `Z4n` 明文携带，属于客户端契约），知道 key 即可伪造任意帧。
- **共享密钥不等于可信身份**：111/112 的 `Z4n` 是服务端下发给客户端（明文在 112）的传输加密密钥，任何能发起/观察握手的客户端都能获得；它只能提供信道加密，不能证明客户端/账号身份。HTTP `/api/login` 的 userId 也是客户端自报；可选 `WUWA_LOGIN_SECRET` HMAC 只是服务端与启动器/share secret 的共享密钥认证，并非官方账号票据体系。
- 现有 64 帧 Seq 滑动窗口只能防重放，不等于消息认证（攻击者可直接用新的 Seq）。

## 本轮在不改客户端协议前提下的改进

1. `FrameParser` 对空 payload 的 CRC=0 视为合法（CRC32(empty)=0），避免误拒正常空请求（如 17423/22643）。
2. CRC 模式由 `FrameParser.Push` 在**逐帧解析循环内**判定（修复首帧/批量 chunk 时序）：首个非空 payload 帧 CRC=0 进入零 CRC 模式，首个非空 payload 帧合法非 0 CRC 进入 CRC 模式；空 payload 的 CRC32(empty)=0 合法且不锁定模式；同批 chunk 后续非空零 CRC 帧按已确定模式校验。设置 `WUWA_ALLOW_ZERO_CRC=1` 可回退旧行为。仍标记**官方服务端 CRC 切换行为待翻包验证**。
3. `Session.AcceptSeq`: 拒绝 Seq=0；64 帧窗口边界修正；只有 `RecvSeqMax==0x7FFFFFFF` 时允许回绕到小 Seq；前向跳变上限 1,000,000（安全上限，待官方确认，用于防止伪造远未来 Seq 重置窗口）；首帧任意非 0 Seq 接受（兼容新会话/重连）。
4. 不修改 111/112 字段、不修改 AES/XOR、不添加 HMAC 到线上帧，保持 3.8 LIVE 客户端兼容。

## 仍待官方证据的项

- 真实 3.8 LIVE 客户端在 `DisableCrc` 切换、断线重连重发缓存帧时的 Seq 边界行为（客户端 `ReconnectSuccessAndReSend` 会重发未确认消息）仍需官方抓包验证。
- 官方服务端是否对未确认帧保留更大的 Seq 窗口、是否要求严格单调 +1，待验证。
- 若要引入 AEAD/HMAC，客户端协议没有对应字段/协商，需同时改客户端或封装在 payload 层；本轮未改。
