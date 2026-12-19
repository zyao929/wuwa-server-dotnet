using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Wuwa.Unreal;

namespace Wuwa.Unreal.Audit;

internal static class Program
{
    private static int Main(string[] args)
    {
        var extractDir = GetArg(args, "--extract-dir") ?? "/root/游戏/apk38_20261219";
        var reportJson = GetArg(args, "--report-json") ?? "data/baseline_provenance/unreal_package_3_8_1/report.json";
        var reportMd = GetArg(args, "--report-md") ?? "docs/UNREAL_PACKAGE_3_8_1_PARSING.md";
        var pngDir = GetArg(args, "--png-dir") ?? "data/baseline_provenance/unreal_package_3_8_1/png";
        var testSummary = GetArg(args, "--test-summary");
        var sampleArgs = GetArgs(args, "--sample");
        if (sampleArgs.Count == 0)
        {
            sampleArgs.Add("pakchunk106-Android_ASTC.pak|Client/Content/Aki/UI/UIResources/Common/Image/Archive/T_StoryPhoto_R0126_a.uasset");
            sampleArgs.Add("pakchunk106-Android_ASTC.pak|Client/Content/Aki/UI/UIResources/Common/Image/Archive/T_StoryPhoto_R0126_b.uasset");
            sampleArgs.Add("pakchunk106-Android_ASTC.pak|Client/Content/Aki/UI/UIResources/Common/Image/BgScene/03_2/T_M3_5_07_p1.uasset");
            sampleArgs.Add("pakchunk106-Android_ASTC.pak|Client/Content/Aki/UI/UIResources/UiTask/Image/Chapter003/T_QuestTree_Chapter3_312000_F_Large.uasset");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportJson))!);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportMd))!);
        Directory.CreateDirectory(Path.GetFullPath(pngDir));
        var samplesDir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportJson))!, "samples");
        Directory.CreateDirectory(samplesDir);
        var jsonOpt = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        jsonOpt.Converters.Add(new JsonStringEnumConverter());

        var engineEvidence = ScanEngineEvidence(extractDir);
        var sampleReports = new List<PackageParseResult>();
        var pillowResults = new Dictionary<string, object?>();
        foreach (var spec in sampleArgs)
        {
            var parts = spec.Split('|', 2);
            var pak = parts[0];
            var rel = parts.Length > 1 ? parts[1] : parts[0];
            var path = Path.Combine(extractDir, "paks", PakDirName(pak), rel);
            var pkg = UnrealPackageReader.Parse(path, new UnrealParseOptions
            {
                OutputImageDirectory = Path.GetFullPath(pngDir),
                DecodeTextures = true,
                WuwaProfile = true,
                DefaultUE4Version = PackageSummaryReader.Ue426AutomaticVersion,
            });
            var pillow = ValidateWithPillow(pkg);
            pillowResults[pkg.UassetPath] = pillow;
            pkg.Validation["externalPillowValidation"] = pillow;
            sampleReports.Add(pkg);
            var stem = Path.GetFileNameWithoutExtension(path);
            File.WriteAllText(Path.Combine(samplesDir, stem + ".json"), JsonSerializer.Serialize(pkg, jsonOpt), new UTF8Encoding(false));
            Console.WriteLine($"{pkg.Classification} {rel} summary={pkg.SummaryStatus} names={pkg.NameMap.Count} imports={pkg.ImportMap.Count} exports={pkg.ExportMap.Count} props={pkg.PropertiesParsed} unknownProps={pkg.PropertiesUnknown} bulk={pkg.BulkDataStatus} texDecode={pkg.Texture2DDecodeStatus}");
        }

        Dictionary<string, object?>? tests = null;
        if (!string.IsNullOrEmpty(testSummary) && File.Exists(testSummary))
            tests = JsonSerializer.Deserialize<Dictionary<string, object?>>(File.ReadAllText(testSummary));

        var stageCounts = new Dictionary<string, int>
        {
            ["samples"] = sampleReports.Count,
            ["summaryParsed"] = sampleReports.Count(s => s.SummaryStatus == "Parsed"),
            ["nameMapParsed"] = sampleReports.Count(s => s.NameMapStatus == "Parsed"),
            ["importMapParsed"] = sampleReports.Count(s => s.ImportMapStatus == "Parsed"),
            ["exportMapParsed"] = sampleReports.Count(s => s.ExportMapStatus == "Parsed"),
            ["exportSemanticsParsed"] = sampleReports.Count(s => s.Exports.Count > 0 && s.Exports.All(e => e.Status is "Complete" or "StructureParsed")),
            ["bulkDataParsed"] = sampleReports.Count(s => s.BulkDataStatus == "Parsed"),
            ["texture2DDecoded"] = sampleReports.Count(s => s.Texture2DDecodeStatus == "Decoded"),
            ["completeA"] = sampleReports.Count(s => s.Classification == ParseClassification.A),
            ["structureB"] = sampleReports.Count(s => s.Classification == ParseClassification.B),
            ["partialC"] = sampleReports.Count(s => s.Classification == ParseClassification.C),
            ["magicOnlyD"] = sampleReports.Count(s => s.Classification == ParseClassification.D),
            ["failedE"] = sampleReports.Count(s => s.Classification == ParseClassification.E),
        };
        var aggregate = new Dictionary<string, object?>
        {
            ["schema"] = "unreal_package_audit_3_8_1.v1",
            ["parserVersion"] = UnrealPackageReader.Version,
            ["engineEvidence"] = engineEvidence,
            ["stageCounts"] = stageCounts,
            ["classificationCounts"] = new Dictionary<string, int> { ["A"] = stageCounts["completeA"], ["B"] = stageCounts["structureB"], ["C"] = stageCounts["partialC"], ["D"] = stageCounts["magicOnlyD"], ["E"] = stageCounts["failedE"] },
            ["testResults"] = tests,
            ["samples"] = sampleReports,
            ["unsupportedOrLimitations"] = new List<string>
            {
                "FText is recognized and marked Partial; full FText history/arguments are not decoded.",
                "Non-Texture2D export classes: properties are parsed, native class payload is left as trailing bytes and classified B.",
                "Texture pixel decoding currently supports PF_ASTC_6x6 only (the four real samples use PF_ASTC_6x6).",
                "External .ubulk is resolved by filename and OffsetInFile; optional payload/.uptnl and virtual texture payloads are marked unsupported/partial.",
                "Packages are UE4.26.2 unversioned summaries; unknown future versions are rejected rather than guessed."
            },
        };
        File.WriteAllText(reportJson, JsonSerializer.Serialize(aggregate, jsonOpt), new UTF8Encoding(false));
        WriteMarkdown(reportMd, aggregate, sampleReports, engineEvidence, tests);
        Console.WriteLine($"wrote {reportJson} and {reportMd}");
        return sampleReports.Any(s => s.Classification == ParseClassification.E) ? 1 : 0;
    }

    private static string PakDirName(string pak) => pak.EndsWith(".pak", StringComparison.OrdinalIgnoreCase) ? pak[..^4] : pak;

    private static Dictionary<string, object?> ScanEngineEvidence(string extractDir)
    {
        var lib = Path.Combine(extractDir, "apk", "lib", "arm64-v8a", "libUE4.so");
        var result = new Dictionary<string, object?> { ["libUE4Path"] = lib, ["patterns"] = new[] { "UnrealEngine-4.26.2" } };
        if (!File.Exists(lib)) { result["found"] = false; result["error"] = "libUE4.so not found"; return result; }
        var b = File.ReadAllBytes(lib);
        var needle = Encoding.ASCII.GetBytes("UnrealEngine-4.26.2");
        int count = 0, first = -1;
        for (var i = 0; i + needle.Length <= b.Length; i++)
        {
            var ok = true;
            for (var j = 0; j < needle.Length; j++) if (b[i + j] != needle[j]) { ok = false; break; }
            if (!ok) continue;
            count++; if (first < 0) first = i;
        }
        result["found"] = count > 0;
        result["occurrences"] = count;
        if (first >= 0)
        {
            var start = Math.Max(0, first - 48); var end = Math.Min(b.Length, first + 220);
            var text = Encoding.Latin1.GetString(b, start, end - start);
            result["excerpt"] = new string(text.Select(c => c >= 32 && c < 127 ? c : ' ').ToArray());
        }
        return result;
    }

    private static Dictionary<string, object?> ValidateWithPillow(PackageParseResult pkg)
    {
        var res = new Dictionary<string, object?> { ["attempted"] = false, ["valid"] = false };
        var t = pkg.Exports.Select(e => e.Texture2D).FirstOrDefault(x => x is not null && x.DecodeStatus == "Decoded" && File.Exists(x.DecodedImagePath));
        if (t is null) return res;
        try
        {
            var psi = new ProcessStartInfo("python3") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("from PIL import Image; import sys, json; im=Image.open(sys.argv[1]); im.load(); print(json.dumps({'format':im.format,'size':list(im.size),'mode':im.mode})); sys.exit(0 if im.size==(int(sys.argv[2]),int(sys.argv[3])) and im.mode=='RGBA' else 1)");
            psi.ArgumentList.Add(t.DecodedImagePath); psi.ArgumentList.Add(t.Width.ToString()); psi.ArgumentList.Add(t.Height.ToString());
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEnd(); var e = p.StandardError.ReadToEnd(); p.WaitForExit();
            res["attempted"] = true; res["exitCode"] = p.ExitCode; res["output"] = o.Trim(); res["stderr"] = e.Trim(); res["valid"] = p.ExitCode == 0;
            res["imagePath"] = t.DecodedImagePath;
            return res;
        }
        catch (Exception e) { res["attempted"] = true; res["valid"] = false; res["error"] = e.Message; return res; }
    }

    private static void WriteMarkdown(string path, Dictionary<string, object?> aggregate, List<PackageParseResult> samples, Dictionary<string, object?> engineEvidence, Dictionary<string, object?>? tests)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# 3.8.1 官方 APK Unreal Engine Package 解析报告");
        sb.AppendLine();
        sb.AppendLine($"- 解析器版本：`{UnrealPackageReader.Version}`（`src/Unreal/`）");
        sb.AppendLine($"- 实际处理真实资源样本：**{samples.Count}** 个");
        sb.AppendLine($"- 引擎证据：`{engineEvidence.GetValueOrDefault("excerpt")}`（`libUE4.so` 中 `UnrealEngine-4.26.2` 出现 {engineEvidence.GetValueOrDefault("occurrences")} 次）");
        sb.AppendLine("- 包 Summary：`LegacyFileVersion=-7`、`FileVersionUE4=0`、`Licensee=0`、`CustomVersions=0`，判定为 **unversioned**；按客户端 UE4.26.2 证据采用有效 UE4 包版本 **522**（`CORRECT_LICENSEE_FLAG`/UE4.26 AUTOMATIC_VERSION）。");
        sb.AppendLine();
        sb.AppendLine("## 阶段通过数量");
        sb.AppendLine();
        foreach (var kv in (Dictionary<string, int>)aggregate["stageCounts"]!) sb.AppendLine($"- `{kv.Key}`: {kv.Value}");
        sb.AppendLine();
        sb.AppendLine("## 真实样本逐项结果");
        sb.AppendLine();
        sb.AppendLine("| 样本 | 分类 | Summary | Name/Import/Export | 属性 parsed/partial/unknown | BulkData | Texture2D 解码 | PNG 尺寸 |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var s in samples)
        {
            var full = Path.GetFullPath(s.UassetPath);
            var tex = s.Exports.Select(e => e.Texture2D).FirstOrDefault(t => t is not null);
            sb.AppendLine($"| `{Path.GetFileName(s.UassetPath)}` | **{s.Classification}** | {s.SummaryStatus} | {s.NameMap.Count}/{s.ImportMap.Count}/{s.ExportMap.Count} | {s.PropertiesParsed}/{s.PropertiesPartial}/{s.PropertiesUnknown} | {s.BulkDataStatus} | {s.Texture2DDecodeStatus}{(tex?.PixelFormat is null ? "" : " " + tex.PixelFormat)} | {(tex is null ? "-" : $"{tex.DecodedWidth}x{tex.DecodedHeight}")} |");
        }
        sb.AppendLine();
        sb.AppendLine("分类定义：A=完整语义解析并通过独立验证；B=Package 结构解析通过但对象语义未完整；C=仅部分结构；D=仅 magic/hash/非空；E=失败。B/C/D 不计入完整解析成功。");
        sb.AppendLine();
        foreach (var s in samples)
        {
            sb.AppendLine($"## 样本：`{s.UassetPath}`");
            sb.AppendLine();
            sb.AppendLine($"- 文件大小：{s.FileSize} B；SHA-256：`{s.Sha256}`");
            sb.AppendLine($"- uexp：`{s.UexpPath}`；大小 {s.UexpSize} B；SHA-256：`{s.UexpSha256}`");
            var sum = s.Summary;
            if (sum is not null)
                sb.AppendLine($"- Summary：magic=0x{sum.Magic:X8}，legacy={sum.LegacyFileVersion}，UE3={sum.LegacyUE3Version}，UE4={sum.FileVersionUE4}，Licensee={sum.FileVersionLicenseeUE}，unversioned={sum.IsUnversioned}，effectiveUE4={sum.EffectiveUE4Version}，TotalHeaderSize={sum.TotalHeaderSize}，PackageFlags=0x{sum.PackageFlags:X8}，NameCount/Offset={sum.NameCount}/{sum.NameOffset}，ExportCount/Offset={sum.ExportCount}/{sum.ExportOffset}，ImportCount/Offset={sum.ImportCount}/{sum.ImportOffset}，SummaryEnd={sum.SummaryEndOffset}，BulkDataStartOffset={sum.BulkDataStartOffset}");
            sb.AppendLine($"- Name Map：{s.NameMap.Count} 条；Import Map：{s.ImportMap.Count} 条；Export Map：{s.ExportMap.Count} 条；UObject 类型分布：{JsonSerializer.Serialize(s.UObjectTypeDistribution)}");
            foreach (var ex in s.Exports)
            {
                sb.AppendLine($"- Export[{ex.ExportIndex}] `{ex.ObjectName}` class=`{ex.ClassName}` status=`{ex.Status}` properties={ex.Properties.Count} native=`{ex.NativeStatus}` consumed={ex.ConsumedSize}/{ex.DataSize}");
                foreach (var p in ex.Properties)
                    sb.AppendLine($"  - 属性 `{p.Name}` (`{p.Type}`) status=`{p.Status}` value={p.ValueSummary}");
                if (ex.Texture2D is { } t)
                {
                    sb.AppendLine($"  - Texture2D：{t.Width}x{t.Height}，格式 `{t.PixelFormat}`，Mip={t.MipCount}，decoded={t.DecodeStatus}，PNG={t.DecodedImagePath}，PNG SHA-256=`{t.DecodedPngSha256}`，RGBA SHA-256=`{t.DecodedRgbaSha256}`，PNG 校验={t.PngValidationStatus}");
                    if (s.Validation.TryGetValue("externalPillowValidation", out var pv))
                        sb.AppendLine($"  - Pillow 独立打开校验：{JsonSerializer.Serialize(pv)}");
                }
            }
            sb.AppendLine();
        }
        if (tests is not null)
        {
            sb.AppendLine("## 自动化测试结果");
            sb.AppendLine();
            sb.AppendLine("```json");
            sb.AppendLine(JsonSerializer.Serialize(tests, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            sb.AppendLine("```");
            sb.AppendLine();
        }
        sb.AppendLine("## 未支持/限制");
        sb.AppendLine();
        foreach (var x in (List<string>)aggregate["unsupportedOrLimitations"]!) sb.AppendLine("- " + x);
        sb.AppendLine();
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    private static string? GetArg(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++) if (args[i] == name) return args[i + 1];
        return null;
    }
    private static List<string> GetArgs(string[] args, string name)
    {
        var l = new List<string>(); for (var i = 0; i < args.Length - 1; i++) if (args[i] == name) l.Add(args[i + 1]); return l;
    }
}
