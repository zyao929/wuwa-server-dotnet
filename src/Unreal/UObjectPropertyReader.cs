using System.Globalization;
using System.Text;

namespace Wuwa.Unreal;

public static class UObjectPropertyReader
{
    public const uint ObjectFlagClassDefaultObject = 0x10;
    private sealed class TagInfo
    {
        public string? StructName;
        public string? StructGuid;
        public bool BoolVal;
        public string? EnumName;
        public string? InnerType;
        public string? ValueType;
    }

    private sealed record DecodeOutcome(string Status, string Summary, object? Value, string? Error = null);

    public static void ParseProperties(UnrealArchiveReader reader, PackageParseContext ctx, ExportRecord export, ExportParseResult result)
    {
        var names = ctx.Names;
        var propIndex = 0;
        while (reader.Position < reader.Length)
        {
            var tagStart = reader.Position;
            var name = reader.ReadFName(names);
            if (name.Name == "None") break;
            var type = reader.ReadFName(names);
            var size = reader.ReadInt32();
            var arrayIndex = reader.ReadInt32();
            if (size < 0) throw new UnrealPackageException($"Property {name.Display}: negative size {size}");
            if (size > reader.Remaining) throw new UnrealPackageException($"Property {name.Display}: size {size} exceeds remaining {reader.Remaining}");
            var info = ReadTagInfo(reader, ctx, type.Name);
            var hasGuid = ctx.Summary.EffectiveUE4Version >= PackageSummaryReader.VerPropertyGuidInPropertyTag && reader.ReadFlag();
            string? propGuid = hasGuid ? reader.ReadGuidHex() : null;
            var valueStart = reader.Position;
            var raw = reader.ReadBytes(size);

            var rec = new PropertyRecord
            {
                OwnerExport = export.ObjectName.Display,
                PropertyIndex = propIndex,
                Name = name.Display,
                Type = type.Display,
                Size = size,
                ArrayIndex = arrayIndex,
                StructName = info.StructName,
                EnumName = info.EnumName,
                InnerType = info.InnerType,
                ValueType = info.ValueType,
                HasPropertyGuid = hasGuid,
                PropertyGuid = propGuid,
                TagOffset = tagStart,
                TagOffsetInFile = reader.BaseOffset + tagStart,
                ValueOffset = valueStart,
                ValueOffsetInFile = reader.BaseOffset + valueStart,
                RawSha256 = UnrealArchiveReader.Sha256Hex(raw),
                RawHexPrefix = Convert.ToHexString(raw.AsSpan(0, Math.Min(raw.Length, 32))).ToLowerInvariant(),
            };

            var valReader = new UnrealArchiveReader(raw, reader.SourceName, reader.BaseOffset + valueStart);
            try
            {
                var outcome = DecodeValue(type.Name, info, valReader, size, ctx, export);
                rec.Status = outcome.Status;
                rec.ValueSummary = outcome.Summary;
                rec.Value = outcome.Value;
                rec.Error = outcome.Error;
            }
            catch (Exception e)
            {
                rec.Status = "Failed";
                rec.Error = e.Message;
                rec.ValueSummary = "raw:" + rec.RawHexPrefix;
            }
            result.Properties.Add(rec);
            result.ParsedPropertyCount += rec.Status == "Parsed" ? 1 : 0;
            result.PartialPropertyCount += rec.Status == "Partial" ? 1 : 0;
            result.UnknownPropertyCount += rec.Status == "Unsupported" || rec.Status == "UnknownType" ? 1 : 0;
            result.FailedPropertyCount += rec.Status == "Failed" ? 1 : 0;
            propIndex++;
            if (rec.Status == "UnknownType" || rec.Status == "Unsupported")
            {
                result.UnknownTypeStopped = true;
                break;
            }
            if (rec.Status == "Failed")
            {
                result.UnknownTypeStopped = true;
                break;
            }
        }

        if (!result.UnknownTypeStopped && (export.ObjectFlags & ObjectFlagClassDefaultObject) == 0)
        {
            result.HasObjectGuid = reader.ReadBool32();
            if (result.HasObjectGuid) result.ObjectGuid = reader.ReadGuidHex();
        }
    }

