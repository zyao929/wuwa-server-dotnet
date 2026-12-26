# R4-00B 可复现 4.0 LIVE 协议提取工程

- **任务 ID：** `R4-00B`（见 `docs/DEEPSEEK_TASK_R4_00B_REPRODUCIBLE_ANDROID_EXTRACTION.md`）
- **执行者：** `Antigravity`
- **工作分支：** `upgrade/wuwa-4.0-live`（严禁覆盖 `ProtocolData/candidate_4_0/` 与 `main`）

## 目录职责

```text
scripts/protocol_extraction_4_0/
  README.md                 # 本操作手册
  config.example.json       # 参数化配置模板（无写死路径）
  requirements.txt          # 固定版本 Python 依赖
  extract.py                # 统一入口：输入登记 → 协议源发现 → 提取 → 生成 → 差异对比 → 哈希清单
  tools/
    apk_inspector.py        # APK/XAPK/ZIP/OBB/目录元数据、二进制 AXML、ABI 与签名证书提取
    diff_candidate.py       # 与 ProtocolData/candidate_4_0/ 的 5 分类结构化差异工具
tools/protocol40/ProtocolIlInspect/
  ProtocolIlInspect.csproj  # 零外部依赖 .NET 8 BCL (System.Reflection.Metadata) 项目
  Program.cs                # 静态读取 DLL 元数据 + WriteTo/FieldCodec IL，恢复嵌套枚举/optional/packed/精确整型
```

## 1. 干净环境依赖安装

### 必需运行时
- Python **3.12+**
- .NET SDK **8.0+**（用于构建并运行 `tools/protocol40/ProtocolIlInspect`，零 NuGet 依赖，无需预装 `Google.Protobuf.dll`）
- 可选：`keytool`（JDK 自带，APK v1 签名证书回退检查）

### Python 虚拟环境（隔离复跑推荐）

```bash
python3 -m venv /tmp/wuwa_r4_00b_venv
source /tmp/wuwa_r4_00b_venv/bin/activate
pip install --no-cache-dir -r scripts/protocol_extraction_4_0/requirements.txt
```

> **说明：** 若离线或仅解析已解包目录/独立 DLL，核心流程（ZIP/AXML 解析、.NET IL 提取、Proto 生成、5 分类差异）仅依赖 Python 3.12 标准库与 .NET SDK；安装 `requirements.txt` 中的 `androguard==4.1.4` 可完整解析 APK Signature Scheme v2/v3 证书。
>
> **关于不可再分发二进制：** 本目录不提交任何专有 Oodle 二进制、完整 APK 或游戏解包资产。若需要解压使用 Oodle 压缩的 `.pak` 文件，请按合法渠道在本地自行准备匹配 CPU 架构的 Oodle/ooz 动态库，并通过配置文件或命令行参数传入。

## 2. 运行提取（非破坏性）

默认情况下，若目标 `--out-dir` 已存在且非空，脚本将**拒绝覆盖**（退出码 4），避免破坏既有结果。

### 方式 A：命令行参数

```bash
python3 scripts/protocol_extraction_4_0/extract.py \
  --input /path/to/user_provided_android_4_0.apk \
  --hotpatch-pak /path/to/pakchunk18-Android_ASTC_P.pak \
  --hotpatch-note "Official Android 4.0 LIVE hotpatch pak (SHA-1 verified against ManifestResource.txt)" \
  --out-dir ProtocolData/extraction_4_0_rerun \
  --log-dir logs/protocol_extraction_4_0 \
  --provided-at-utc 2026-12-26T04:10:57Z \
  --channel-note "official Android 4.0 package"
```

> 若输入为仅含基础 OBB 的 Android APK（不含 `Aki.Protocol.dll`），脚本会自动扫描 OBB 内 5 个 `.pak` 索引并如实记录；传入从官方 Android 热更清单核验下载的 `--hotpatch-pak pakchunk18-Android_ASTC_P.pak` 后，脚本会按 Kuro v12 格式自动解包并逐项校验 SHA-1，再将 `Aki.Protocol.dll` 送入 `ProtocolIlInspect`。

