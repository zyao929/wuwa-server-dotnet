# R4-00B 阶段报告：Android 4.0 客户端协议重新提取与可复现工程建设

- **任务 ID：** `R4-00B`（见 `docs/DEEPSEEK_TASK_R4_00B_REPRODUCIBLE_ANDROID_EXTRACTION.md`）
- **执行者：** `Antigravity`
- **当前状态：** **`BLOCKED_WAITING_FOR_INPUT`**
- **工作分支：** `upgrade/wuwa-4.0-live`
- **基线 Commit：** `76153b531d8cb01fb01d9c645af27606402d070a`
- **日期：** `2026-12-26`

> **严格合规声明：** 截至本提交，用户尚未向本执行环境提供 Android 4.0 客户端安装包（已核实 `/home/antigravity/upload` 不存在，工作区无新增 APK/OBB/DLL 输入）。按 R4-00B §0 与 §7 硬性要求，**严禁虚构输入文件、哈希、版本号或 `ProtocolData/extraction_4_0_rerun/` 提取产物**；本提交仅交付已通过构建与临时目录冒烟验证的可复现提取工程框架及输入接收清单，并明确标记状态为 `BLOCKED_WAITING_FOR_INPUT`，待收到真实安装包后再执行实际拆包、差异分析与干净环境复跑验收。

---

## 1. 本轮已完成的可复现提取工程（框架就绪，E1 实测通过）

| 路径 | 职责 | 验证状态 |
|---|---|---|
| `scripts/protocol_extraction_4_0/README.md` | 干净环境安装、运行、产物说明、非破坏性重跑与确定性哈希核对指南 | E2 审查 |
| `scripts/protocol_extraction_4_0/config.example.json` | 参数化配置模板（无写死临时云电脑路径） | E2 审查 |
| `scripts/protocol_extraction_4_0/requirements.txt` | 固定版本 Python 依赖（`androguard==4.1.4`, `asn1crypto==1.5.1`, `cryptography==50.0.2`, `loguru==0.7.3`） | E2 审查 |
| `scripts/protocol_extraction_4_0/extract.py` | 统一提取入口：输入登记→动态协议源发现→.NET IL 元数据提取→确定性生成→5 分类差异→文件哈希清单与日志 | **E1 冒烟测试通过**（`/tmp` 临时空 ZIP，退出码 0；保护 `candidate_4_0` 退出码 3；非破坏防覆盖退出码 4） |
| `scripts/protocol_extraction_4_0/tools/apk_inspector.py` | APK/XAPK/ZIP/目录完整性、SHA-256/SHA-1/MD5、纯 Python 二进制 `AndroidManifest.xml` (AXML) 解析、ABI 与签名证书提取（读不到一律标 `unknown`） | **E1 冒烟测试通过** |
| `scripts/protocol_extraction_4_0/tools/diff_candidate.py` | 与只读基线 `ProtocolData/candidate_4_0/` 的 5 分类结构化差异工具（`CONFIRMED_CORRECTION` / `NEWLY_EXTRACTED` / `FORMAT_OR_GENERATOR_CHANGE` / `UNRESOLVED` / `POSSIBLE_VERSION_OR_PLATFORM_DIFFERENCE`） | **E1 自差实测通过**（对 `candidate_4_0/protocol_schema.json` 自比对 0 差异，退出码 0） |
| `tools/protocol40/ProtocolIlInspect/` | 零外部依赖 `.NET 8` BCL (`System.Reflection.Metadata`) 静态元数据 + IL 检查器：无需加载 DLL、无硬编码 `Google.Protobuf.dll` 路径；同时恢复顶层/子命名空间/嵌套 `+Types+ENUMS` 枚举、`Has*` 显式 `optional`，并扫描 `WriteTo`/`InternalWriteTo`/`.cctor` (`FieldCodec.For*`、`WriteRawTag`) 以实证区分 `int*`/`sint*`/`fixed*`/`sfixed*` 与 `packed`（无 IL 证据保持 `clr_only_unresolved`，绝不猜测） | **E1 构建通过**（`dotnet build -c Release`：**0 Warnings, 0 Errors**） |

---

## 2. 本执行环境实测能力与磁盘准备