    private static TagInfo ReadTagInfo(UnrealArchiveReader reader, PackageParseContext ctx, string typeName)
    {
        var t = new TagInfo();
        switch (typeName)
        {
            case "StructProperty":
                t.StructName = reader.ReadFName(ctx.Names).Display;
                t.StructGuid = reader.ReadGuidHex();
                break;
            case "BoolProperty":
                t.BoolVal = reader.ReadByte() != 0;
                break;
            case "ByteProperty":
            case "EnumProperty":
                t.EnumName = reader.ReadFName(ctx.Names).Display;
                break;
            case "ArrayProperty":
            case "SetProperty":
                t.InnerType = reader.ReadFName(ctx.Names).Display;
                break;
            case "MapProperty":
                t.InnerType = reader.ReadFName(ctx.Names).Display;
                t.ValueType = reader.ReadFName(ctx.Names).Display;
                break;
            case "DelegateProperty":
                // UE4 DelegateProperty tags carry no extra name in the serialized tag.
                break;
        }
        return t;
    }

    private static readonly HashSet<string> KnownPropertyTypes = new(StringComparer.Ordinal)
    {
        "BoolProperty", "Int8Property", "Int16Property", "IntProperty", "Int64Property",
        "UInt16Property", "UInt32Property", "UInt64Property", "FloatProperty", "DoubleProperty",
        "ByteProperty", "EnumProperty", "NameProperty", "StrProperty", "TextProperty", "FText",
        "ObjectProperty", "ClassProperty", "WeakObjectProperty", "SoftObjectProperty",
        "StructProperty", "ArrayProperty", "SetProperty", "MapProperty",
        "DelegateProperty", "MulticastDelegateProperty", "InterfaceProperty"
    };