### 方式 B：配置文件

```bash
cp scripts/protocol_extraction_4_0/config.example.json /tmp/r4_00b_config.json
# 编辑 /tmp/r4_00b_config.json 中的 input_path 与元数据后运行：
python3 scripts/protocol_extraction_4_0/extract.py --config /tmp/r4_00b_config.json
```

## 3. 输出结构与产物校验

运行完成后将在 `--out-dir` 与 `--log-dir` 生成：

- `source_manifest.json`：输入文件名、字节数、SHA-256/SHA-1/MD5、内部 `AndroidManifest.xml` 元数据、ABI、签名证书摘要（读不到明确写 `unknown`）及热更 `.pak` 哈希登记。
- `extraction_manifest.json`：发现的协议来源、OBB 基础包索引扫描、热更包逐项解包 SHA-1 校验、每步命令/退出码/耗时、完整失败列表（绝不静默跳过）。
- `raw_metadata/protocol_il_inspect.json.gz`：确定性 gzip（`mtime=0`）封装的零依赖 .NET 元数据 + IL 扫描原始结果。
- `proto/`：确定性生成的 `protocol_schema.json`、`protocol_enums.json`（保留嵌套 `+Types+ENUMS`）、`protocol_final.proto`、`protocol_final.tsv`、`netdef.json`。
- `reports/field_wire_evidence_ledger.json`：逐字段 wire 证据账本（明确区分 `il_confirmed` 与 `clr_only_unresolved`，不猜测推断）。
- `reports/diff_vs_candidate_4_0.json`：与只读基线 `ProtocolData/candidate_4_0/` 的 5 分类结构化差异。
- `file_hashes.json`：所有输出文件的字节数与 SHA-256。
- `logs/protocol_extraction_4_0/{extraction.log,errors.log,environment.txt}`：完整执行日志、错误日志与环境快照。

## 4. 干净环境复跑与确定性对比

在第二个隔离环境（如新建 venv 或容器）使用**同一份输入文件（核对 SHA-256 一致）**输出到新目录，然后比对确定性产物哈希：

```bash
python3 scripts/protocol_extraction_4_0/extract.py \
  --input /path/to/user_provided_android_4_0.apk \
  --hotpatch-pak /path/to/pakchunk18-Android_ASTC_P.pak \
  --hotpatch-note "Official Android 4.0 LIVE hotpatch pak (SHA-1 verified against ManifestResource.txt)" \
  --provided-at-utc 2026-12-26T04:10:57Z \
  --channel-note "official Android 4.0 package" \
  --out-dir /tmp/r4_00b_clean_rerun \
  --log-dir /tmp/r4_00b_clean_logs

python3 - <<'PY'
import json, pathlib
a = json.loads(pathlib.Path("ProtocolData/extraction_4_0_rerun/file_hashes.json").read_text())["files"]
b = json.loads(pathlib.Path("/tmp/r4_00b_clean_rerun/file_hashes.json").read_text())["files"]
deterministic = [k for k in sorted(set(a) | set(b)) if k == "source_manifest.json" or k.startswith(("proto/", "raw_metadata/", "reports/"))]
mismatches = [k for k in deterministic if a.get(k) != b.get(k)]
print(f"checked={len(deterministic)} mismatches={len(mismatches)}")
if mismatches:
    raise SystemExit(1)
PY
```

> **非确定字段说明：** `extraction_manifest.json` 中的 `duration_sec` 以及 `logs/*.log` 中的 UTC 时间戳会随执行时间变化；`source_manifest.json`（传入相同 `--provided-at-utc`/`--channel-note`/`--hotpatch-note` 时）、`proto/`、`raw_metadata/` 与 `reports/` 下的全部协议产物与差异报告均为确定性输出。
