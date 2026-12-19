# 3.8.1 官方 APK Unreal Engine Package 解析报告

- 解析器版本：`1.0.0`（`src/Unreal/`）
- 实际处理真实资源样本：**4** 个
- 引擎证据：`/s73mt/branch_3.8_final/Package/InstalledEngine/UnrealEngine-4.26.2/Windows/Engine/Source/Runtime/Slate/Public\Widgets/Input/SNumericEntryBox.h D:/WS/l1hpq/UnrealEngine/Engine/Source/Runtime/Slate/Public\Widgets/Input/SNumericEntryBox.h D:/WS/l1hpq/UnrealEngine/Engine`（`libUE4.so` 中 `UnrealEngine-4.26.2` 出现 5 次）
- 包 Summary：`LegacyFileVersion=-7`、`FileVersionUE4=0`、`Licensee=0`、`CustomVersions=0`，判定为 **unversioned**；按客户端 UE4.26.2 证据采用有效 UE4 包版本 **522**（`CORRECT_LICENSEE_FLAG`/UE4.26 AUTOMATIC_VERSION）。

## 阶段通过数量

- `samples`: 4
- `summaryParsed`: 4
- `nameMapParsed`: 4
- `importMapParsed`: 4
- `exportMapParsed`: 4
- `exportSemanticsParsed`: 4
- `bulkDataParsed`: 4
- `texture2DDecoded`: 4
- `completeA`: 4
- `structureB`: 0
- `partialC`: 0
- `magicOnlyD`: 0
- `failedE`: 0

## 真实样本逐项结果

| 样本 | 分类 | Summary | Name/Import/Export | 属性 parsed/partial/unknown | BulkData | Texture2D 解码 | PNG 尺寸 |
|---|---|---|---|---|---|---|---|
| `T_StoryPhoto_R0126_a.uasset` | **A** | Parsed | 37/3/1 | 11/0/0 | Parsed | Decoded PF_ASTC_6x6 | 1152x648 |
| `T_StoryPhoto_R0126_b.uasset` | **A** | Parsed | 37/3/1 | 11/0/0 | Parsed | Decoded PF_ASTC_6x6 | 1152x648 |
| `T_M3_5_07_p1.uasset` | **A** | Parsed | 37/3/1 | 11/0/0 | Parsed | Decoded PF_ASTC_6x6 | 2400x1012 |
| `T_QuestTree_Chapter3_312000_F_Large.uasset` | **A** | Parsed | 37/3/1 | 11/0/0 | Parsed | Decoded PF_ASTC_6x6 | 1920x1080 |

分类定义：A=完整语义解析并通过独立验证；B=Package 结构解析通过但对象语义未完整；C=仅部分结构；D=仅 magic/hash/非空；E=失败。B/C/D 不计入完整解析成功。

## 样本：`/root/游戏/apk38_20261219/paks/pakchunk106-Android_ASTC/Client/Content/Aki/UI/UIResources/Common/Image/Archive/T_StoryPhoto_R0126_a.uasset`