    private static DecodeOutcome DecodeValue(string type, TagInfo tag, UnrealArchiveReader r, int size, PackageParseContext ctx, ExportRecord owner)
    {
        if (!KnownPropertyTypes.Contains(type))
        {
            var unknownRaw = r.ReadBytes(size);
            return new("UnknownType", $"UnknownPropertyType {type} raw[{size}]={Convert.ToHexString(unknownRaw.AsSpan(0, Math.Min(unknownRaw.Length, 16))).ToLowerInvariant()}",
                new Dictionary<string, object?> { ["type"] = type, ["rawLength"] = size, ["rawHex"] = Convert.ToHexString(unknownRaw).ToLowerInvariant() });
        }
        static string FmtD(double d) => d.ToString("R", CultureInfo.InvariantCulture);
        static DecodeOutcome RawPartial(UnrealArchiveReader rd, byte[] raw, string kind) =>
            new("Partial", $"{kind} raw[{raw.Length}]={Convert.ToHexString(raw.AsSpan(0, Math.Min(raw.Length, 16))).ToLowerInvariant()}", new Dictionary<string, object?> { ["rawLength"] = raw.Length, ["rawHex"] = Convert.ToHexString(raw).ToLowerInvariant() });

        switch (type)
        {
            case "BoolProperty":
                return new("Parsed", tag.BoolVal ? "true" : "false", tag.BoolVal);
            case "Int8Property":
                if (r.Remaining == 1) { var v = (sbyte)r.ReadByte(); return new("Parsed", v.ToString(), v); }
                break;
            case "Int16Property":
                if (r.Remaining == 2) { var v = r.ReadInt16(); return new("Parsed", v.ToString(), v); }
                break;
            case "IntProperty":
                if (r.Remaining == 4) { var v = r.ReadInt32(); return new("Parsed", v.ToString(), v); }
                break;
            case "Int64Property":
                if (r.Remaining == 8) { var v = r.ReadInt64(); return new("Parsed", v.ToString(), v); }
                break;
            case "UInt16Property":
                if (r.Remaining == 2) { var v = r.ReadUInt16(); return new("Parsed", v.ToString(), v); }
                break;
            case "UInt32Property":
                if (r.Remaining == 4) { var v = r.ReadUInt32(); return new("Parsed", v.ToString(), v); }
                break;
            case "UInt64Property":
                if (r.Remaining == 8) { var v = r.ReadUInt64(); return new("Parsed", v.ToString(), v); }
                break;
            case "FloatProperty":
                if (r.Remaining == 4) { var v = r.ReadSingle(); return new("Parsed", FmtD(v), v); }
                break;
            case "DoubleProperty":
                if (r.Remaining == 8) { var v = BitConverter.Int64BitsToDouble(r.ReadInt64()); return new("Parsed", FmtD(v), v); }
                break;
            case "ByteProperty":
                if (size == 1) { var v = r.ReadByte(); return new("Parsed", v.ToString(), v); }
                if (size == 8)
                {
                    var v = r.ReadFName(ctx.Names);
                    return new("Parsed", v.Display, new Dictionary<string, object?> { ["enum"] = tag.EnumName, ["value"] = v.Display });
                }
                break;
            case "EnumProperty":
                if (size >= 8)
                {
                    var v = r.ReadFName(ctx.Names);
                    return new("Parsed", v.Display, new Dictionary<string, object?> { ["enum"] = tag.EnumName, ["value"] = v.Display });
                }
                break;
            case "NameProperty":
                if (size >= 8) { var v = r.ReadFName(ctx.Names); return new("Parsed", v.Display, v.Display); }
                break;
            case "StrProperty":
                try { var v = r.ReadFString(); return new("Parsed", v, v); }
                catch (Exception e) { return new("Failed", "invalid FString", null, e.Message); }
            case "TextProperty":
            case "FText":
                // Recognize FText and preserve exact raw bytes; full FText history parsing is deliberately marked partial.
                var flags = size >= 4 ? r.ReadUInt32() : 0;
                return new("Partial", $"FText(flags=0x{flags:X8}, raw[{size}], history not fully parsed)", new Dictionary<string, object?> { ["flags"] = flags, ["rawLength"] = size });
            case "ObjectProperty":
            case "ClassProperty":
            case "WeakObjectProperty":
                if (size >= 4)
                {
                    var idx = r.ReadInt32();
                    var resolved = ResolvePackageIndex(idx, ctx);
                    return new("Parsed", $"PackageIndex={idx} -> {resolved}", new Dictionary<string, object?> { ["packageIndex"] = idx, ["resolved"] = resolved });
                }
                break;
            case "StructProperty":
                return DecodeStruct(tag, r, size, ctx);
            case "ArrayProperty":
            case "SetProperty":
                return DecodeArrayLike(type, tag, r, size, ctx);
            case "MapProperty":
                return DecodeMap(tag, r, size, ctx);
            case "SoftObjectProperty":
                return RawPartial(r, r.ReadBytes(size), "SoftObjectProperty(not fully decoded)");
            case "DelegateProperty":
            case "MulticastDelegateProperty":
            case "InterfaceProperty":
                return RawPartial(r, r.ReadBytes(size), type + "(not fully decoded)");
        }

        // Known type but the value size did not match the expected fixed width: preserve bytes safely.
        var rawRemaining = r.ReadBytes((int)r.Remaining);
        if (rawRemaining.Length == 0 && size > 0)
            return new("Failed", $"{type}: expected {size} bytes, consumed {r.Position}", null, "size mismatch");
        return RawPartial(r, rawRemaining, type + "(size-mismatch)");
    }