- **操作系统 / 架构：** Linux Ubuntu 24.04 `x86_64`
- **可用磁盘空间：** `84 GB`（足以存放完整 1.4 GB APK/OBB 及解包临时目录）
- **运行时与工具：**
  - Python `3.12.16`（已预装 `cryptography==50.0.2`；可在隔离 `venv` 按 `requirements.txt` 安装 `androguard==4.1.4` 等）
  - .NET SDK `8.0.134` & `10.0.115`（`ProtocolIlInspect` 已原生编译运行，无需 proot workaround）
  - `java` / `keytool` / `unzip` 已就绪
- **提前披露的架构/拆包依赖提醒：**
  - 仓库既有 `scripts/tools/` 中的 Oodle/ooz 动态库为 `linux-arm64`（`liboo2corelinuxarm64.so.9`, `libooz.so`）与 `win-x64`（`oodle-data-shared-win64.dll`），**本机为 `linux-x86_64`**。若后续收到的包内 `.pak` 使用了 Oodle 压缩且需要解包，需额外准备匹配 `linux-x86_64` 的解压库（不提交专有二进制到 Git）。
  - 结合 R4-00 审计实证：此前的基础 Android 4.0.1 APK+OBB 的 64,918 项 pak 资源中不含 `Aki.Protocol.dll` 或 `Protocol.js`（业务程序集位于热更包或 PC `pakchunk18`）。收到用户提供的安装包后，将先严格登记并全量扫描该包内部实际结构，如实报告是否包含协议定义，绝不预设目录结构。

---

## 3. 输入接收清单（等待用户提供）

请用户提供真实安装包（任选方式：直接上传 / Google Drive 链接 / 可访问下载源），并附带以下来源信息（未提供项将严格记录为 `unknown`）：

- [ ] 待测 Android 4.0 客户端安装包文件（APK / XAPK / OBB，或含热更资源/`Aki.Protocol.dll` 的整包归档）
- [ ] 提供时间与获取渠道说明（仅记录用户明确陈述，不自行推测）
- [ ] 如包内含加密 `.pak` 且需要从 `.pak` 内部提取，请一并说明密钥获取方式（密钥绝不提交进 Git）

---

## 4. R4-00B §10 交付状态摘要

1. **状态：** `BLOCKED_WAITING_FOR_INPUT`
2. **输入安装包信息及 SHA-256：** 尚未收到输入文件（`NOT_RECEIVED`，未伪造任何占位值）
3. **实际执行的命令和环境：**
   - `dotnet build tools/protocol40/ProtocolIlInspect/ProtocolIlInspect.csproj -c Release --nologo` → exit `0`（0 warnings, 0 errors）
   - `python3 -m py_compile scripts/protocol_extraction_4_0/extract.py scripts/protocol_extraction_4_0/tools/apk_inspector.py scripts/protocol_extraction_4_0/tools/diff_candidate.py` → exit `0`
   - `/tmp` 临时目录冒烟与保护护栏测试（`guard_candidate_4_0` exit `3`、`smoke_run_1` exit `0`、`non_destructive_guard` exit `4`、`diff_candidate` 自差 `0` 差异 exit `0`）
4. **提取成功/失败/未知/跳过数量：** `NOT RUN`（等待输入）
5. **两个嵌套枚举与 7,605 字段处理结果：** 工具链已针对性实现（`ProtocolIlInspect` + `extract.py` 保留 `+Types+ENUMS`、解析 `WriteTo`/`FieldCodec` IL 并生成 `field_wire_evidence_ledger.json`），实际数据运行 `NOT RUN`（等待输入）
6. **与旧候选产物差异：** `NOT RUN`（`diff_candidate.py` 已就绪，只读保护 `ProtocolData/candidate_4_0/` 已生效）
7. **干净环境复跑结果：** `REPRODUCIBILITY_NOT_VERIFIED`（等待输入；收到真实安装包后将在独立 `venv` 中执行第二次复跑并逐文件比对 SHA-256）
8. **仓库保护核查：** 未修改 `main`，未改动 `ProtocolData/candidate_4_0/`，未写入任何虚假提取产物或二进制
9. **下一步建议：** 用户提供 Android 4.0 客户端安装包（如已有热更 `ScriptAssemblies`/`Paks` 可一并提供）后，立即执行 `extract.py` 登记→提取→差异分析→干净环境复跑并更新本报告至 `COMPLETED`/`PARTIAL`。