- 文件大小：1313 B；SHA-256：`ef47a774bba35c95d739700a11979e79e32ba97966c830fe4d64aa8b6deef432`
- uexp：`/root/游戏/apk38_20261219/paks/pakchunk106-Android_ASTC/Client/Content/Aki/UI/UIResources/Common/Image/Archive/T_StoryPhoto_R0126_a.uexp`；大小 332388 B；SHA-256：`b643a14d3087ec17b3c363356d571a321018d9789e6af4e2a207dd13e5ed891e`
- Summary：magic=0x9E2A83C1，legacy=-7，UE3=0，UE4=0，Licensee=0，unversioned=True，effectiveUE4=522，TotalHeaderSize=1313，PackageFlags=0x80000000，NameCount/Offset=37/193，ExportCount/Offset=1/1193，ImportCount/Offset=3/1109，SummaryEnd=193，BulkDataStartOffset=333697
- Name Map：37 条；Import Map：3 条；Export Map：1 条；UObject 类型分布：{"Texture2D":1}
- Export[0] `T_StoryPhoto_R0126_a` class=`Texture2D` status=`Complete` properties=11 native=`Parsed` consumed=332384/332384
  - 属性 `AddressX` (`ByteProperty`) status=`Parsed` value=TA_Clamp
  - 属性 `AddressY` (`ByteProperty`) status=`Parsed` value=TA_Clamp
  - 属性 `ImportedSize` (`StructProperty`) status=`Parsed` value=IntPoint(X=1536, Y=864)
  - 属性 `LightingGuid` (`StructProperty`) status=`Parsed` value=36734e04-96c3-1347-9f95-9f8ebffaf164
  - 属性 `CompressionSettings` (`ByteProperty`) status=`Parsed` value=TC_BC7
  - 属性 `LODGroup` (`ByteProperty`) status=`Parsed` value=TEXTUREGROUP_UI
  - 属性 `KuroTextureSizeScale` (`StructProperty`) status=`Parsed` value=PerPlatformFloat(Flag=1, Value=0.75; observed layout int32+float32)
  - 属性 `KuroRuntimeLODBias_PackedData2` (`Int64Property`) status=`Parsed` value=4194304
  - 属性 `KuroStreamingGroup` (`EnumProperty`) status=`Parsed` value=EKuroStreamingGroup::KuroStreamingGroup_UITexture
  - 属性 `KuroMobileStreamingGroup` (`EnumProperty`) status=`Parsed` value=EKuroStreamingGroup::KuroStreamingGroup_UITexture
  - 属性 `NeverStream` (`BoolProperty`) status=`Parsed` value=true
  - Texture2D：1152x648，格式 `PF_ASTC_6x6`，Mip=1，decoded=Decoded，PNG=/root/游戏/wuwa-server-dotnet/data/baseline_provenance/unreal_package_3_8_1/png/T_StoryPhoto_R0126_a.png，PNG SHA-256=`5cada63a5a5ed8980356052758991f37283952a97312e24b07b81387cf19c9bc`，RGBA SHA-256=`2f6ae34f8fc019a1f5ef5818adb1b0aac39e2cc885bf27e2754ed0114e66db60`，PNG 校验=Valid
  - Pillow 独立打开校验：{"attempted":true,"valid":true,"exitCode":0,"output":"{\u0022format\u0022: \u0022PNG\u0022, \u0022size\u0022: [1152, 648], \u0022mode\u0022: \u0022RGBA\u0022}","stderr":"","imagePath":"/root/\u6E38\u620F/wuwa-server-dotnet/data/baseline_provenance/unreal_package_3_8_1/png/T_StoryPhoto_R0126_a.png"}

## 样本：`/root/游戏/apk38_20261219/paks/pakchunk106-Android_ASTC/Client/Content/Aki/UI/UIResources/Common/Image/Archive/T_StoryPhoto_R0126_b.uasset`