    private static DecodeOutcome DecodeStruct(TagInfo tag, UnrealArchiveReader r, int size, PackageParseContext ctx)
    {
        static string Fmt(float f) => f.ToString("R", CultureInfo.InvariantCulture);
        var sn = tag.StructName ?? "Unknown";
        if (sn == "Guid" && size == 16)
        {
            var g = r.ReadGuidHex();
            return new("Parsed", g, g);
        }
        if (sn == "IntPoint" && size == 8)
        {
            var x = r.ReadInt32(); var y = r.ReadInt32();
            return new("Parsed", $"IntPoint(X={x}, Y={y})", new Dictionary<string, object?> { ["x"] = x, ["y"] = y });
        }
        if ((sn == "Vector" || sn == "Rotator") && size == 12)
        {
            var x = r.ReadSingle(); var y = r.ReadSingle(); var z = r.ReadSingle();
            return new("Parsed", $"{sn}(X={Fmt(x)}, Y={Fmt(y)}, Z={Fmt(z)})", new Dictionary<string, object?> { ["x"] = x, ["y"] = y, ["z"] = z });
        }
        if (sn == "Vector2D" && size == 8)
        {
            var x = r.ReadSingle(); var y = r.ReadSingle();
            return new("Parsed", $"Vector2D(X={Fmt(x)}, Y={Fmt(y)})", new Dictionary<string, object?> { ["x"] = x, ["y"] = y });
        }
        if (sn == "LinearColor" && size == 16)
        {
            var rr = r.ReadSingle(); var g = r.ReadSingle(); var b = r.ReadSingle(); var a = r.ReadSingle();
            return new("Parsed", $"LinearColor(R={Fmt(rr)}, G={Fmt(g)}, B={Fmt(b)}, A={Fmt(a)})", new Dictionary<string, object?> { ["r"] = rr, ["g"] = g, ["b"] = b, ["a"] = a });
        }
        if (sn == "PerPlatformFloat" && size == 8)
        {
            // Observed in the real WuWa sample: int32 flag/presence + float32 value (0.75).
            var flag = r.ReadInt32(); var v = r.ReadSingle();
            return new("Parsed", $"PerPlatformFloat(Flag={flag}, Value={Fmt(v)}; observed layout int32+float32)", new Dictionary<string, object?> { ["layout"] = "int32+float32", ["flag"] = flag, ["value"] = v });
        }
        var raw = r.ReadBytes(size);
        return new("Partial", $"{sn} raw[{size}]={Convert.ToHexString(raw.AsSpan(0, Math.Min(raw.Length, 16))).ToLowerInvariant()}", new Dictionary<string, object?> { ["structName"] = sn, ["rawHex"] = Convert.ToHexString(raw).ToLowerInvariant() });
    }

    private static DecodeOutcome DecodeArrayLike(string kind, TagInfo tag, UnrealArchiveReader r, int size, PackageParseContext ctx)
    {
        if (size < 4) return new("Partial", $"{kind} raw[{size}]", Convert.ToHexString(r.ReadBytes(size)).ToLowerInvariant());
        var count = r.ReadInt32();
        if (count < 0 || count > 10_000_000) return new("Failed", $"{kind}: invalid element count {count}", null, "invalid count");
        var inner = tag.InnerType ?? "Unknown";
        var elems = new List<object?>();
        try
        {
            for (var i = 0; i < count; i++)
            {
                var o = DecodeElement(inner, r, ctx);
                if (o.Status != "Parsed") return new("Partial", $"{kind}<{inner}>(count={count}, first {elems.Count + 1} elements parsed; inner={o.Status})", new Dictionary<string, object?> { ["count"] = count, ["elements"] = elems, ["innerError"] = o.Error });
                elems.Add(o.Value);
            }
            return new("Parsed", $"{kind}<{inner}>(count={count})", new Dictionary<string, object?> { ["count"] = count, ["elements"] = elems });
        }
        catch (Exception e)
        {
            return new("Partial", $"{kind}<{inner}>(count={count}, partial; {e.Message})", new Dictionary<string, object?> { ["count"] = count, ["elements"] = elems }, e.Message);
        }
    }

