using System.Buffers.Binary;
using System.Text;

namespace Wuwa.Unreal.Tests;

public static partial class SyntheticPackageBuilder
{
    public static SyntheticPackage BuildPropertyTypes()
    {
        var names = new List<(string Name, bool Utf16)>
        {
            ("None", false), ("Class", false), ("/Script/CoreUObject", false), ("TestObject", false),
            ("IntProperty", false), ("FloatProperty", false), ("BoolProperty", false), ("StrProperty", false),
            ("NameProperty", false), ("EnumProperty", false), ("ByteProperty", false), ("ObjectProperty", false),
            ("StructProperty", false), ("ArrayProperty", false), ("MapProperty", false), ("SetProperty", false),
            ("TextProperty", false), ("IntPoint", false), ("TextureAddress", false), ("TA_Clamp", false),
            ("IntValue", false), ("FloatValue", false), ("BoolValue", false), ("StrValue", false),
            ("NameValue", false), ("EnumValue", false), ("ByteValue", false), ("ObjValue", false),
            ("StructValue", false), ("ArrayValue", false), ("MapValue", false), ("SetValue", false), ("TextValue", false),
        };
        int ni(string s) => names.FindIndex(x => x.Name == s);
        using var d = new W();
        void FN(string n) { d.I32(ni(n)); d.I32(0); }
        void Tag(string name, string type, int size, int arrayIndex = 0)
        {
            FN(name); FN(type); d.I32(size); d.I32(arrayIndex);
        }
        // Build tagged properties; StrProperty size includes the int32 FString length and NUL terminator (6).
        Tag("IntValue", "IntProperty", 4); d.WriteByte(0); d.I32(1234);
        Tag("FloatValue", "FloatProperty", 4); d.WriteByte(0); d.I32(BitConverter.SingleToInt32Bits(1.5f));
        Tag("BoolValue", "BoolProperty", 0); d.WriteByte(1); d.WriteByte(0);
        Tag("StrValue", "StrProperty", 10); // int32 length + "hello\0"
        d.WriteByte(0); d.FString("hello");
        Tag("NameValue", "NameProperty", 8); d.WriteByte(0); FN("TestObject");
        Tag("EnumValue", "EnumProperty", 8); FN("TextureAddress"); d.WriteByte(0); FN("TA_Clamp");
        Tag("ByteValue", "ByteProperty", 8); FN("TextureAddress"); d.WriteByte(0); FN("TA_Clamp");
        Tag("ObjValue", "ObjectProperty", 4); d.WriteByte(0); d.I32(-1);
        Tag("StructValue", "StructProperty", 8); FN("IntPoint"); d.Write(new byte[16]); d.WriteByte(0); d.I32(7); d.I32(8);
        Tag("ArrayValue", "ArrayProperty", 12); FN("IntProperty"); d.WriteByte(0); d.I32(2); d.I32(10); d.I32(20);
        Tag("MapValue", "MapProperty", 16); FN("NameProperty"); FN("IntProperty"); d.WriteByte(0); d.I32(1); FN("TestObject"); d.I32(99);
        Tag("SetValue", "SetProperty", 12); FN("IntProperty"); d.WriteByte(0); d.I32(2); d.I32(5); d.I32(6);
        Tag("TextValue", "TextProperty", 4); d.WriteByte(0); d.I32(0);
        FN("None"); d.Bool32(false);
        return Build(names, ni("TestObject"), ni("TestObject"), d.ToArray());
    }
}
