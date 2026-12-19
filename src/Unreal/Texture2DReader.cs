using System.Buffers.Binary;
using System.Security.Cryptography;
using AssetRipper.TextureDecoder.Astc;
using AssetRipper.TextureDecoder.Rgb.Formats;

namespace Wuwa.Unreal;

public static class Texture2DReader
{
    public static void ParseNative(UnrealArchiveReader r, PackageParseContext ctx, ExportRecord export, ExportParseResult result)
    {
        var tex = result.Texture2D ??= new Texture2DRecord();
        // UTexture::Deserialize: FStripDataFlags, then optional SourceArt FByteBulkData.
        result.StripGlobalFlags = r.ReadByte();
        result.StripClassFlags = r.ReadByte();
        if ((result.StripGlobalFlags & 1) == 0)
        {
            var source = BulkDataReader.Read(r, ctx, export.ObjectName.Display + ".SourceArt");
            tex.SourceArt = source;
            result.BulkData.Add(source);
        }

        // UTexture2D::Deserialize: FStripDataFlags, bCooked, then cooked platform data.
        var strip2Global = r.ReadByte();
        var strip2Class = r.ReadByte();
        result.Cooked = r.ReadBool32();
        if (!result.Cooked)
        {
            result.NativeStatus = "NotCooked";
            return;
        }

        var serializeMipData = true;
        if (ctx.Options.WuwaProfile)
        {
            // CUE4Parse WuWa branch: Peek<FIntVector>(); if X>0 && Y==0 && Z>0 use mip data, else consume bool.
            if (r.Remaining < 12) throw new UnrealPackageException("Texture2D: insufficient bytes for WuWa FIntVector probe");
            var x = BinaryPrimitives.ReadInt32LittleEndian(r.Data.AsSpan((int)r.Position, 4));
            var y = BinaryPrimitives.ReadInt32LittleEndian(r.Data.AsSpan((int)r.Position + 4, 4));
            var z = BinaryPrimitives.ReadInt32LittleEndian(r.Data.AsSpan((int)r.Position + 8, 4));
            serializeMipData = (x > 0 && y == 0 && z > 0) || r.ReadBool32();
        }
        result.SerializeMipData = serializeMipData;

        while (true)
        {
            var pixelFormatName = r.ReadFName(ctx.Names);
            if (pixelFormatName.Name == "None") break;
            if (r.Remaining < 8) throw new UnrealPackageException("Texture2D: truncated pixel-format skip offset");
            var posBeforeOffset = r.Position;
            var delta = r.ReadInt64();
            if (delta < 0) throw new UnrealPackageException($"Texture2D: negative format skip offset {delta} for {pixelFormatName.Display}");
            var skipOffset = checked(posBeforeOffset + delta);
            if (skipOffset < r.Position || skipOffset > r.Length)
                throw new UnrealPackageException($"Texture2D: format skip offset {skipOffset} outside export data {r.Length} for {pixelFormatName.Display}");

            if (string.IsNullOrEmpty(tex.PixelFormat))
            {
                var pd = ReadPlatformData(r, ctx, export, tex, serializeMipData, result, pixelFormatName.Display);
                tex.PlatformData.Add(pd);
                tex.PixelFormat = pixelFormatName.Display;
                tex.Width = pd.SizeX;
                tex.Height = pd.SizeY;
                tex.MipCount = pd.MipCount;
                tex.IsVirtual = pd.IsVirtual;
                if (r.Position != skipOffset)
                {
                    if (r.Position > skipOffset)
                        throw new UnrealPackageException($"Texture2D: platform data consumed past skip offset {r.Position}>{skipOffset}");
                    // CUE4Parse seeks to the recorded skip offset after the platform block.
                    r.Seek(skipOffset);
                }
            }
            else
            {
                r.Seek(skipOffset);
            }
        }

        if (string.IsNullOrEmpty(tex.PixelFormat))
            result.NativeStatus = "NoPlatformData";
        else
            result.NativeStatus = "Parsed";
    }