    private static DecodeOutcome DecodeMap(TagInfo tag, UnrealArchiveReader r, int size, PackageParseContext ctx)
    {
        if (size < 4) return new("Partial", $"Map raw[{size}]", Convert.ToHexString(r.ReadBytes(size)).ToLowerInvariant());
        var count = r.ReadInt32();
        if (count < 0 || count > 10_000_000) return new("Failed", $"Map: invalid element count {count}", null, "invalid count");
        var ki = tag.InnerType ?? "Unknown"; var vi = tag.ValueType ?? "Unknown";
        var pairs = new List<object?>();
        try
        {
            for (var i = 0; i < count; i++)
            {
                var k = DecodeElement(ki, r, ctx); var v = DecodeElement(vi, r, ctx);
                if (k.Status != "Parsed" || v.Status != "Parsed")
                    return new("Partial", $"Map<{ki},{vi}>(count={count}, partial inner)", new Dictionary<string, object?> { ["count"] = count, ["pairs"] = pairs });
                pairs.Add(new Dictionary<string, object?> { ["key"] = k.Value, ["value"] = v.Value });
            }
            return new("Parsed", $"Map<{ki},{vi}>(count={count})", new Dictionary<string, object?> { ["count"] = count, ["pairs"] = pairs });
        }
        catch (Exception e)
        {
            return new("Partial", $"Map<{ki},{vi}>(count={count}, partial; {e.Message})", new Dictionary<string, object?> { ["count"] = count, ["pairs"] = pairs }, e.Message);
        }
    }

    private static DecodeOutcome DecodeElement(string inner, UnrealArchiveReader r, PackageParseContext ctx)
    {
        switch (inner)
        {
            case "IntProperty": return new("Parsed", "", r.ReadInt32());
            case "Int8Property": return new("Parsed", "", (sbyte)r.ReadByte());
            case "Int16Property": return new("Parsed", "", r.ReadInt16());
            case "Int64Property": return new("Parsed", "", r.ReadInt64());
            case "UInt16Property": return new("Parsed", "", r.ReadUInt16());
            case "UInt32Property": return new("Parsed", "", r.ReadUInt32());
            case "UInt64Property": return new("Parsed", "", r.ReadUInt64());
            case "FloatProperty": return new("Parsed", "", r.ReadSingle());
            case "DoubleProperty": return new("Parsed", "", BitConverter.Int64BitsToDouble(r.ReadInt64()));
            case "BoolProperty": return new("Parsed", "", r.ReadBool32());
            case "ByteProperty": return new("Parsed", "", r.ReadByte());
            case "NameProperty": return new("Parsed", "", r.ReadFName(ctx.Names).Display);
            case "EnumProperty": return new("Parsed", "", r.ReadFName(ctx.Names).Display);
            case "StrProperty": return new("Parsed", "", r.ReadFString());
            case "ObjectProperty":
            case "ClassProperty":
            case "WeakObjectProperty":
                { var i = r.ReadInt32(); return new("Parsed", "", new Dictionary<string, object?> { ["packageIndex"] = i, ["resolved"] = ResolvePackageIndex(i, ctx) }); }
        }
        return new("Partial", "", null, $"unsupported inner element type {inner}");
    }

    private static string ResolvePackageIndex(int idx, PackageParseContext ctx)
    {
        if (idx == 0) return "null";
        if (idx > 0)
        {
            var ei = idx - 1;
            if (ei >= ctx.Exports.Count) throw new UnrealPackageException($"PackageIndex {idx} points to missing export {ei}");
            return $"Export[{ei}]:{ctx.Exports[ei].ObjectName.Display}";
        }
        var ii = -idx - 1;
        if (ii >= ctx.Imports.Count) throw new UnrealPackageException($"PackageIndex {idx} points to missing import {ii}");
        return $"Import[{ii}]:{ctx.Imports[ii].ObjectName.Display}";
    }
}
