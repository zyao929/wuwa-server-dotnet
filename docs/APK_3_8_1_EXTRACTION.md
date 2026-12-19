# 3.8.1 官方 APK 资源解析修复报告（pak 索引 / 267 失败 / 全量验证）

输入：用户提供的 `base(1).apk`（唯一安装包基准，未替换、未混入其他版本 APK）。
- 大小：1,396,149,288 B
- SHA-256：`f2ac815e7db8e781b0acee4e0347b4f927dea329841feff1c93c4dee5f495c77`
- package：`com.kurogame.mingchao`；versionName **3.8.1**；versionCode `183728904`；Android/arm64-v8a/ASTC
- OBB：`assets/main.obb.png`，1,255,943,523 B，SHA-256 `36fd0c626fd7a19894bda4f48ecc98ead75a1bfefbc458495ad82286c4551110`
- 全部 7 个 pak 的 SHA-1 均与 `PakManifest.txt` 一致

机器可读结果：
- `data/baseline_provenance/apk38_20261219/extraction_manifest.json`（最终统计、APK/OBB/pak hash、验证状态、可重复性）
- `data/baseline_provenance/apk38_20261219/files_manifest.jsonl.gz`（**84,559 条逐文件完整清单**，含路径、块、偏移、大小、SHA1/SHA256、状态、结构检查、输出路径）
- `data/baseline_provenance/apk38_20261219/previous_failures.json`（**267 个旧失败文件逐项记录**）
- `data/baseline_provenance/apk38_20261219/pak_index_diagnostics.json`（106/113 逐项诊断）
- `data/baseline_provenance/apk38_20261219/pakchunk106_files.txt`（22 条）、`pakchunk113_files.txt`（732 条）
- `data/baseline_provenance/apk38_20261219/external_keys.json` 与 `official_keys/`（官方外部 key 来源/哈希/恢复出的 14 个 key）
- `data/baseline_provenance/apk38_20261219/node_crosscheck.json`、`oodle_crosscheck.json`
- `data/baseline_provenance/apk38_20261219/extraction.log`（实际命令、退出码、原始日志）
- `data/baseline_provenance/apk38_20261219/repeatability.json`（两次干净提取比较结果）

## 一、pakchunk106 / 113 索引诊断与修复

旧失败原因：旧工具始终只用内置的默认 AES key 解 index；106/113 的 index 使用外部 key，解密后 SHA-1 与 footer 不一致，所以被判为 `index_parse_failed`。

逐项诊断（完整数据见 `pak_index_diagnostics.json`）：

| 项 | pakchunk106 | pakchunk113 |
|---|---|---|
| 文件大小 (B) | 7,197,961 | 72,633,197 |
| pak version | 12 | 12 |
| footer index offset | 7,195,436 | 72,582,976 |
| index size (B) | 816 | 15,824 |
| footer Index SHA1 | `b4a8fa29d1908e4f2a554f189ebcad7cdf6f03d4` | `c2328cc8341a2c088f1f79cdcc5091362edd882c` |
| footer EncryptionKeyGuid | `4dfa5951c74cb22824337aafd46d92d7` | `cee72f20021a12303586baf8d11f4427` |
| footer bEncryptedIndex | true | true |
| 默认 key 解密 index SHA1 | `cd2157c41f5c7964fee6f2330cac0f5e3b55836e`（不匹配） | `d80fe85ffb55f7dee58c3707e8545c62018b7d77`（不匹配） |
| 外部 key UUID | `5159fa4d-28b2-4cc7-af7a-3324d7926dd4` | `202fe7ce-3012-1a02-f8ba-863527441fd1` |
| 外部 key (hex) | `f48feb587d81f706200b96a7eea1837326ee0e20a1f6c559a00f3eba0dc842df` | `842c1c857ef282fa5aa3e757c889211b0bd4030586a4f9c30653cd0925283fbb` |
| 解密 index SHA1 | 与 footer 完全一致 | 与 footer 完全一致 |
| 成功解析文件数 | 22 | 732 |