- 文件大小：1313 B；SHA-256：`b83ef82d51ec4c889c75b2eecf315903078b3c0cedc2ce1f1a3675f4fab1d130`
- uexp：`/root/游戏/apk38_20261219/paks/pakchunk106-Android_ASTC/Client/Content/Aki/UI/UIResources/Common/Image/Archive/T_StoryPhoto_R0126_b.uexp`；大小 332388 B；SHA-256：`ab13b8af7c1ce4df6cbb7f45950b0227c0a1fd57f4892c0cb262e9ee06f1cb83`
- Summary：magic=0x9E2A83C1，legacy=-7，UE3=0，UE4=0，Licensee=0，unversioned=True，effectiveUE4=522，TotalHeaderSize=1313，PackageFlags=0x80000000，NameCount/Offset=37/193，ExportCount/Offset=1/1193，ImportCount/Offset=3/1109，SummaryEnd=193，BulkDataStartOffset=333697
- Name Map：37 条；Import Map：3 条；Export Map：1 条；UObject 类型分布：{"Texture2D":1}
- Export[0] `T_StoryPhoto_R0126_b` class=`Texture2D` status=`Complete` properties=11 native=`Parsed` consumed=332384/332384
  - 属性 `AddressX` (`ByteProperty`) status=`Parsed` value=TA_Clamp
  - 属性 `AddressY` (`ByteProperty`) status=`Parsed` value=TA_Clamp
  - 属性 `ImportedSize` (`StructProperty`) status=`Parsed` value=IntPoint(X=1536, Y=864)
  - 属性 `LightingGuid` (`StructProperty`) status=`Parsed` value=45f415bd-433f-9040-ab7a-6efd9acc61c5
  - 属性 `CompressionSettings` (`ByteProperty`) status=`Parsed` value=TC_BC7
  - 属性 `LODGroup` (`ByteProperty`) status=`Parsed` value=TEXTUREGROUP_UI
  - 属性 `KuroTextureSizeScale` (`StructProperty`) status=`Parsed` value=PerPlatformFloat(Flag=1, Value=0.75; observed layout int32+float32)
  - 属性 `KuroRuntimeLODBias_PackedData2` (`Int64Property`) status=`Parsed` value=4194304
  - 属性 `KuroStreamingGroup` (`EnumProperty`) status=`Parsed` value=EKuroStreamingGroup::KuroStreamingGroup_UITexture
  - 属性 `KuroMobileStreamingGroup` (`EnumProperty`) status=`Parsed` value=EKuroStreamingGroup::KuroStreamingGroup_UITexture
  - 属性 `NeverStream` (`BoolProperty`) status=`Parsed` value=true
  - Texture2D：1152x648，格式 `PF_ASTC_6x6`，Mip=1，decoded=Decoded，PNG=/root/游戏/wuwa-server-dotnet/data/baseline_provenance/unreal_package_3_8_1/png/T_StoryPhoto_R0126_b.png，PNG SHA-256=`fb0ca88042732f0455425916cf24b3da092c43e0fba593f7ceeef945f336c4d6`，RGBA SHA-256=`ff1a76c98d4fc63a72b6ac7018c21cd0c70581a6de33b2659e3a1dbfd53a5192`，PNG 校验=Valid
  - Pillow 独立打开校验：{"attempted":true,"valid":true,"exitCode":0,"output":"{\u0022format\u0022: \u0022PNG\u0022, \u0022size\u0022: [1152, 648], \u0022mode\u0022: \u0022RGBA\u0022}","stderr":"","imagePath":"/root/\u6E38\u620F/wuwa-server-dotnet/data/baseline_provenance/unreal_package_3_8_1/png/T_StoryPhoto_R0126_b.png"}

## 样本：`/root/游戏/apk38_20261219/paks/pakchunk106-Android_ASTC/Client/Content/Aki/UI/UIResources/Common/Image/BgScene/03_2/T_M3_5_07_p1.uasset`

