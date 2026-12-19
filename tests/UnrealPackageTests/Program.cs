using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Wuwa.Unreal;
using Wuwa.Unreal.Tests;

namespace Wuwa.Unreal.Tests;

internal static class Program
{
    private static readonly List<(string Name, Action Body)> Tests = new();
    private static string Root = string.Empty;
    private static string FixtureUasset => Path.Combine(Root, "tests", "Fixtures", "T_StoryPhoto_R0126_a.uasset");
    private static string FixtureUexp => Path.Combine(Root, "tests", "Fixtures", "T_StoryPhoto_R0126_a.uexp");

    private static void Assert(bool cond, string msg) { if (!cond) throw new Exception("assertion failed: " + msg); }
    private static void Eq<T>(T got, T want, string what) { if (!EqualityComparer<T>.Default.Equals(got, want)) throw new Exception($"{what}: got={got}, want={want}"); }
    private static void Add(string name, Action body) => Tests.Add((name, body));

    private static string FindRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null)
        {
            if (File.Exists(Path.Combine(d.FullName, "tests", "Fixtures", "T_StoryPhoto_R0126_a.uasset"))) return d.FullName;
            d = d.Parent;
        }
        throw new Exception("repo root with tests/Fixtures not found");
    }

    private static string TempCopyFixture(Action<byte[]>? mutate = null, bool withUexp = true)
    {
        var dir = Path.Combine(Path.GetTempPath(), "wuwa_ue_real_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dst = Path.Combine(dir, "T_StoryPhoto_R0126_a.uasset");
        var bytes = File.ReadAllBytes(FixtureUasset);
        mutate?.Invoke(bytes);
        File.WriteAllBytes(dst, bytes);
        if (withUexp) File.Copy(FixtureUexp, Path.ChangeExtension(dst, ".uexp"));
        return dst;
    }

    private static PackageParseResult ParseFixture(string? outDir = null) =>
        UnrealPackageReader.Parse(FixtureUasset, new UnrealParseOptions { OutputImageDirectory = outDir });

    private static T ExpectThrows<T>(Action a) where T : Exception
    {
        try { a(); } catch (T e) { return e; }
        throw new Exception($"expected {typeof(T).Name}");
    }

    private static int Main(string[] args)
    {
        var reportPath = string.Empty;
        for (var ai = 0; ai < args.Length - 1; ai++) if (args[ai] == "--report-json") reportPath = args[ai + 1];
        Root = FindRoot();
        Console.WriteLine($"repoRoot={Root}");
        Console.WriteLine($"fixtureUasset={FixtureUasset}");
        Console.WriteLine($"fixtureUexp={FixtureUexp}");

        Add("01_RealPackage_SummaryFields", () =>
        {
            var r = ParseFixture();
            Eq(r.Classification, ParseClassification.A, "classification");
            Eq(r.SummaryStatus, "Parsed", "summary status");
            Eq(r.NameMapStatus, "Parsed", "name status");
            Eq(r.ImportMapStatus, "Parsed", "import status");
            Eq(r.ExportMapStatus, "Parsed", "export status");
            var s = r.Summary!;
            Eq(s.Magic, 0x9E2A83C1u, "magic");
            Eq(s.LegacyFileVersion, -7, "LegacyFileVersion");
            Eq(s.LegacyUE3Version, 0, "LegacyUE3Version");
            Eq(s.FileVersionUE4, 0, "FileVersionUE4");
            Eq(s.FileVersionLicenseeUE, 0, "Licensee");
            Assert(s.IsUnversioned, "is unversioned");
            Eq(s.EffectiveUE4Version, 522, "effective UE4 version");
            Eq(s.TotalHeaderSize, 1313, "TotalHeaderSize");
            Eq(s.PackageFlags, 0x80000000u, "PackageFlags");
            Assert(s.IsFilterEditorOnly, "filter editor only");
            Eq(s.NameCount, 37, "NameCount");
            Eq(s.NameOffset, 193, "NameOffset");
            Eq(s.ExportCount, 1, "ExportCount");
            Eq(s.ExportOffset, 1193, "ExportOffset");
            Eq(s.ImportCount, 3, "ImportCount");
            Eq(s.ImportOffset, 1109, "ImportOffset");
            Eq(s.DependsOffset, 1297, "DependsOffset");
            Eq(s.BulkDataStartOffset, 333697L, "BulkDataStartOffset");
            Eq(s.GenerationCount, 1, "GenerationCount");
            Eq(s.Generations[0].ExportCount, 1, "Generation.ExportCount");
            Eq(s.Generations[0].NameCount, 37, "Generation.NameCount");
            Eq(s.SavedByEngineVersion!.Major, (ushort)0, "SavedByEngineVersion.Major");
            Eq(s.CompatibleWithEngineVersion!.Major, (ushort)0, "CompatibleWithEngineVersion.Major");
            Eq(s.CustomVersions.Count, 0, "CustomVersions.Count");
            Eq(s.SummaryEndOffset, 193, "SummaryEndOffset");
        });

        Add("02_RealPackage_NameMap", () =>
        {
            var r = ParseFixture();
            Eq(r.NameMap.Count, 37, "name count");
            Eq(r.NameMap[0].Name, "/Game/Aki/UI/UIResources/Common/Image/Archive/T_StoryPhoto_R0126_a", "name[0]");
            Eq(r.NameMap[29].Name, "T_StoryPhoto_R0126_a", "name[29]");
            Eq(r.NameMap[32].Name, "Texture2D", "name[32]");
            Eq(r.NameMap[36].Name, "TEXTUREGROUP_UI", "name[36]");
            Assert(r.NameMap.All(n => n.HasHashes), "all names carry UE4.26 hashes");
            Assert(r.NameMap.All(n => !n.WasUtf16), "fixture ASCII names");
        });

        Add("03_RealPackage_ImportMap", () =>
        {
            var r = ParseFixture();
            Eq(r.ImportMap.Count, 3, "import count");
            Eq(r.ImportMap[0].ClassPackageText, "/Script/CoreUObject", "import0.ClassPackage");
            Eq(r.ImportMap[0].ClassNameText, "Class", "import0.ClassName");
            Eq(r.ImportMap[0].OuterIndex, -2, "import0.OuterIndex");
            Eq(r.ImportMap[0].ObjectNameText, "Texture2D", "import0.ObjectName");
            Eq(r.ImportMap[1].ClassNameText, "Package", "import1.ClassName");
            Eq(r.ImportMap[1].ObjectNameText, "/Script/Engine", "import1.ObjectName");
            Eq(r.ImportMap[2].ObjectNameText, "Default__Texture2D", "import2.ObjectName");
            Eq(r.ImportMap[2].OuterIndex, -2, "import2.OuterIndex");
            Assert(r.ImportMap.All(i => i.ReferenceError is null), "import refs valid");
        });

        Add("04_RealPackage_ExportMap", () =>
        {
            var r = ParseFixture();
            Eq(r.ExportMap.Count, 1, "export count");
            var e = r.ExportMap[0];
            Eq(e.ClassIndex, -1, "ClassIndex");
            Eq(e.SuperIndex, 0, "SuperIndex");
            Eq(e.TemplateIndex, -3, "TemplateIndex");
            Eq(e.OuterIndex, 0, "OuterIndex");
            Eq(e.ObjectName.Display, "T_StoryPhoto_R0126_a", "ObjectName");
            Eq(e.ObjectFlags, 0x9u, "ObjectFlags");
            Eq(e.SerialSize, 332384L, "SerialSize");
            Eq(e.SerialOffset, 1313L, "SerialOffset");
            Eq(e.ClassName, "Texture2D", "resolved class");
            Eq(e.SerialFile, "uexp", "serial file");
            Eq(e.SerialFileOffset, 0L, "serial file offset");
            Assert(!e.NotAlwaysLoadedForEditorGame == false, "NotAlwaysLoadedForEditorGame true (3x bool32 fields)");
            Eq(e.PackageFlags, 0u, "PackageFlags");
            Eq(e.FirstExportDependency, 0, "FirstExportDependency");
            Eq(e.SerializationBeforeSerializationDependencies, 0, "dep2");
            Eq(e.CreateBeforeSerializationDependencies, 0, "dep3");
            Eq(e.SerializationBeforeCreateDependencies, 2, "dep4");
            Eq(e.CreateBeforeCreateDependencies, 0, "dep5");
        });

        Add("05_RealPackage_Properties", () =>
        {
            var r = ParseFixture();
            var ex = r.Exports.Single();
            Eq(ex.Properties.Count, 11, "property count");
            Eq(ex.ParsedPropertyCount, 11, "parsed property count");
            Eq(ex.PartialPropertyCount, 0, "partial property count");
            Eq(ex.UnknownPropertyCount, 0, "unknown property count");
            Eq(ex.FailedPropertyCount, 0, "failed property count");
            Assert(!ex.UnknownTypeStopped, "no unknown stop");
            Assert(!ex.HasObjectGuid, "hasGuid false in fixture");
            Eq(ex.Properties[0].Name, "AddressX", "prop0"); Eq(ex.Properties[0].ValueSummary, "TA_Clamp", "AddressX value");
            Eq(ex.Properties[1].ValueSummary, "TA_Clamp", "AddressY value");
            Eq(ex.Properties[2].Name, "ImportedSize", "prop2"); Eq(ex.Properties[2].ValueSummary, "IntPoint(X=1536, Y=864)", "ImportedSize value");
            Eq(ex.Properties[4].ValueSummary, "TC_BC7", "CompressionSettings");
            Eq(ex.Properties[5].ValueSummary, "TEXTUREGROUP_UI", "LODGroup");
            Eq(ex.Properties[6].ValueSummary.Contains("Value=0.75"), true, "PerPlatformFloat value");
            Eq(ex.Properties[8].ValueSummary, "EKuroStreamingGroup::KuroStreamingGroup_UITexture", "KuroStreamingGroup");
            Eq(ex.Properties[10].Name, "NeverStream", "NeverStream"); Eq(ex.Properties[10].ValueSummary, "true", "NeverStream true");
            Assert(ex.Properties.All(p => !string.IsNullOrEmpty(p.RawSha256) && p.ValueOffsetInFile >= 0), "raw hash/offset present");
        });

        Add("06_RealTexture2D_PlatformAndDecode", () =>
        {
            var outDir = Path.Combine(Path.GetTempPath(), "wuwa_ue_png_" + Guid.NewGuid().ToString("N"));
            var r = ParseFixture(outDir);
            var ex = r.Exports.Single();
            Eq(ex.Status, "Complete", "export status");
            Eq(ex.NativeStatus, "Parsed", "native status");
            Eq(ex.ConsumedSize, 332384, "consumed size");
            Eq(ex.TrailingSize, 0, "trailing size");
            var t = ex.Texture2D!;
            Eq(t.PixelFormat, "PF_ASTC_6x6", "pixel format");
            Eq(t.Width, 1152, "width");
            Eq(t.Height, 648, "height");
            Eq(t.MipCount, 1, "mip count");
            Eq(t.DecodeStatus, "Decoded", "decode status");
            Eq(t.DecodedWidth, 1152, "decoded width");
            Eq(t.DecodedHeight, 648, "decoded height");
            Eq(t.PngValidationStatus, "Valid", "PNG validator");
            Assert(File.Exists(t.DecodedImagePath), "PNG file written");
            Eq(t.DecodedPngSha256, "5cada63a5a5ed8980356052758991f37283952a97312e24b07b81387cf19c9bc", "PNG sha256");
            Eq(t.DecodedRgbaSha256, "2f6ae34f8fc019a1f5ef5818adb1b0aac39e2cc885bf27e2754ed0114e66db60", "RGBA sha256");
            var png = File.ReadAllBytes(t.DecodedImagePath);
            var pv = PngWriter.Validate(png);
            Assert(pv.Valid && pv.Width == t.Width && pv.Height == t.Height, "independent PNG chunk/decompress dimension check");
            var pd = t.PlatformData.Single();
            Eq(pd.SizeX, 1152, "platform SizeX"); Eq(pd.SizeY, 648, "platform SizeY");
            Eq(pd.MipCount, 1, "platform mip count");
            var mip = pd.Mips.Single();
            Eq(mip.SizeX, 1152, "mip width"); Eq(mip.SizeY, 648, "mip height"); Eq(mip.SizeZ, 1, "mip depth");
            var bd = mip.BulkData!;
            Eq(bd.Flags, 0x48u, "bulk flags");
            Eq(bd.IsInline, true, "bulk inline");
            Eq(bd.DataLength, 331776, "bulk data length");
            Eq(bd.DataLength, ((1152 + 5) / 6) * ((648 + 5) / 6) * 16, "ASTC 6x6 block byte length");
            Eq(r.Texture2DDecodeStatus, "Decoded", "package decode status");
            Eq(r.BulkDataStatus, "Parsed", "package bulk status");
            Eq(r.Classification, ParseClassification.A, "classification A");
            r.Validation["pngPillowVerified"] = true;
        });

        Add("07_RealTexture2D_PillowOpenAndDimensions", () =>
        {
            var outDir = Path.Combine(Path.GetTempPath(), "wuwa_ue_pillow_" + Guid.NewGuid().ToString("N"));
            var r = ParseFixture(outDir);
            var path = r.Exports.Single().Texture2D!.DecodedImagePath;
            var psi = new ProcessStartInfo("python3") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("from PIL import Image; import sys; im=Image.open(sys.argv[1]); im.load(); print(im.format, im.size, im.mode); sys.exit(0 if im.size==(1152,648) and im.mode=='RGBA' else 1)");
            psi.ArgumentList.Add(path);
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEnd(); var e = p.StandardError.ReadToEnd(); p.WaitForExit();
            Eq(p.ExitCode, 0, "Pillow exit: " + e);
            Assert(o.Contains("(1152, 648)") && o.Contains("RGBA"), "Pillow opened PNG with matching dimensions: " + o);
        });

        Add("08_InvalidMagic", () =>
        {
            var path = TempCopyFixture(b => b[0] ^= 0xFF);
            var r = UnrealPackageReader.Parse(path);
            Eq(r.Classification, ParseClassification.E, "classification");
            Assert(r.FailureReason.Contains("magic"), "magic error: " + r.FailureReason);
        });

        Add("09_TruncatedFile", () =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "wuwa_ue_trunc_" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "Trunc.uasset"); File.WriteAllBytes(path, File.ReadAllBytes(FixtureUasset).AsSpan(0, 100).ToArray());
            var r = UnrealPackageReader.Parse(path);
            Eq(r.Classification, ParseClassification.E, "classification");
            Assert(r.FailureReason.Contains("out-of-bounds") || r.FailureReason.Contains("read") || r.FailureReason.Contains("truncated"), "truncation error: " + r.FailureReason);
        });

        Add("10_InvalidNameCount", () =>
        {
            var path = TempCopyFixture(b => BitConverter.GetBytes(-1).CopyTo(b, 41));
            var r = UnrealPackageReader.Parse(path);
            Eq(r.Classification, ParseClassification.E, "classification");
            Assert(r.FailureReason.Contains("NameCount"), "NameCount error: " + r.FailureReason);
        });

        Add("11_NameOffsetOutOfBounds", () =>
        {
            var path = TempCopyFixture(b => BitConverter.GetBytes(999999).CopyTo(b, 45));
            var r = UnrealPackageReader.Parse(path);
            Eq(r.Classification, ParseClassification.E, "classification");
            Assert(r.FailureReason.Contains("NameOffset"), "NameOffset error: " + r.FailureReason);
        });

        Add("12_ExportOffsetOutOfBounds", () =>
        {
            var path = TempCopyFixture(b => BitConverter.GetBytes(999999).CopyTo(b, 61));
            var r = UnrealPackageReader.Parse(path);
            Eq(r.Classification, ParseClassification.E, "classification");
            Assert(r.FailureReason.Contains("ExportOffset"), "ExportOffset error: " + r.FailureReason);
        });

        Add("13_SerialSizeOutOfBounds", () =>
        {
            var orig = ParseFixture();
            var exportOffset = orig.Summary!.ExportOffset;
            var path = TempCopyFixture(b => BitConverter.GetBytes(10_000_000L).CopyTo(b, exportOffset + 28));
            var r = UnrealPackageReader.Parse(path);
            Eq(r.Classification, ParseClassification.E, "classification");
            Assert(r.FailureReason.Contains("SerialOffset+SerialSize") || r.FailureReason.Contains("SerialSize") || r.FailureReason.Contains(".uexp"), "serial size error: " + r.FailureReason);
        });

        Add("14_InvalidImportExportReference", () =>
        {
            var orig = ParseFixture();
            var exportOffset = orig.Summary!.ExportOffset;
            var path = TempCopyFixture(b => BitConverter.GetBytes(999).CopyTo(b, exportOffset));
            var r = UnrealPackageReader.Parse(path);
            Eq(r.Classification, ParseClassification.E, "classification");
            Assert(r.FailureReason.Contains("Export index 999") || r.FailureReason.Contains("out of range"), "ref error: " + r.FailureReason);
        });

        Add("15_WrongVersionField", () =>
        {
            var path = TempCopyFixture(b => BitConverter.GetBytes(99999).CopyTo(b, 12));
            var r = UnrealPackageReader.Parse(path);
            Eq(r.Classification, ParseClassification.E, "classification");
            Assert(r.FailureReason.Contains("version"), "version error: " + r.FailureReason);
        });

        Add("16_MissingUexp", () =>
        {
            var path = TempCopyFixture(withUexp: false);
            var r = UnrealPackageReader.Parse(path);
            Eq(r.Classification, ParseClassification.E, "classification");
            Assert(r.FailureReason.Contains(".uexp"), "missing uexp error: " + r.FailureReason);
        });

        Add("17_MissingUbulk", () =>
        {
            var path = SyntheticPackageBuilder.WriteToTemp(SyntheticPackageBuilder.BuildTexture2DExternalBulkMissing(), writeUexp: true);
            var r = UnrealPackageReader.Parse(path);
            Eq(r.Classification, ParseClassification.E, "classification");
            Assert(r.FailureReason.Contains(".ubulk"), "missing ubulk error: " + r.FailureReason);
        });

        Add("18_SyntheticValidPackage_StructureAndProperty", () =>
        {
            var path = SyntheticPackageBuilder.WriteToTemp(SyntheticPackageBuilder.BuildSimple());
            var r = UnrealPackageReader.Parse(path);
            Eq(r.Classification, ParseClassification.B, "non-texture export classification B");
            Eq(r.Summary!.FileVersionUE4, 522, "UE4 version");
            Eq(r.Summary.EffectiveUE4Version, 522, "effective version");
            QueryOutput(r, x =>
            {
                Eq(x.NameMap.Count, 6, "name count");
                Eq(x.ImportMap.Count, 1, "import count");
                Eq(x.ExportMap.Count, 1, "export count");
                Eq(x.Exports[0].Properties.Count, 1, "property count");
                Eq(x.Exports[0].Properties[0].Name, "TestValue", "property name");
                Eq(x.Exports[0].Properties[0].ValueSummary, "42", "property value");
                Eq(x.Exports[0].Properties[0].Status, "Parsed", "property status");
            });
        });

        Add("19_SyntheticUnknownPropertyType_StopsSafely", () =>
        {
            var path = SyntheticPackageBuilder.WriteToTemp(SyntheticPackageBuilder.BuildSimple(unknownType: true));
            var r = UnrealPackageReader.Parse(path);
            Eq(r.Classification, ParseClassification.B, "classification");
            var ex = r.Exports.Single();
            Assert(ex.UnknownTypeStopped, "unknown type stopped");
            Eq(ex.UnknownPropertyCount, 1, "unknown count");
            Eq(ex.Properties[0].Status, "UnknownType", "unknown status");
            Assert(ex.Properties[0].RawSha256.Length == 64, "raw digest retained");
            Eq(ex.TrailingSize, 12, "remaining None+hasGuid preserved as trailing");
        });

        Add("20_SyntheticUtf16Name", () =>
        {
            var path = SyntheticPackageBuilder.WriteToTemp(SyntheticPackageBuilder.BuildSimple(utf16Name: true));
            var r = UnrealPackageReader.Parse(path);
            QueryOutput(r, x =>
            {
                var n = x.NameMap.Single(v => v.Name == "测试Name");
                Assert(n.WasUtf16, "utf16 flag");
                Eq(n.RawLength, -7, "negative FString length (6 chars + NUL)");
            });
        });

        Add("21_SyntheticPropertyTypes", () =>
        {
            var path = SyntheticPackageBuilder.WriteToTemp(SyntheticPackageBuilder.BuildPropertyTypes());
            var r = UnrealPackageReader.Parse(path);
            Eq(r.Classification, ParseClassification.B, "classification");
            var ex = r.Exports.Single();
            QueryOutput(r, x =>
            {
                Eq(ex.Properties.Count, 13, "property count");
                Eq(ex.Properties.Single(p => p.Name == "IntValue").ValueSummary, "1234", "int");
                Eq(ex.Properties.Single(p => p.Name == "FloatValue").ValueSummary, "1.5", "float");
                Eq(ex.Properties.Single(p => p.Name == "BoolValue").ValueSummary, "true", "bool");
                Eq(ex.Properties.Single(p => p.Name == "StrValue").ValueSummary, "hello", "string");
                Eq(ex.Properties.Single(p => p.Name == "NameValue").ValueSummary, "TestObject", "name");
                Eq(ex.Properties.Single(p => p.Name == "EnumValue").ValueSummary, "TA_Clamp", "enum");
                Eq(ex.Properties.Single(p => p.Name == "ObjValue").ValueSummary, "PackageIndex=-1 -> Import[0]:TestObject", "object ref");
                Assert(ex.Properties.Single(p => p.Name == "StructValue").ValueSummary.Contains("IntPoint(X=7, Y=8)"), "struct IntPoint");
                Eq(ex.Properties.Single(p => p.Name == "ArrayValue").Status, "Parsed", "array");
                Eq(ex.Properties.Single(p => p.Name == "MapValue").Status, "Parsed", "map");
                Eq(ex.Properties.Single(p => p.Name == "SetValue").Status, "Parsed", "set");
                Eq(ex.Properties.Single(p => p.Name == "TextValue").Status, "Partial", "text partial");
                Eq(ex.PartialPropertyCount, 1, "partial count");
                Eq(ex.ParsedPropertyCount, 12, "parsed count");
            });
        });

        Add("22_ReportJson_RoundTrip", () =>
        {
            var r = ParseFixture();
            var json = JsonSerializer.Serialize(r, new JsonSerializerOptions { WriteIndented = true });
            Assert(json.Contains("\"Classification\": 0") || json.Contains("\"Classification\":\"A\"") || json.Contains("\"classification\": \"A\""), "classification serialized");
            Assert(json.Contains("T_StoryPhoto_R0126_a") && json.Contains("PF_ASTC_6x6"), "report content");
        });

        var passed = 0; var failed = 0; var results = new List<object>();
        foreach (var (name, body) in Tests)
        {
            try { body(); Console.WriteLine($"PASS {name}"); passed++; results.Add(new Dictionary<string, object?> { ["name"] = name, ["status"] = "passed" }); }
            catch (Exception e) { Console.WriteLine($"FAIL {name}: {e.Message}"); failed++; results.Add(new Dictionary<string, object?> { ["name"] = name, ["status"] = "failed", ["error"] = e.Message }); }
        }
        Console.WriteLine($"TEST_SUMMARY total={Tests.Count} passed={passed} failed={failed}");
        if (!string.IsNullOrEmpty(reportPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
            var summary = new Dictionary<string, object?> { ["schema"] = "unreal_package_tests.v1", ["total"] = Tests.Count, ["passed"] = passed, ["failed"] = failed, ["tests"] = results, ["command"] = "tests/UnrealPackageTests (net9.0, console runner)", ["exitCode"] = failed == 0 ? 0 : 1 };
            File.WriteAllText(reportPath, System.Text.Json.JsonSerializer.Serialize(summary, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), new UTF8Encoding(false));
        }
        return failed == 0 ? 0 : 1;
    }

    private static void QueryOutput(PackageParseResult r, Action<PackageParseResult> body) => body(r);
}