外部 key 来源（官方 CDN，非第三方 APK）：
1. APK 内 `Client/Config/DefaultKuroPakKey.ini` 明确 `bNeedExternalKeys=True`、`PakMountedEvents=101..114`。
2. 官方 CDN `.../kbPMKpDKmsKhEOtqa6C87q4MzxVaWQmc/Android/KeyList_3.8.0.json`（`package version` 3.8.0；本 APK 使用该基础包外部 key 列表）：SHA-256 `e32b0177eb723083e4383af887d305e2ac5a2a6e352e02fa332eb453132fbdb5`；用与官方 index 相同的 AES-256-CBC 参数解密，得到 `Hash/Random/Key/UpdateTime`。
3. 按客户端 `PakKeyUpdate.js` 公式下载官方 `.../Android/client_key/3.8.0/nluwnMRPHbYNINbnyy/PakData`（SHA-256 `73fe0037c320d830193a5cdb6a1377bc4579459c55c6e835a586c745b43a2fb3`；SHA-1 `2591c9b46b932623635053eadfc5fa24695c6660` = KeyList.Hash）。
4. `KeyList.Key`（base64 128 B）按小端 RSA 模数、e=65537 对 PakData 的 14 行做 PKCS#1 v1.5 公钥恢复，每行得到 `uuid,base64(32-byte key)`。14 个 key 全部保存于 `external_keys.json`。
5. 106/113 的 key 由“解密 index SHA-1 == footer Index SHA-1”确定；不是猜测。
6. 逐项诊断还确认：index offset/size 未越界、AES-256-ECB 解密、footer 版本 12、GUID/加密标记字段位置均与 Kuro v12 一致；默认 key 的 SHA-1 不匹配，替换为对应外部 key 后完全匹配。

## 二、267 个旧失败文件修复

旧失败总数 **267**（与旧报告一致）：

| pak | 旧失败数 | 总文件 |
|---|---:|---:|
| pakchunk0 | 16 | 8161 |
| pakchunk1 | 63 | 3401 |
| pakchunk23 | 188 | 51427 |

按压缩/类型：Zlib 3、Oodle 264；`.uexp` 215、`.ubulk` 49、`.ini` 3。全部逐项记录在 `previous_failures.json`，每条包含：来源 pak、相对/完整路径、资源类型、压缩算法、块数、块偏移/压缩长度、expected size、stored SHA-1、旧错误、失败原因、修复方法、新状态、新 size/SHA1 校验、提取 SHA-256、最终校验结果。

根因与修复：
1. **AES 加密前缀被错误地“一次性消耗”**：`customData=0` 表示全量加密，`2` 表示 entry 前 `0x800` 字节加密；旧逻辑在首块后把 `limit` 置 0，导致后续块直接用密文解压。现在按 entry 跨块累计/消耗加密长度（已加密块按 16 字节对齐长度扣减），Zlib 与 Oodle 均按块单独解压并拼接。
2. **未压缩 entry 旧逻辑写出 0 字节**：旧提取器对 `method=None` 时 `blocks=[]`，直接写出空文件却统计成功。这不在旧 `failed` 计数内，但本轮一并修复：
   - `custom0` 加密整块：按对齐密文 AES 解密后截取 `usize`；
   - `custom2` 部分加密：仅解密前 `0x800` 字节，其余保持明文（PNG 实例经全部 chunk CRC 校验）；
   - `custom4` 未加密 DLL：数据头 53 字节按 16 字节对齐到 **64 字节**后才是数据（`MZ/PE` 校验通过）；
   - `custom0` 未加密：数据从 `off+53` 开始。
3. **头哈希规则校准**：
   - 压缩 entry：SHA-1 覆盖全部存储块密文（含 16 字节对齐填充，总长等于 data header csize）；
   - `method=None + custom2`：SHA-1 只覆盖前 `0x800` 字节密文；
   - `method=None + custom0/custom4`：SHA-1 覆盖 `raw[:csize]`（不含对齐尾部填充）。
   所有 84,559 条均有存储 SHA-1 重算核对。
4. **Oodle 解码**：
   - 使用官方 Oodle 2.9.10 aarch64 动态库 `scripts/tools/liboo2corelinuxarm64.so.9`（SHA-256 `161a8ecca8cc2d4ea6469779c2cc529ed5bb2765d99466273c29fdbef4657374`），经 `OodleLZ_Decompress` ctypes 14 参数调用（fuzzSafe=1、checkCRC=1、threadPhase=3）。
   - 全量扫描 76,226 个 Oodle entry 的首块：全部 header `8c06`（Kraken 系列）。官方 Oodle 库支持 Kraken/Mermaid/Selkie/Leviathan；同时用旧 Kraken 专用 `libooz.so` 在修正解密后也能解码全部 76,226 个 entry，说明旧 267 失败的核心是加密前缀/分块逻辑，不是本 APK 存在非 Kraken 编解码器。两个解码库的输出在 3 个样本上逐字节一致（见交叉验证）。
5. **独立数据头校验**：对每个 entry 比较 index entry 与 data header 的 offset/csize/usize/method/block count/块长度；同时校验 stored SHA-1、解压块数、每块 expected/output 长度、最终输出大小。

## 三、最终完整性统计（脚本动态生成）