- 文件大小：1302 B；SHA-256：`6650d000c4df8530744e8150cbab8c50d84c8e30ccbc513f1b2bdced8318c947`
- uexp：`/root/游戏/apk38_20261219/paks/pakchunk106-Android_ASTC/Client/Content/Aki/UI/UIResources/Common/Image/BgScene/03_2/T_M3_5_07_p1.uexp`；大小 1082212 B；SHA-256：`86ac0d05169bca042116ca7eca4ea76510460a3a819b8fb31a749982470b2a12`
- Summary：magic=0x9E2A83C1，legacy=-7，UE3=0，UE4=0，Licensee=0，unversioned=True，effectiveUE4=522，TotalHeaderSize=1302，PackageFlags=0x80000000，NameCount/Offset=37/193，ExportCount/Offset=1/1182，ImportCount/Offset=3/1098，SummaryEnd=193，BulkDataStartOffset=1083510
- Name Map：37 条；Import Map：3 条；Export Map：1 条；UObject 类型分布：{"Texture2D":1}
- Export[0] `T_M3_5_07_p1` class=`Texture2D` status=`Complete` properties=11 native=`Parsed` consumed=1082208/1082208
  - 属性 `AddressX` (`ByteProperty`) status=`Parsed` value=TA_Clamp
  - 属性 `AddressY` (`ByteProperty`) status=`Parsed` value=TA_Clamp
  - 属性 `ImportedSize` (`StructProperty`) status=`Parsed` value=IntPoint(X=3200, Y=1345)
  - 属性 `LightingGuid` (`StructProperty`) status=`Parsed` value=9963c58d-01ea-1744-86b5-33378cbd9e63
  - 属性 `CompressionSettings` (`ByteProperty`) status=`Parsed` value=TC_BC7
  - 属性 `LODGroup` (`ByteProperty`) status=`Parsed` value=TEXTUREGROUP_UI
  - 属性 `KuroTextureSizeScale` (`StructProperty`) status=`Parsed` value=PerPlatformFloat(Flag=1, Value=0.75; observed layout int32+float32)
  - 属性 `KuroRuntimeLODBias_PackedData2` (`Int64Property`) status=`Parsed` value=4194304
  - 属性 `KuroStreamingGroup` (`EnumProperty`) status=`Parsed` value=EKuroStreamingGroup::KuroStreamingGroup_UITexture
  - 属性 `KuroMobileStreamingGroup` (`EnumProperty`) status=`Parsed` value=EKuroStreamingGroup::KuroStreamingGroup_UITexture
  - 属性 `NeverStream` (`BoolProperty`) status=`Parsed` value=true
  - Texture2D：2400x1012，格式 `PF_ASTC_6x6`，Mip=1，decoded=Decoded，PNG=/root/游戏/wuwa-server-dotnet/data/baseline_provenance/unreal_package_3_8_1/png/T_M3_5_07_p1.png，PNG SHA-256=`fb0c5cdc2e515100316885c750918b6264dbf8d7f2e45d39299577ccb0bbdee4`，RGBA SHA-256=`8990d3411310823dafb0ec1a1dc20f44bae11ecdcca790d2260df4c10ee2e930`，PNG 校验=Valid
  - Pillow 独立打开校验：{"attempted":true,"valid":true,"exitCode":0,"output":"{\u0022format\u0022: \u0022PNG\u0022, \u0022size\u0022: [2400, 1012], \u0022mode\u0022: \u0022RGBA\u0022}","stderr":"","imagePath":"/root/\u6E38\u620F/wuwa-server-dotnet/data/baseline_provenance/unreal_package_3_8_1/png/T_M3_5_07_p1.png"}

## 样本：`/root/游戏/apk38_20261219/paks/pakchunk106-Android_ASTC/Client/Content/Aki/UI/UIResources/UiTask/Image/Chapter003/T_QuestTree_Chapter3_312000_F_Large.uasset`

