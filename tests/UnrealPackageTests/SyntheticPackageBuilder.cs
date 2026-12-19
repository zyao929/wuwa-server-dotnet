using System.Buffers.Binary;
using System.Text;

namespace Wuwa.Unreal.Tests;

public sealed class SyntheticPackage
{
    public byte[] Uasset { get; init; } = Array.Empty<byte>();
    public byte[] Uexp { get; init; } = Array.Empty<byte>();
    public byte[]? Ubulk { get; init; }
}

public static partial class SyntheticPackageBuilder
{
    private sealed class W : MemoryStream
    {
        public void U32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); Write(b); }
        public void I32(int v) => U32(unchecked((uint)v));
        public void I64(long v) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteInt64LittleEndian(b, v); Write(b); }
        public void Bool32(bool v) => U32(v ? 1u : 0u);
        public void FString(string s) { var b = Encoding.UTF8.GetBytes(s); I32(b.Length + 1); Write(b); WriteByte(0); }
        public void FStringUtf16(string s) { var b = Encoding.Unicode.GetBytes(s); I32(-(s.Length + 1)); Write(b); WriteByte(0); WriteByte(0); }
        public void PatchI32(int pos, int v) { var old = Position; Position = pos; I32(v); Position = old; }
        public void PatchI64(int pos, long v) { var old = Position; Position = pos; I64(v); Position = old; }
    }

    public static SyntheticPackage BuildSimple(bool unknownType = false, bool utf16Name = false)
    {
        var names = new List<(string Name, bool Utf16)>
        {
            ("None", false), ("Class", false), ("/Script/CoreUObject", false), ("TestObject", false),
        };
        if (utf16Name) names.Add(("测试Name", true));
        names.Add((unknownType ? "UnknownTestType" : "IntProperty", false));
        names.Add(("TestValue", false));
        int nameIndex(string s) => names.FindIndex(x => x.Name == s);
        var objectNameIndex = nameIndex(utf16Name ? "测试Name" : "TestObject");

        using var data = new W();
        WriteFName(data, nameIndex("TestValue"));
        WriteFName(data, nameIndex(unknownType ? "UnknownTestType" : "IntProperty"));
        data.I32(4); data.I32(0); data.WriteByte(0);
        if (unknownType) data.Write(new byte[] { 1, 2, 3, 4 }); else data.I32(42);
        WriteFName(data, nameIndex("None"));
        data.Bool32(false); // UObject hasGuid
        return Build(names, nameIndex("TestObject"), objectNameIndex, data.ToArray());
    }

    public static SyntheticPackage BuildTexture2DExternalBulkMissing()
    {
        var names = new List<(string, bool)> { ("None", false), ("Class", false), ("/Script/CoreUObject", false), ("Texture2D", false), ("PF_ASTC_6x6", false), ("TestTexture", false) };
        int nameIndex(string s) => names.FindIndex(x => x.Item1 == s);
        using var data = new W();
        WriteFName(data, nameIndex("None")); data.Bool32(false);
        data.WriteByte(1); data.WriteByte(0); // UTexture strip flags
        data.WriteByte(1); data.WriteByte(0); // UTexture2D strip flags
        data.Bool32(true); // bCooked
        WriteFName(data, nameIndex("PF_ASTC_6x6"));
        var posBeforeOffset = (int)data.Position;
        data.I64(0);
        data.I32(6); data.I32(6); data.U32(1); data.FString("PF_ASTC_6x6");
        data.I32(0); data.I32(1);
        data.Bool32(true);
        data.U32(0x100); data.I32(16); data.U32(16); data.I64(0);
        data.I32(6); data.I32(6); data.I32(1);
        data.Bool32(false);
        var platformEnd = (int)data.Position;
        data.PatchI64(posBeforeOffset, platformEnd - posBeforeOffset);
        WriteFName(data, nameIndex("None"));
        // One import whose ObjectName is Texture2D; export class index -1 resolves to Texture2D.
        return Build(names, nameIndex("Texture2D"), nameIndex("TestTexture"), data.ToArray());
    }

    private static void WriteFName(W w, int index) { w.I32(index); w.I32(0); }

    private static SyntheticPackage Build(List<(string Name, bool Utf16)> names, int importObjectNameIndex, int exportObjectNameIndex, byte[] exportData)
    {
        using var uasset = new W();
        uasset.U32(0x9E2A83C1u); uasset.I32(-7); uasset.I32(0); uasset.I32(522); uasset.I32(0); uasset.I32(0);
        var totalHeaderPos = (int)uasset.Position; uasset.I32(0);
        uasset.FString("None"); uasset.U32(0x80000000u);
        var nameCountPos = (int)uasset.Position; uasset.I32(0); var nameOffsetPos = (int)uasset.Position; uasset.I32(0);
        uasset.I32(0); uasset.I32(0);
        var exportCountPos = (int)uasset.Position; uasset.I32(0); var exportOffsetPos = (int)uasset.Position; uasset.I32(0);
        var importCountPos = (int)uasset.Position; uasset.I32(0); var importOffsetPos = (int)uasset.Position; uasset.I32(0);
        uasset.I32(0); uasset.I32(0); uasset.I32(0); uasset.I32(0); uasset.I32(0);
        uasset.Write(new byte[16]);
        uasset.I32(1); uasset.I32(1); uasset.I32(names.Count);
        uasset.Write(new byte[10]); uasset.I32(0);
        uasset.Write(new byte[10]); uasset.I32(0);
        uasset.U32(0); uasset.I32(0);
        uasset.I32(0); uasset.I32(0);
        uasset.I32(0);
        uasset.I64(0);
        uasset.I32(0); uasset.I32(0);
        uasset.I32(0); uasset.I32(0);
        if (uasset.Position != 193) throw new InvalidOperationException($"synthetic summary length {uasset.Position} != 193");

        var nameOffset = (int)uasset.Position;
        foreach (var (n, utf16) in names)
        {
            if (utf16) uasset.FStringUtf16(n); else uasset.FString(n);
            uasset.U32(0);
        }
        var importOffset = (int)uasset.Position;
        uasset.I32(names.FindIndex(x => x.Name == "/Script/CoreUObject")); uasset.I32(0);
        uasset.I32(names.FindIndex(x => x.Name == "Class")); uasset.I32(0);
        uasset.I32(0);
        uasset.I32(importObjectNameIndex); uasset.I32(0);
        var exportOffset = (int)uasset.Position;
        uasset.I32(-1); uasset.I32(0); uasset.I32(0); uasset.I32(0);
        uasset.I32(exportObjectNameIndex); uasset.I32(0);
        uasset.U32(0x9);
        uasset.I64(exportData.Length);
        var serialOffsetPos = (int)uasset.Position; uasset.I64(0);
        uasset.Bool32(false); uasset.Bool32(false); uasset.Bool32(false);
        uasset.Write(new byte[16]); uasset.U32(0); uasset.Bool32(false); uasset.Bool32(true);
        uasset.I32(0); uasset.I32(0); uasset.I32(0); uasset.I32(0); uasset.I32(0);
        var totalHeader = (int)uasset.Position;
        uasset.PatchI32(totalHeaderPos, totalHeader);
        uasset.PatchI32(nameCountPos, names.Count); uasset.PatchI32(nameOffsetPos, nameOffset);
        uasset.PatchI32(importCountPos, 1); uasset.PatchI32(importOffsetPos, importOffset);
        uasset.PatchI32(exportCountPos, 1); uasset.PatchI32(exportOffsetPos, exportOffset);
        uasset.PatchI64(serialOffsetPos, totalHeader);
        return new SyntheticPackage { Uasset = uasset.ToArray(), Uexp = exportData, Ubulk = null };
    }

    public static string WriteToTemp(SyntheticPackage pkg, bool writeUexp = true)
    {
        var dir = Path.Combine(Path.GetTempPath(), "wuwa_ue_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var uasset = Path.Combine(dir, "TestAsset.uasset");
        File.WriteAllBytes(uasset, pkg.Uasset);
        if (writeUexp) File.WriteAllBytes(Path.ChangeExtension(uasset, ".uexp"), pkg.Uexp);
        if (pkg.Ubulk is not null) File.WriteAllBytes(Path.ChangeExtension(uasset, ".ubulk"), pkg.Ubulk);
        return uasset;
    }
}