| pak | 索引记录 | 应提取 | 写出 | size 通过 | hash 通过 | 结构校验通过 | 二进制 nonempty | 未知格式 | 失败 | 跳过 | 重复路径 | 解压字节 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `pakchunk0` | 8161 | 8161 | 8161 | 8161 | 8161 | 6164 | 1954 | 43 | 0 | 0 | 0 | 196,334,410 |
| `pakchunk0optional` | 2 | 2 | 2 | 2 | 2 | 0 | 0 | 2 | 0 | 0 | 0 | 961,664 |
| `pakchunk1` | 3401 | 3401 | 3401 | 3401 | 3401 | 1707 | 1690 | 4 | 0 | 0 | 0 | 386,910,421 |
| `pakchunk106` | 22 | 22 | 22 | 22 | 22 | 14 | 8 | 0 | 0 | 0 | 0 | 8,041,888 |
| `pakchunk113` | 732 | 732 | 732 | 732 | 732 | 426 | 306 | 0 | 0 | 0 | 0 | 92,445,171 |
| `pakchunk23` | 51427 | 51427 | 51427 | 51427 | 51427 | 25682 | 25745 | 0 | 0 | 0 | 0 | 1,288,921,440 |
| `pakchunk3` | 20814 | 20814 | 20814 | 20814 | 20814 | 20814 | 0 | 0 | 0 | 0 | 0 | 74,254,855 |
| **合计** | **84559** | **84559** | **84559** | **84559** | **84559** | **54807** | **29703** | **49** | **0** | **0** | **0** | **2,047,869,849** |

- 对账字段（逐 pak 在 `extraction_manifest.json` 中同时给出）：`index_parse_success=true`、`index_parsed_entries=should_extract`、`decompressed_ok=written_ok=size_ok=sha1_ok=should_extract`；7/7 个 pak 索引解析成功（7/7），84,559/84,559 条索引记录解析成功，84,559/84,559 解压成功，84,559/84,559 写出成功，84,559/84,559 大小通过，84,559/84,559 SHA-1 通过，结构校验 54,807，二进制 nonempty 29,703，未知格式 49，失败 0，跳过 0，重复 0。
- 全部 84,559 个文件：index 解析成功、解压成功、写出成功、输出大小等于索引预期、输出 SHA-256/SHA-1 与清单一致；存储原始数据 SHA-1 全部从 pak 重新读取核对通过。
- **结构校验通过 54,807**：UTF-8 文本/JS、JSON、PNG（整块 CRC 与 IEND）、PE/DLL、UAsset/Umap magic、.res magic、字体、RIFF/WAVE、BNK、SQLite、locres、uplugin/uproject JSON 等。
- **二进制 nonempty 29,703**：`.uexp` 29,286 + `.ubulk` 410 + 其他无独立语义校验的二进制（如 `.bin`、`.uptnl`、`.ushaderbytecode`）；其大小/存储 SHA-1/解压已通过，但未做完整语义解析，单独标记，不计入结构校验通过数。
- **未知格式 49**：`.brk` 12、`.dict` 5、`.psd` 5、`.locmeta` 4、`.icu` 4、`.ushaderbytecode` 4、`.nrm` 3、`.tps` 3、`.bin` 2、`.uptnl` 2、`.bytes` 1、`.pem` 1、`.upluginmanifest` 1、`.wasm` 1、`.cfu` 1（完整列表见逐文件清单中 `known_format=false`）；同样已通过大小/存储 SHA-1/解压校验，不冒充结构验证成功。
- 重复路径 0；跳过 0；失败 0。`size_verified`、`hash_verified`、`written` 等统计全部由 `scripts/apk38_extract.py` 从实际逐条记录生成，`scripts/apk38_verify.py` 再从原始 pak 和输出文件独立重算。

## 四、独立交叉验证

1. **Node.js 独立解析器**（`scripts/apk38_crosscheck.js`）：
   - 7/7 pak 的 footer/index 解析成功；entry 数量、路径集合、offset、usize、csize、method、encrypted、block_count、custom_data 与 Python 清单逐项比较：`mismatches=[]`、`missing=0`、`diff=0`。
   - 独立解出并比对 3 个内容样本（不同 pak/压缩/类型）：Zlib `Client/Config/DefaultEngine.ini`、raw+partialAES `Engine/Content/Slate/Checkerboard.png`、raw+custom4 `Client/Content/Aki/ScriptAssemblies/Aki.Launcher.dll`，输出与 Python 提取文件 SHA-256 全部一致（`match=true`）。
2. **Oodle 双库交叉验证**（`scripts/apk38_oodle_crosscheck.py`）：
   - Kraken 样本 `Protocol.js`（pakchunk3）：官方 Oodle 2.9.10 与旧 Kraken 库逐字节一致，SHA-256 `3356189638b3c531a2ff3b249dc2b07f1fbc0943f4b2ca9674d5bcb0790eed31`，与 Python 提取文件一致。
   - 旧失败样本 `01286-1233416283-nebula.ubulk`（pakchunk1，修正解密后）：两库输出与 Python 文件一致。
   - 外部 key 样本 `T_StoryPhoto_R0126_a.uasset`（pakchunk106）：两库输出与 Python 文件一致。
   - 全量 Oodle 扫描：76,226/76,226 首块为 `8c06`，旧 Kraken 库在正确解密后 76,226/76,226 全部解码成功；没有发现当前 APK 使用非 Kraken 码的 Oodle 块。
