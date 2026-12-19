# `base(1).apk` 重新拆包报告（3.8.1 / Android arm64-v8a ASTC）

来源：用户提供的 `base(1).apk`（只读附件，未修改）。完整拆包产物位于仓库同辈目录 `../apk38_20261219/`（约 4.4 GB，未提交）；本报告与 `data/baseline_provenance/apk38_20261219/` 下的 manifest/log 已提交入库。

## 安装包身份

| 项 | 值 |
|---|---|
| 大小 | 1,396,149,288 B |
| SHA-256 | `f2ac815e7db8e781b0acee4e0347b4f927dea329841feff1c93c4dee5f495c77` |
| package | `com.kurogame.mingchao` |
| versionName | **3.8.1** |
| versionCode | `183728904` |
| platformBuildVersion | 36 / 16 |
| 平台/渲染 | Android / arm64-v8a / ASTC |
| Multidex git | `ce3551a92c8cf91f925232f93a88b3048fecd9ac` |
| UE4CommandLine | `../../../Client/Client.uproject` |

## 拆包结果

- APK 全量内容：2613 个 ZIP entry，解出到 `../apk38_20261219/apk/`。
- `assets/main.obb.png`：1,255,943,523 B，SHA-256 `36fd0c626fd7a19894bda4f48ecc98ead75a1bfefbc458495ad82286c4551110`；是嵌套 ZIP（27 entries：12 Config + 7 pak + 7 sig + PakManifest.txt），解出到 `../apk38_20261219/obb/`。
- **7 个 pak 的 SHA-1 全部与 `PakManifest.txt` 一致**。
- 拆出 pak 到 `../apk38_20261219/paks/`：

| pak | 声明文件 | 已写出 | Oodle/解码失败 | 状态 |
|---|---:|---:|---:|---|
| `pakchunk0-Android_ASTC` | 8161 | 8145 | 16 | 部分 |
| `pakchunk0optional-Android_ASTC` | 2 | 2 | 0 | 完成 |
| `pakchunk1-Android_ASTC` | 3401 | 3338 | 63 | 部分 |
| `pakchunk3-Android_ASTC` | 20814 | 20814 | 0 | 完成 |
| `pakchunk23-Android_ASTC` | 51427 | 51239 | 188 | 部分 |
| `pakchunk106-Android_ASTC` | 未解析出目录 | 0 | — | index 解析失败 |
| `pakchunk113-Android_ASTC` | 未解析出目录 | 0 | — | index 解析失败 |

## 关键结论

- 从 `pakchunk3` 拆出的 `Client/Content/Aki/JavaScript` 共 **20813** 个 JS 文件，与现有 `../client38/Client/Content/Aki/JavaScript` **路径集合一致、逐文件 SHA-256 全部一致（差异 0）**。
- `Protocol.js` SHA-256：`3356189638b3c531a2ff3b249dc2b07f1fbc0943f4b2ca9674d5bcb0790eed31`。
- `NetDefine.js` SHA-256：`41b6e24268a9917bca8bfae43dea453a4ce3112278024b456a004009f49d15b8`。
- `KuroPublicConfig.ini`：`SdkArea=CN`、`AppTag=Dev`、`UrlPath=kbPMKpDKmsKhEOtqa6C87q4MzxVaWQmc`，`InternalPrefix` 指向 `aki-config-huoshan/qcloud/aliyun.aki-game.com` 与 `.aki-game2.com`。
- `pakchunk1` 内的 `Client/Content/Aki/ConfigDB` 有 21 个 `.db` 文件，**全部为 0 字节占位**；实际配表内容不在该 APK 的 pak 中，需另外的 CDN/下载数据。`aki_base.csv` 存在（77,883 B）。
- `pakchunk106`、`pakchunk113` 的 pak index 用现有 AES key/parser 未解析出目录；文件本体与 `PakManifest.txt` 的 SHA-1 已核对通过。`pakchunk0/1/23` 部分文件 Oodle/Kraken 解压失败，失败样本记录在 manifest。

## 可追溯文件

- `data/baseline_provenance/apk38_20261219/extraction_manifest.json`：安装包身份、pak SHA1/SHA256、计数、失败样本、关键文件哈希、与 client38 对比结果。
- `data/baseline_provenance/apk38_20261219/extraction.log`：简要命令/结果日志。
- 完整拆包目录：`../apk38_20261219/`（含 `extraction_manifest.json`、`extraction.log`、`apk/`、`obb/`、`paks/`）。