    private static TexturePlatformDataRecord ReadPlatformData(UnrealArchiveReader r, PackageParseContext ctx, ExportRecord export, Texture2DRecord tex, bool serializeMipData, ExportParseResult result, string pixelFormatName)
    {
        var pd = new TexturePlatformDataRecord();
        pd.SizeX = r.ReadInt32();
        pd.SizeY = r.ReadInt32();
        pd.PackedData = r.ReadUInt32();
        pd.PixelFormat = r.ReadFString();
        pd.HasOptData = (pd.PackedData & (1u << 30)) != 0;
        pd.HasCpuCopy = (pd.PackedData & (1u << 29)) != 0;
        if (pd.HasOptData)
        {
            pd.ExtData = r.ReadUInt32();
            pd.NumMipsInTail = r.ReadUInt32();
        }
        if (pd.HasCpuCopy)
        {
            // FSharedImage in CUE4Parse: SizeX/Y/Z, Format, GammaSpace, byte count (int64), raw bytes.
            r.Skip(12 + 4 + 1);
            var rawCount = r.ReadInt64();
            if (rawCount < 0 || rawCount > r.Remaining) throw new UnrealPackageException($"Texture2D: invalid CPU copy length {rawCount}");
            r.Skip(rawCount);
        }
        pd.FirstMipToSerialize = r.ReadInt32();
        pd.MipCount = r.ReadInt32();
        if (pd.MipCount < 0 || pd.MipCount > 64) throw new UnrealPackageException($"Texture2D: invalid MipCount {pd.MipCount}");
        for (var i = 0; i < pd.MipCount; i++)
        {
            var m = new TextureMipRecord { MipIndex = i };
            m.CookedFlag = r.ReadBool32();
            if (serializeMipData)
            {
                var bd = BulkDataReader.Read(r, ctx, $"{export.ObjectName.Display}.Mip{i}");
                m.BulkData = bd;
                result.BulkData.Add(bd);
            }
            m.SizeX = r.ReadInt32();
            m.SizeY = r.ReadInt32();
            m.SizeZ = r.ReadInt32();
            pd.Mips.Add(m);
        }
        if (ctx.Options.WuwaProfile)
        {
            // CUE4Parse's VirtualTextures custom-version branch reads one bool for the cooked texture.
            pd.IsVirtual = r.ReadBool32();
            if (pd.IsVirtual)
                pd.Error = "Virtual texture payload is not decoded by this UE4.26 parser";
        }
        return pd;
    }

    public static void DecodeAndValidate(Texture2DRecord tex, ExportParseResult result, PackageParseContext ctx, string? outputDirectory)
    {
        if (tex.PlatformData.Count == 0) { tex.DecodeStatus = "NoPlatformData"; return; }
        var pd = tex.PlatformData[0];
        if (pd.Mips.Count == 0) { tex.DecodeStatus = "NoMips"; return; }
        var mip = pd.Mips[0];
        var bulk = mip.BulkData;
        if (bulk?.Data is null || bulk.Data.Length == 0) { tex.DecodeStatus = "NoMipData"; return; }
        if (!string.Equals(tex.PixelFormat, "PF_ASTC_6x6", StringComparison.OrdinalIgnoreCase))
        {
            tex.DecodeStatus = "UnsupportedPixelFormat";
            tex.DecodeError = $"pixel format {tex.PixelFormat} is not decoded (supported: PF_ASTC_6x6)";
            return;
        }
        int width = pd.SizeX, height = pd.SizeY;
        var blocksX = (width + 5) / 6; var blocksY = (height + 5) / 6;
        var expected = checked(blocksX * blocksY * 16);
        if (bulk.Data.Length != expected)
        {
            tex.DecodeStatus = "Failed";
            tex.DecodeError = $"ASTC_6x6 data length {bulk.Data.Length} != expected {blocksX}x{blocksY}x16={expected}";
            return;
        }
        try
        {
            byte[] rgba;
            var ret = AstcDecoder.DecodeASTC<ColorRGBA<byte>, byte>(bulk.Data, width, height, 6, 6, out rgba);
            if (ret < 0 || rgba.Length != checked(width * height * 4))
                throw new InvalidOperationException($"ASTC decoder returned {ret}, output bytes {rgba.Length}, expected {width * height * 4}");
            // CRT/Color type is R,G,B,A byte order in AssetRipper's ColorRGBA<byte>; make this explicit and hash it.
            tex.DecodedWidth = width; tex.DecodedHeight = height;
            tex.DecodedRgbaSha256 = Convert.ToHexString(SHA256.HashData(rgba)).ToLowerInvariant();
            var png = PngWriter.WriteRgba32(width, height, rgba);
            var validation = PngWriter.Validate(png);
            tex.PngValidationStatus = validation.Valid ? "Valid" : "Invalid";
            tex.PngValidationError = validation.Error;
            tex.DecodedPngSha256 = Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant();
            if (!validation.Valid || validation.Width != width || validation.Height != height)
            {
                tex.DecodeStatus = "Failed";
                tex.DecodeError = $"PNG validation failed: {validation.Error}; dims {validation.Width}x{validation.Height} vs {width}x{height}";
                return;
            }
            if (!string.IsNullOrEmpty(outputDirectory))
            {
                Directory.CreateDirectory(outputDirectory);
                var fileName = SafeFileName(result.ExportNameOrFallback()) + ".png";
                var path = Path.Combine(outputDirectory, fileName);
                File.WriteAllBytes(path, png);
                tex.DecodedImagePath = path;
            }
            tex.DecodeStatus = "Decoded";
            tex.DecodeError = null;
        }
        catch (Exception e)
        {
            tex.DecodeStatus = "Failed";
            tex.DecodeError = e.Message;
        }
    }

    private static string SafeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return string.IsNullOrEmpty(name) ? "texture" : name;
    }
}

internal static class ExportParseResultExtensions
{
    public static string ExportNameOrFallback(this ExportParseResult r) => string.IsNullOrEmpty(r.ObjectName) ? $"export_{r.ExportIndex}" : r.ObjectName;
}
