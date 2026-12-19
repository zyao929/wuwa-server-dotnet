using System.IO.Compression;

namespace Wuwa.Unreal;

public sealed class PackageParseContext
{
    public required PackageSummaryRecord Summary;
    public required IReadOnlyList<NameEntryRecord> Names;
    public required IReadOnlyList<ImportRecord> Imports;
    public required IReadOnlyList<ExportRecord> Exports;
    public required UnrealParseOptions Options;
    public required string UassetPath;
    public string? UexpPath;
    public string? UbulkPath;
    public bool UbulkExists;
}

public static class BulkDataReader
{
    private const uint FlagPayloadAtEndOfFile = 0x1;
    private const uint FlagSerializeCompressedZlib = 0x2;
    private const uint FlagSingleUse = 0x8;
    private const uint FlagUnused = 0x20;
    private const uint FlagForceInlinePayload = 0x40;
    private const uint FlagPayloadInSeperateFile = 0x100;
    private const uint FlagSize64Bit = 0x2000;
    private const uint FlagDuplicateNonOptionalPayload = 0x4000;
    private const uint FlagBadDataVersion = 0x8000;
    private const uint FlagNoOffsetFixUp = 0x10000;
    private const uint FlagOptionalPayload = 0x800;
    private const uint FlagLazyLoadable = 0x40000;

    public static BulkDataRecord Read(UnrealArchiveReader reader, PackageParseContext ctx, string owner)
    {
        var rec = new BulkDataRecord { Owner = owner, HeaderOffsetInFile = reader.AbsolutePosition };
        rec.Flags = reader.ReadUInt32();
        rec.FlagsText = DescribeFlags(rec.Flags);
        var size64 = (rec.Flags & FlagSize64Bit) != 0;
        rec.ElementCount = size64 ? checked((int)reader.ReadInt64()) : reader.ReadInt32();
        rec.SizeOnDisk = size64 ? reader.ReadInt64() : reader.ReadUInt32();
        if (rec.ElementCount < 0) throw new UnrealPackageException($"{owner}: negative BulkData ElementCount {rec.ElementCount}");
        if (rec.SizeOnDisk < 0) throw new UnrealPackageException($"{owner}: negative BulkData SizeOnDisk {rec.SizeOnDisk}");
        rec.OffsetInFileField = ctx.Summary.EffectiveUE4Version >= 198 ? reader.ReadInt64() : reader.ReadInt32();
        rec.EffectiveOffset = rec.OffsetInFileField;
        if ((rec.Flags & FlagNoOffsetFixUp) == 0) rec.EffectiveOffset += ctx.Summary.BulkDataStartOffset;
        if ((rec.Flags & FlagBadDataVersion) != 0) reader.Skip(2);
        if ((rec.Flags & FlagDuplicateNonOptionalPayload) != 0)
        {
            reader.Skip(4); // DuplicateFlags
            reader.Skip(size64 ? 8 : 4); // DuplicateSizeOnDisk
            reader.Skip(ctx.Summary.EffectiveUE4Version >= 198 ? 8 : 4); // DuplicateOffset
        }

        if ((rec.Flags & FlagUnused) != 0 || rec.SizeOnDisk == 0)
        {
            rec.Data = Array.Empty<byte>();
            rec.DataLength = 0;
            rec.DataFile = reader.SourceName;
            rec.DataFileOffset = reader.AbsolutePosition;
            rec.DataSha256 = UnrealArchiveReader.Sha256Hex(ReadOnlySpan<byte>.Empty);
            rec.Status = "Empty";
            return rec;
        }

        byte[] data;
        var inline = (rec.Flags & FlagForceInlinePayload) != 0 || (rec.Flags & FlagLazyLoadable) != 0 || rec.Flags == 0;
        if (inline)
        {
            rec.IsInline = true;
            rec.DataFile = reader.SourceName;
            rec.DataFileOffset = reader.AbsolutePosition;
            if (rec.SizeOnDisk > reader.Remaining)
                throw new UnrealPackageException($"{owner}: inline BulkData size {rec.SizeOnDisk} exceeds remaining {reader.Remaining} at {reader.Position}");
            data = reader.ReadBytes(checked((int)rec.SizeOnDisk));
        }
        else if ((rec.Flags & (FlagPayloadInSeperateFile | FlagOptionalPayload | FlagPayloadAtEndOfFile)) != 0)
        {
            if (!ctx.UbulkExists || string.IsNullOrEmpty(ctx.UbulkPath))
                throw new UnrealPackageException($"{owner}: BulkData requires external .ubulk file {ctx.UbulkPath ?? "<missing>"} (flags={rec.FlagsText})");
            var all = File.ReadAllBytes(ctx.UbulkPath);
            long off = rec.OffsetInFileField;
            if (off < 0 || off + rec.SizeOnDisk > all.LongLength)
                throw new UnrealPackageException($"{owner}: .ubulk offset {off}+{rec.SizeOnDisk} outside {ctx.UbulkPath} length {all.LongLength}");
            data = new byte[checked((int)rec.SizeOnDisk)];
            Buffer.BlockCopy(all, (int)off, data, 0, data.Length);
            rec.DataFile = ctx.UbulkPath;
            rec.DataFileOffset = off;
        }
        else
        {
            throw new UnrealPackageException($"{owner}: unsupported BulkData flags 0x{rec.Flags:X8} ({rec.FlagsText})");
        }

        if ((rec.Flags & FlagSerializeCompressedZlib) != 0)
        {
            using var input = new MemoryStream(data);
            using var z = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            z.CopyTo(output);
            data = output.ToArray();
            if (data.Length != rec.ElementCount)
                throw new UnrealPackageException($"{owner}: zlib BulkData decompressed {data.Length} != ElementCount {rec.ElementCount}");
        }
        rec.Data = data;
        rec.DataLength = data.Length;
        rec.DataSha256 = UnrealArchiveReader.Sha256Hex(data);
        if ((rec.Flags & FlagSerializeCompressedZlib) == 0 && data.Length != rec.ElementCount)
        {
            // For byte bulk data ElementCount is the byte count. Keep a warning-like status if it differs.
            rec.Status = "ParsedSizeMismatch";
            rec.Error = $"ElementCount {rec.ElementCount} != payload bytes {data.Length}";
        }
        else rec.Status = "Parsed";
        return rec;
    }

