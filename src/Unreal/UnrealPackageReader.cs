using System.Security.Cryptography;

namespace Wuwa.Unreal;

public static class UnrealPackageReader
{
    public const string Version = "1.0.0";

    public static PackageParseResult Parse(string uassetPath, UnrealParseOptions? options = null)
    {
        options ??= new UnrealParseOptions();
        var result = new PackageParseResult { UassetPath = Path.GetFullPath(uassetPath) };
        try
        {
            ParseInternal(result, uassetPath, options);
            return result;
        }
        catch (Exception e)
        {
            result.Classification = ParseClassification.E;
            result.FailureReason = e.Message;
            result.Errors.Add(e.Message);
            if (result.SummaryStatus == "NotRun") result.SummaryStatus = "Failed";
            else if (result.NameMapStatus == "NotRun") result.NameMapStatus = "Failed";
            return result;
        }
    }

    public static PackageParseResult ParseOrThrow(string uassetPath, UnrealParseOptions? options = null)
    {
        var r = Parse(uassetPath, options);
        if (r.Classification == ParseClassification.E) throw new UnrealPackageException(r.FailureReason);
        return r;
    }

    private static void ParseInternal(PackageParseResult result, string uassetPath, UnrealParseOptions options)
    {
        var full = Path.GetFullPath(uassetPath);
        if (!File.Exists(full)) throw new UnrealPackageException($"uasset not found: {full}");
        var uasset = File.ReadAllBytes(full);
        result.FileSize = uasset.LongLength;
        result.Sha256 = UnrealArchiveReader.Sha256Hex(uasset);
        var uexpPath = Path.ChangeExtension(full, ".uexp");
        var ubulkPath = Path.ChangeExtension(full, ".ubulk");
        byte[]? uexp = null;
        if (File.Exists(uexpPath)) { uexp = File.ReadAllBytes(uexpPath); result.UexpPath = uexpPath; result.UexpSize = uexp.LongLength; result.UexpSha256 = UnrealArchiveReader.Sha256Hex(uexp); }
        if (File.Exists(ubulkPath)) result.UbulkPath = ubulkPath;

        var ur = new UnrealArchiveReader(uasset, full);
        var summary = PackageSummaryReader.Read(ur, options, full);
        result.Summary = summary;
        result.SummaryStatus = "Parsed";
        result.VersionEvidence = summary.VersionSource;
        result.Validation["summaryEndOffset"] = summary.SummaryEndOffset;
        result.Validation["effectiveUE4Version"] = summary.EffectiveUE4Version;
        result.Validation["legacyFileVersion"] = summary.LegacyFileVersion;
        result.Validation["isUnversioned"] = summary.IsUnversioned;
        result.Validation["customVersionCount"] = summary.CustomVersions.Count;
        result.Validation["packageFlags"] = $"0x{summary.PackageFlags:X8}";
        result.Validation["filterEditorOnly"] = summary.IsFilterEditorOnly;

        var names = NameMapReader.Read(new UnrealArchiveReader(uasset, full), summary);
        result.NameMap = names;
        result.NameMapStatus = "Parsed";
        result.Validation["nameMapFinalOffset"] = names.Count > 0 ? names[^1].Offset : summary.NameOffset;

        var imports = ImportMapReader.Read(new UnrealArchiveReader(uasset, full), summary, names);
        result.ImportMap = imports;
        result.ImportMapStatus = "Parsed";

        var exports = ExportMapReader.Read(new UnrealArchiveReader(uasset, full), summary, names);
        result.ExportMap = exports;
        result.ExportMapStatus = "Parsed";

        ValidateReferences(summary, imports, exports);
        ResolveExportLocations(summary, exports, uexp, full, uexpPath, uasset);
        result.Validation["exportSerialTrailingUexpBytes"] = uexp is null ? 0 : Math.Max(0, uexp.LongLength - (exports.Count == 0 ? 0 : exports.Max(e => e.SerialOffset - summary.TotalHeaderSize + e.SerialSize)));

        var ctx = new PackageParseContext
        {
            Summary = summary, Names = names, Imports = imports, Exports = exports, Options = options,
            UassetPath = full, UexpPath = result.UexpPath, UbulkPath = result.UbulkPath, UbulkExists = result.UbulkPath is not null,
        };

        foreach (var export in exports)
        {
            var er = new ExportParseResult
            {
                ExportIndex = export.Index,
                ObjectName = export.ObjectName.Display,
                ClassName = export.ClassName,
                DataSize = checked((int)export.SerialSize),
            };
            result.Exports.Add(er);
            result.UObjectTypeDistribution[export.ClassName] = result.UObjectTypeDistribution.TryGetValue(export.ClassName, out var n) ? n + 1 : 1;
            try
            {
                byte[] slice;
                if (export.SerialFile == "uasset") slice = Slice(uasset, export.SerialFileOffset, export.SerialSize, full);
                else
                {
                    if (uexp is null) throw new UnrealPackageException($"Missing .uexp for export {export.ObjectName.Display}");
                    slice = Slice(uexp, export.SerialFileOffset, export.SerialSize, uexpPath);
                }
                var xr = new UnrealArchiveReader(slice, export.SerialFile == "uasset" ? full : uexpPath!, export.SerialFileOffset);
                UObjectPropertyReader.ParseProperties(xr, ctx, export, er);
                if (er.UnknownTypeStopped)
                {
                    er.NativeStatus = "StoppedAfterUnknownProperty";
                    er.Status = "Partial";
                    er.TrailingSize = checked((int)xr.Remaining);
                    er.TrailingSha256 = xr.Remaining > 0 ? UnrealArchiveReader.Sha256Hex(xr.ReadSpan((int)xr.Remaining)) : UnrealArchiveReader.Sha256Hex(ReadOnlySpan<byte>.Empty);
                    er.ConsumedSize = (int)xr.Position;
                }
                else if (string.Equals(export.ClassName, "Texture2D", StringComparison.Ordinal))
                {
                    Texture2DReader.ParseNative(xr, ctx, export, er);
                    if (options.DecodeTextures && er.Texture2D is not null && er.NativeStatus == "Parsed")
                        Texture2DReader.DecodeAndValidate(er.Texture2D, er, ctx, options.OutputImageDirectory);
                    er.ConsumedSize = (int)xr.Position;
                    er.TrailingSize = checked((int)xr.Remaining);
                    er.TrailingSha256 = er.TrailingSize > 0 ? UnrealArchiveReader.Sha256Hex(xr.ReadSpan(er.TrailingSize)) : UnrealArchiveReader.Sha256Hex(ReadOnlySpan<byte>.Empty);
                    if (er.NativeStatus == "Parsed" && er.Texture2D?.DecodeStatus == "Decoded" && er.PartialPropertyCount == 0 && er.FailedPropertyCount == 0 && er.UnknownPropertyCount == 0)
                        er.Status = "Complete";
                    else
                        er.Status = "Partial";
                }
                else
                {
                    er.NativeStatus = "NotImplementedForClass";
                    er.ConsumedSize = (int)xr.Position;
                    er.TrailingSize = checked((int)xr.Remaining);
                    er.TrailingSha256 = er.TrailingSize > 0 ? UnrealArchiveReader.Sha256Hex(xr.ReadSpan(er.TrailingSize)) : UnrealArchiveReader.Sha256Hex(ReadOnlySpan<byte>.Empty);
                    er.Status = er.PartialPropertyCount == 0 && er.FailedPropertyCount == 0 && er.UnknownPropertyCount == 0 ? "StructureParsed" : "Partial";
                }
                if (er.ConsumedSize > export.SerialSize)
                    throw new UnrealPackageException($"Export {export.ObjectName.Display}: consumed {er.ConsumedSize} > SerialSize {export.SerialSize}");
            }
            catch (Exception e)
            {
                er.Status = "Failed";
                er.Error = e.Message;
                result.Errors.Add($"Export[{export.Index}] {export.ObjectName.Display}: {e.Message}");
            }
        }

        result.AllBulkData = result.Exports.Where(e => e.Texture2D is not null).SelectMany(e => e.BulkData).ToList();
        result.PropertiesParsed = result.Exports.Sum(e => e.ParsedPropertyCount);
        result.PropertiesPartial = result.Exports.Sum(e => e.PartialPropertyCount);
        result.PropertiesUnknown = result.Exports.Sum(e => e.UnknownPropertyCount);
        result.PropertiesFailed = result.Exports.Sum(e => e.FailedPropertyCount);

        if (result.AllBulkData.Any(b => b.Status == "Failed")) result.BulkDataStatus = "Failed";
        else if (result.AllBulkData.Any(b => b.Status != "Parsed" && b.Status != "Empty")) result.BulkDataStatus = "Partial";
        else if (result.AllBulkData.Count > 0) result.BulkDataStatus = "Parsed";
        else result.BulkDataStatus = "NotPresent";

        var tex = result.Exports.Select(e => e.Texture2D).Where(t => t is not null).Cast<Texture2DRecord>().ToList();
        if (tex.Count == 0) result.Texture2DDecodeStatus = "NoTexture2D";
        else if (tex.All(t => t.DecodeStatus == "Decoded")) result.Texture2DDecodeStatus = "Decoded";
        else if (tex.Any(t => t.DecodeStatus == "UnsupportedPixelFormat")) result.Texture2DDecodeStatus = "UnsupportedPixelFormat";
        else result.Texture2DDecodeStatus = "Failed";

        if (result.Exports.Count == 0)
        {
            result.Classification = ParseClassification.C;
            result.FailureReason = "Package has no exports";
        }
        else if (result.Exports.Any(e => e.Status == "Failed"))
        {
            result.Classification = ParseClassification.E;
            result.FailureReason = string.Join("; ", result.Errors);
        }
        else if (result.Exports.All(e => e.Status == "Complete"))
            result.Classification = ParseClassification.A;
        else if (result.Exports.Any(e => e.Status is "Partial" or "StructureParsed"))
            result.Classification = ParseClassification.B;
        else
            result.Classification = ParseClassification.C;
    }