- 文件大小：1346 B；SHA-256：`87f46bb798df9c60d29e78c70cf5a56ba1e5419332deb5de9bed503cd33ba59a`
- uexp：`/root/游戏/apk38_20261219/paks/pakchunk106-Android_ASTC/Client/Content/Aki/UI/UIResources/UiTask/Image/Chapter003/T_QuestTree_Chapter3_312000_F_Large.uexp`；大小 922212 B；SHA-256：`3bb0d9586e5101cc64f4ef65057ed6e8c8c5f5aa28cf1c8a9166e9087f6d1cff`
- Summary：magic=0x9E2A83C1，legacy=-7，UE3=0，UE4=0，Licensee=0，unversioned=True，effectiveUE4=522，TotalHeaderSize=1346，PackageFlags=0x80000000，NameCount/Offset=37/193，ExportCount/Offset=1/1226，ImportCount/Offset=3/1142，SummaryEnd=193，BulkDataStartOffset=923554
- Name Map：37 条；Import Map：3 条；Export Map：1 条；UObject 类型分布：{"Texture2D":1}
- Export[0] `T_QuestTree_Chapter3_312000_F_Large` class=`Texture2D` status=`Complete` properties=11 native=`Parsed` consumed=922208/922208
  - 属性 `AddressX` (`ByteProperty`) status=`Parsed` value=TA_Clamp
  - 属性 `AddressY` (`ByteProperty`) status=`Parsed` value=TA_Clamp
  - 属性 `ImportedSize` (`StructProperty`) status=`Parsed` value=IntPoint(X=2560, Y=1440)
  - 属性 `LightingGuid` (`StructProperty`) status=`Parsed` value=93b32e4d-80f3-d148-9924-ba8ab49e1dc4
  - 属性 `CompressionSettings` (`ByteProperty`) status=`Parsed` value=TC_BC7
  - 属性 `LODGroup` (`ByteProperty`) status=`Parsed` value=TEXTUREGROUP_UI
  - 属性 `KuroTextureSizeScale` (`StructProperty`) status=`Parsed` value=PerPlatformFloat(Flag=1, Value=0.75; observed layout int32+float32)
  - 属性 `KuroRuntimeLODBias_PackedData2` (`Int64Property`) status=`Parsed` value=4194304
  - 属性 `KuroStreamingGroup` (`EnumProperty`) status=`Parsed` value=EKuroStreamingGroup::KuroStreamingGroup_UITexture
  - 属性 `KuroMobileStreamingGroup` (`EnumProperty`) status=`Parsed` value=EKuroStreamingGroup::KuroStreamingGroup_UITexture
  - 属性 `NeverStream` (`BoolProperty`) status=`Parsed` value=true
  - Texture2D：1920x1080，格式 `PF_ASTC_6x6`，Mip=1，decoded=Decoded，PNG=/root/游戏/wuwa-server-dotnet/data/baseline_provenance/unreal_package_3_8_1/png/T_QuestTree_Chapter3_312000_F_Large.png，PNG SHA-256=`0f1397d5d767a3835db31b06bb46a7e9579dc2b51fa4f75cceb64fef17953a81`，RGBA SHA-256=`246e8291174bbefa4f958d98f1b30a56ace91e5c25020d5b0a75a883c365e25e`，PNG 校验=Valid
  - Pillow 独立打开校验：{"attempted":true,"valid":true,"exitCode":0,"output":"{\u0022format\u0022: \u0022PNG\u0022, \u0022size\u0022: [1920, 1080], \u0022mode\u0022: \u0022RGBA\u0022}","stderr":"","imagePath":"/root/\u6E38\u620F/wuwa-server-dotnet/data/baseline_provenance/unreal_package_3_8_1/png/T_QuestTree_Chapter3_312000_F_Large.png"}

## 自动化测试结果

```json
{
  "schema": "unreal_package_tests.v1",
  "total": 22,
  "passed": 22,
  "failed": 0,
  "tests": [
    {
      "name": "01_RealPackage_SummaryFields",
      "status": "passed"
    },
    {
      "name": "02_RealPackage_NameMap",
      "status": "passed"
    },
    {
      "name": "03_RealPackage_ImportMap",
      "status": "passed"
    },
    {
      "name": "04_RealPackage_ExportMap",
      "status": "passed"
    },
    {
      "name": "05_RealPackage_Properties",
      "status": "passed"
    },
    {
      "name": "06_RealTexture2D_PlatformAndDecode",
      "status": "passed"
    },
    {
      "name": "07_RealTexture2D_PillowOpenAndDimensions",
      "status": "passed"
    },
    {
      "name": "08_InvalidMagic",
      "status": "passed"
    },
    {
      "name": "09_TruncatedFile",
      "status": "passed"
    },
    {
      "name": "10_InvalidNameCount",
      "status": "passed"
    },
    {
      "name": "11_NameOffsetOutOfBounds",
      "status": "passed"
    },
    {
      "name": "12_ExportOffsetOutOfBounds",
      "status": "passed"
    },
    {
      "name": "13_SerialSizeOutOfBounds",
      "status": "passed"
    },
    {
      "name": "14_InvalidImportExportReference",
      "status": "passed"
    },
    {
      "name": "15_WrongVersionField",
      "status": "passed"
    },
    {
      "name": "16_MissingUexp",
      "status": "passed"
    },
    {
      "name": "17_MissingUbulk",
      "status": "passed"
    },
    {
      "name": "18_SyntheticValidPackage_StructureAndProperty",
      "status": "passed"
    },
    {
      "name": "19_SyntheticUnknownPropertyType_StopsSafely",
      "status": "passed"
    },
    {
      "name": "20_SyntheticUtf16Name",
      "status": "passed"
    },
    {
      "name": "21_SyntheticPropertyTypes",
      "status": "passed"
    },
    {
      "name": "22_ReportJson_RoundTrip",
      "status": "passed"
    }
  ],
  "command": "tests/UnrealPackageTests (net9.0, console runner)",
  "exitCode": 0
}
```