    private static string DescribeFlags(uint flags)
    {
        var names = new List<string>();
        void Add(uint bit, string name) { if ((flags & bit) != 0) names.Add(name); }
        Add(FlagPayloadAtEndOfFile, "PayloadAtEndOfFile");
        Add(FlagSerializeCompressedZlib, "SerializeCompressedZLIB");
        Add(0x4, "ForceSingleElementSerialization");
        Add(FlagSingleUse, "SingleUse");
        Add(0x10, "CompressedLZO");
        Add(FlagUnused, "Unused");
        Add(FlagForceInlinePayload, "ForceInlinePayload");
        Add(0x80, "ForceStreamPayload");
        Add(FlagPayloadInSeperateFile, "PayloadInSeperateFile");
        Add(0x200, "SerializeCompressedBitWindow");
        Add(0x400, "Force_NOT_InlinePayload");
        Add(FlagOptionalPayload, "OptionalPayload");
        Add(0x1000, "MemoryMappedPayload");
        Add(FlagSize64Bit, "Size64Bit");
        Add(FlagDuplicateNonOptionalPayload, "DuplicateNonOptionalPayload");
        Add(FlagBadDataVersion, "BadDataVersion");
        Add(FlagNoOffsetFixUp, "NoOffsetFixUp");
        Add(FlagLazyLoadable, "LazyLoadable");
        return names.Count == 0 ? "None" : string.Join("|", names);
    }
}