    private static void ValidateReferences(PackageSummaryRecord summary, List<ImportRecord> imports, List<ExportRecord> exports)
    {
        void CheckIndex(int idx, string where)
        {
            if (idx == 0) return;
            if (idx > 0) { var ei = idx - 1; if (ei < 0 || ei >= exports.Count) throw new UnrealPackageException($"{where}: Export index {idx} out of range (export count {exports.Count})"); }
            else { var ii = -idx - 1; if (ii < 0 || ii >= imports.Count) throw new UnrealPackageException($"{where}: Import index {idx} out of range (import count {imports.Count})"); }
        }
        foreach (var im in imports)
        {
            try { CheckIndex(im.OuterIndex, $"Import[{im.Index}] {im.ObjectName.Display}"); }
            catch (Exception e) { im.ReferenceError = e.Message; throw; }
        }
        foreach (var ex in exports)
        {
            try
            {
                if (ex.ClassIndex == 0) throw new UnrealPackageException($"Export[{ex.Index}] {ex.ObjectName.Display}: ClassIndex is null");
                CheckIndex(ex.ClassIndex, $"Export[{ex.Index}] ClassIndex");
                CheckIndex(ex.SuperIndex, $"Export[{ex.Index}] SuperIndex");
                CheckIndex(ex.TemplateIndex, $"Export[{ex.Index}] TemplateIndex");
                CheckIndex(ex.OuterIndex, $"Export[{ex.Index}] OuterIndex");
                ex.ClassName = ResolveIndexName(ex.ClassIndex, imports, exports);
                ex.OuterName = ex.OuterIndex == 0 ? "Package" : ResolveIndexName(ex.OuterIndex, imports, exports);
            }
            catch (Exception e) { ex.ReferenceError = e.Message; throw; }
        }
        if (summary.ExportCount != exports.Count || summary.ImportCount != imports.Count)
            throw new UnrealPackageException("Export/Import count mismatch after parsing");
    }