## 未支持/限制

- FText is recognized and marked Partial; full FText history/arguments are not decoded.
- Non-Texture2D export classes: properties are parsed, native class payload is left as trailing bytes and classified B.
- Texture pixel decoding currently supports PF_ASTC_6x6 only (the four real samples use PF_ASTC_6x6).
- External .ubulk is resolved by filename and OffsetInFile; optional payload/.uptnl and virtual texture payloads are marked unsupported/partial.
- Packages are UE4.26.2 unversioned summaries; unknown future versions are rejected rather than guessed.


## 实现与复现

- 解析模块：`src/Unreal/UnrealArchiveReader.cs`（边界读取/FString/FName）、`PackageSummaryReader.cs`、`NameMapReader.cs`、`ImportMapReader.cs`、`ExportMapReader.cs`、`UObjectPropertyReader.cs`、`BulkDataReader.cs`、`Texture2DReader.cs`、`PngWriter.cs`、`UnrealPackageReader.cs`。
- 测试：`tests/UnrealPackageTests/`（22 项，合成 + 真实样本，`test_results.json` 记录 22/22 passed）。
- 审计 CLI：`tools/UnrealPackageAudit/`；机器报告 `report.json`；本 Markdown 报告由同一 CLI 生成后补充本节。
- 解码依赖：AssetRipper.TextureDecoder 的 ASTC/Rgb 源码（MIT，来源树 SHA `0c0a94818f864ed6933807172647a55a861fb7ec`，LICENSE 与来源记录在 `src/Unreal/Decoders/`）；官方 Oodle 库未在本任务重新引入，纹理数据在本目标样本中为无压缩 ASTC 6x6 bulk payload。
- UE 版本证据：`libUE4.so` 实际字符串 `UnrealEngine-4.26.2`；包 Summary 为 unversioned，采用有效 UE4 版本 522（详见 report.json 的 engineEvidence/versionEvidence）。
- 复现命令：
  - `DOTNET_gcServer=0 DOTNET_GCHeapHardLimit=0x40000000 /root/.dotnet/dotnet build -c Release --no-restore`
  - `DOTNET_gcServer=0 DOTNET_GCHeapHardLimit=0x40000000 /root/.dotnet/dotnet run --project tests/UnrealPackageTests/UnrealPackageTests.csproj -c Release -- --report-json data/baseline_provenance/unreal_package_3_8_1/test_results.json`
  - `DOTNET_gcServer=0 DOTNET_GCHeapHardLimit=0x40000000 /root/.dotnet/dotnet run --project tools/UnrealPackageAudit/UnrealPackageAudit.csproj -c Release -- --extract-dir /root/游戏/apk38_20261219 --report-json data/baseline_provenance/unreal_package_3_8_1/report.json --report-md docs/UNREAL_PACKAGE_3_8_1_PARSING.md --png-dir data/baseline_provenance/unreal_package_3_8_1/png --test-summary data/baseline_provenance/unreal_package_3_8_1/test_results.json`
- UE4.26 `FObjectExport` 没有独立的 ExportFlags 字段；模型中的 `ExportFlags` 记录为 0，`PackageFlags`、`ForcedExport`、`NotForClient/Server`、依赖计数均已单独记录。
- 实际执行记录与退出码：`data/baseline_provenance/unreal_package_3_8_1/run.log`。