3. **原包/原 pak 哈希未变化**：APK SHA-256、OBB SHA-256、7 个 pak 的 SHA-1（对 `PakManifest.txt`）和 SHA-256 均记录在 manifest 中并校验通过。

## 五、可重复性与干净重跑

- 第一次：删除旧输出后，从原始 APK 全量拆出 `apk/` + `obb/` + 7 个 pak：84,559 文件全部成功。
- 第二次：再次清空 `../apk38_20261219_repeat` 后，从同一个原始 APK 完整重跑：同样 84,559 文件全部成功。
- 两次 `files_manifest.jsonl.gz` SHA-256 完全相同：`25da61948871f4845d21ea66f4705d12a18e04cf7947bf38594a610217007af6`；逐记录比较字段差异 **0**；输出树文件数 84,559/84,559，解压总字节 2,047,869,849/2,047,869,849。
- 没有使用旧输出残留文件冒充本轮结果。

## 六、实际执行命令、退出码与原始日志

原始完整日志在 `data/baseline_provenance/apk38_20261219/extraction.log`。

| 命令 | 退出码 | 结果 |
|---|---:|---|
| `python3 scripts/apk38_extract.py --apk <original APK> --out /root/游戏/apk38_20261219` | 0 | 84,559 文件全部成功；failed=0、skipped=0、duplicates=0 |
| 同上第二次 `--out /root/游戏/apk38_20261219_repeat` | 0 | 84,559 文件全部成功 |
| `node scripts/apk38_crosscheck.js --out ... --keys ... --report ...` | 0 | 7/7 pak 元数据一致；3 个独立样本一致 |
| `python3 scripts/apk38_oodle_crosscheck.py ...` | 0 | 3 个样本一致；76,226 Oodle entry 全部 `8c06`，旧 Kraken 库修正解密后全部可解 |
| `python3 scripts/apk38_previous_failures.py ...` | 0 | 重建 267 条旧失败记录，16/63/188 完全匹配 |
| `python3 scripts/apk38_verify.py --extract-dir ... --apk <APK> --crosscheck ... --oodle-crosscheck ...` | 0 | `PASS | files=84559 paks=7 legacy_failures=267 checks_ok=89 checks_fail=0` |

工具/库版本：
- Python 3.12.3；Node.js v24.19.0；git 2.43.0；Linux aarch64
- 官方 Oodle 库 2.9.10：`scripts/tools/liboo2corelinuxarm64.so.9`，SHA-256 `161a8ecca8cc2d4ea6469779c2cc529ed5bb2765d99466273c29fdbef4657374`
- 旧 Kraken 库：`scripts/tools/libooz.so`（仅用于交叉校验）
- 无 GitHub Actions 运行记录，本报告不声称 CI 通过。

## 七、尚未解决/明确限制

1. **二进制语义解析范围**：`.uexp`（29,286）和 `.ubulk`（410）等未做 UE 包级完整语义反序列化；已完成每文件大小、存储 SHA-1、解压和输出 SHA-256/SHA-1 完整性校验，并在统计中标为 `binary_nonempty_verified`，没有计入 `structure_verified`。
2. **未知格式 49 个**：已在逐文件清单 `known_format=false` 明确列出；完整性校验通过，结构级校验未覆盖，未计入结构成功数。
3. **Oodle 变体样本**：本 APK 的 76,226 个 Oodle 块首块均为 Kraken header `8c06`；官方 Oodle 2.9.10 库支持 Mermaid/Selkie/Leviathan，但本 APK 内没有发现非 Kraken 样本可作为实测对照。
4. **APK 内 ConfigDB 数据库占位**：pakchunk1 中 21 个 `.db` 均为 0 字节（APK 设计为占位，实际配置由下载资源提供）；这不是拆包失败，`aki_base.csv` 已正常提取。原包/新报告没有从中伪造配置内容。
5. **旧 267 失败逐项原因**：旧日志只保留前 8 条错误样本；逐项记录由“重现旧逻辑（一次性 limit + Kraken 专用库）”在相同 entry 上重新计算并与旧计数 16/63/188 完全对齐得到。该记录明确标明为 legacy 重现，不冒充旧日志原文。

本轮未修改 `src/` 或业务规则，只处理 APK/Pak 解析、解压、完整性验证、脚本和报告。