    private static string ResolveIndexName(int idx, List<ImportRecord> imports, List<ExportRecord> exports)
    {
        if (idx == 0) return "null";
        if (idx > 0) return exports[idx - 1].ObjectName.Display;
        return imports[-idx - 1].ObjectName.Display;
    }

    private static void ResolveExportLocations(PackageSummaryRecord summary, List<ExportRecord> exports, byte[]? uexp, string uassetPath, string uexpPath, byte[] uasset)
    {
        foreach (var ex in exports)
        {
            if (ex.SerialSize < 0 || ex.SerialOffset < 0) throw new UnrealPackageException($"Export[{ex.Index}] invalid serial range");
            if (uexp is not null && ex.SerialOffset >= summary.TotalHeaderSize)
            {
                var rel = ex.SerialOffset - summary.TotalHeaderSize;
                if (rel < 0 || rel + ex.SerialSize > uexp.LongLength)
                    throw new UnrealPackageException($"Export[{ex.Index}] {ex.ObjectName.Display}: SerialOffset+SerialSize ({ex.SerialOffset}+{ex.SerialSize}) exceeds .uexp length {uexp.LongLength} (relative {rel})");
                ex.SerialFile = "uexp";
                ex.SerialFileOffset = rel;
            }
            else if (ex.SerialOffset + ex.SerialSize <= uasset.LongLength)
            {
                ex.SerialFile = "uasset";
                ex.SerialFileOffset = ex.SerialOffset;
            }
            else if (uexp is null)
            {
                throw new UnrealPackageException($"Export[{ex.Index}] {ex.ObjectName.Display}: missing .uexp (SerialSize={ex.SerialSize}, uasset length={uasset.LongLength})");
            }
            else
            {
                throw new UnrealPackageException($"Export[{ex.Index}] {ex.ObjectName.Display}: SerialOffset+SerialSize outside uasset/.uexp ({ex.SerialOffset}+{ex.SerialSize})");
            }
            if (ex.SerialSize > int.MaxValue) throw new UnrealPackageException($"Export[{ex.Index}] SerialSize too large: {ex.SerialSize}");
        }
    }

    private static byte[] Slice(byte[] source, long offset, long size, string path)
    {
        if (offset < 0 || size < 0 || offset + size > source.LongLength)
            throw new UnrealPackageException($"{path}: export slice {offset}+{size} outside length {source.LongLength}");
        var b = new byte[(int)size];
        Buffer.BlockCopy(source, (int)offset, b, 0, (int)size);
        return b;
    }
}
