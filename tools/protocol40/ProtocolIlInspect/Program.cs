// ProtocolIlInspect — Zero-dependency PE/CLI metadata + IL protobuf inspector (Task R4-00B)
// Executor: Antigravity
//
// Reads a .NET protobuf assembly (e.g., Aki.Protocol.dll) purely via System.Reflection.Metadata
// without loading or executing the assembly, recovering:
//   - All enums (top-level, subnamespace, nested +Types+ENUMS, and *OneofCase helpers)
//   - All protobuf message classes, *FieldNumber constants, CLR field types, and Has* (optional) properties
//   - IL-level protobuf serialization evidence from WriteTo / InternalWriteTo / .cctor
//     (WriteRawTag/WriteTag + Write* calls + FieldCodec.For* tags) to distinguish:
//       int32 vs sint32 vs sfixed32, int64 vs sint64 vs sfixed64,
//       uint32 vs fixed32, uint64 vs fixed64, and packed vs unpacked repeated scalars.
// Any field whose IL evidence cannot be unambiguously proven is explicitly marked `clr_only_unresolved`.

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: ProtocolIlInspect <path-to-Aki.Protocol.dll> <output-json-path>");
    return 2;
}

var dllPath = Path.GetFullPath(args[0]);
var outPath = Path.GetFullPath(args[1]);
if (!File.Exists(dllPath))
{
    Console.Error.WriteLine($"Input DLL not found: {dllPath}");
    return 1;
}

var rawBytes = File.ReadAllBytes(dllPath);
var dllSha256 = Convert.ToHexString(SHA256.HashData(rawBytes)).ToLowerInvariant();

using var ms = new MemoryStream(rawBytes, writable: false);
using var pe = new PEReader(ms);
if (!pe.HasMetadata)
{
    Console.Error.WriteLine($"File has no .NET CLI metadata: {dllPath}");
    return 1;
}

var md = pe.GetMetadataReader();
var asmDef = md.GetAssemblyDefinition();
var asmName = md.GetString(asmDef.Name);
var asmVersion = asmDef.Version.ToString();

var sigProvider = new SimpleTypeProvider();

// Build full-name map for all TypeDefinitions (nested types use '+' separator matching CLR FullName)
var typeFullName = new Dictionary<TypeDefinitionHandle, string>();
var typeNamespace = new Dictionary<TypeDefinitionHandle, string>();

string GetTypeDefFullName(TypeDefinitionHandle handle)
{
    if (typeFullName.TryGetValue(handle, out var cached)) return cached;
    var td = md.GetTypeDefinition(handle);
    var name = md.GetString(td.Name);
    var ns = md.GetString(td.Namespace);
    string full;
    if (td.IsNested)
    {
        var enc = td.GetDeclaringType();
        full = GetTypeDefFullName(enc) + "+" + name;
        typeNamespace[handle] = typeNamespace[enc];
    }
    else
    {
        full = string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
        typeNamespace[handle] = ns;
    }
    typeFullName[handle] = full;
    return full;
}

foreach (var th in md.TypeDefinitions) GetTypeDefFullName(th);

string GetBaseTypeName(EntityHandle baseHandle)
{
    if (baseHandle.IsNil) return "";
    return baseHandle.Kind switch
    {
        HandleKind.TypeReference => FormatTypeRef(md.GetTypeReference((TypeReferenceHandle)baseHandle)),
        HandleKind.TypeDefinition => GetTypeDefFullName((TypeDefinitionHandle)baseHandle),
        _ => baseHandle.Kind.ToString(),
    };
}

string FormatTypeRef(TypeReference tr)
{
    var name = md.GetString(tr.Name);
    var ns = md.GetString(tr.Namespace);
    if (tr.ResolutionScope.Kind == HandleKind.TypeReference)
        return FormatTypeRef(md.GetTypeReference((TypeReferenceHandle)tr.ResolutionScope)) + "+" + name;
    return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
}

object? ReadConstantValue(ConstantHandle ch)
{
    if (ch.IsNil) return null;
    var c = md.GetConstant(ch);
    var br = md.GetBlobReader(c.Value);
    return c.TypeCode switch
    {
        ConstantTypeCode.SByte => (long)br.ReadSByte(),
        ConstantTypeCode.Byte => (long)br.ReadByte(),
        ConstantTypeCode.Int16 => (long)br.ReadInt16(),
        ConstantTypeCode.UInt16 => (long)br.ReadUInt16(),
        ConstantTypeCode.Int32 => (long)br.ReadInt32(),
        ConstantTypeCode.UInt32 => (long)br.ReadUInt32(),
        ConstantTypeCode.Int64 => br.ReadInt64(),
        ConstantTypeCode.UInt64 => (long)br.ReadUInt64(),
        ConstantTypeCode.String => br.ReadUTF16(br.Length),
        _ => null,
    };
}

// Resolve a call target token (MethodDef / MemberRef / MethodSpec) to "DeclaringType::MethodName"
string ResolveMethodToken(int token)
{
    var handle = MetadataTokens.EntityHandle(token);
    if (handle.IsNil) return "";
    if (handle.Kind == HandleKind.MethodSpecification)
    {
        var spec = md.GetMethodSpecification((MethodSpecificationHandle)handle);
        handle = spec.Method;
    }
    if (handle.Kind == HandleKind.MemberReference)
    {
        var mr = md.GetMemberReference((MemberReferenceHandle)handle);
        var mname = md.GetString(mr.Name);
        var parent = mr.Parent.Kind switch
        {
            HandleKind.TypeReference => FormatTypeRef(md.GetTypeReference((TypeReferenceHandle)mr.Parent)),
            HandleKind.TypeDefinition => GetTypeDefFullName((TypeDefinitionHandle)mr.Parent),
            HandleKind.TypeSpecification => md.GetTypeSpecification((TypeSpecificationHandle)mr.Parent).DecodeSignature(sigProvider, null),
            _ => "",
        };
        return $"{parent}::{mname}";
    }
    if (handle.Kind == HandleKind.MethodDefinition)
    {
        var mdef = md.GetMethodDefinition((MethodDefinitionHandle)handle);
        var parent = GetTypeDefFullName(mdef.GetDeclaringType());
        return $"{parent}::{md.GetString(mdef.Name)}";
    }
    return "";
}

// Minimal deterministic IL scanner: tracks small int32/uint32 constants pushed immediately before
// WriteRawTag / WriteTag / Write* / FieldCodec.For* calls inside a method body.
List<IlCallEvent> ScanMethodIl(MethodDefinition mdef)
{
    var events = new List<IlCallEvent>();
    if (mdef.RelativeVirtualAddress == 0) return events;
    MethodBodyBlock body;
    try { body = pe.GetMethodBody(mdef.RelativeVirtualAddress); }
    catch { return events; }

    var il = body.GetILBytes();
    if (il == null || il.Length == 0) return events;

    var intWindow = new List<int>();
    int i = 0;
    while (i < il.Length)
    {
        byte op = il[i++];
        if (op == 0xFE)
        {
            if (i >= il.Length) break;
            byte op2 = il[i++];
            int operandSize = op2 switch
            {
                0x00 or 0x01 or 0x02 or 0x03 or 0x04 or 0x05 or 0x0F or 0x11 or 0x14 or 0x15 or 0x17 or 0x18 => 0,
                0x12 => 1,
                0x09 or 0x0A or 0x0B or 0x0C or 0x0D or 0x0E => 2,
                0x06 or 0x07 or 0x13 or 0x16 or 0x1C => 4,
                _ => 0,
            };
            i += operandSize;
            continue;
        }

        // ldc.i4.* pushes
        if (op >= 0x15 && op <= 0x1E)
        {
            int val = op == 0x15 ? -1 : (op - 0x16);
            intWindow.Add(val);
            if (intWindow.Count > 6) intWindow.RemoveAt(0);
            continue;
        }
        if (op == 0x1F) // ldc.i4.s
        {
            if (i >= il.Length) break;
            intWindow.Add((sbyte)il[i++]);
            if (intWindow.Count > 6) intWindow.RemoveAt(0);
            continue;
        }
        if (op == 0x20) // ldc.i4
        {
            if (i + 4 > il.Length) break;
            int val = BitConverter.ToInt32(il, i);
            i += 4;
            intWindow.Add(val);
            if (intWindow.Count > 6) intWindow.RemoveAt(0);
            continue;
        }

        // call (0x28), callvirt (0x6F), newobj (0x73)
        if (op == 0x28 || op == 0x6F || op == 0x73)
        {
            if (i + 4 > il.Length) break;
            int token = BitConverter.ToInt32(il, i);
            i += 4;
            var target = ResolveMethodToken(token);
            if (target.Contains("WriteRawTag", StringComparison.Ordinal)
                || target.Contains("WriteTag", StringComparison.Ordinal)
                || target.Contains("::Write", StringComparison.Ordinal)
                || target.Contains("FieldCodec::For", StringComparison.Ordinal)
                || target.Contains("MapField", StringComparison.Ordinal))
            {
                events.Add(new IlCallEvent(target, intWindow.ToArray()));
                intWindow.Clear();
            }
            continue;
        }

        // Advance past operand for all other standard 1-byte CIL opcodes
        if (op == 0x45) // switch
        {
            if (i + 4 > il.Length) break;
            int count = BitConverter.ToInt32(il, i);
            i += 4 + Math.Max(0, count) * 4;
            intWindow.Clear();
            continue;
        }

        int skip = op switch
        {
            0x0E or 0x0F or 0x10 or 0x11 or 0x12 or 0x13 or 0x2B or 0x2C or 0x2D or 0x2E or 0x2F
                or 0x30 or 0x31 or 0x32 or 0x33 or 0x34 or 0x35 or 0x36 or 0x37 or 0xDE => 1,
            0x22 or 0x27 or 0x29 or 0x38 or 0x39 or 0x3A or 0x3B or 0x3C or 0x3D or 0x3E or 0x3F
                or 0x40 or 0x41 or 0x42 or 0x43 or 0x44 or 0x70 or 0x71 or 0x72 or 0x74 or 0x75
                or 0x79 or 0x7B or 0x7C or 0x7D or 0x7E or 0x7F or 0x80 or 0x81 or 0x8C or 0x8D
                or 0x8F or 0xA3 or 0xA4 or 0xA5 or 0xC2 or 0xC6 or 0xD0 or 0xDD => 4,
            0x21 or 0x23 => 8,
            _ => 0,
        };
        i += skip;
        // Clear intWindow on all branches, returns, throws, leaves, and static-field stores so prior statements do not bleed into tags.
        if ((op >= 0x2A && op <= 0x45) || op == 0x7A || op == 0x80 || op == 0xDD || op == 0xDE)
            intWindow.Clear();
    }
    return events;
}

static (int fieldNum, int wireType)? DecodeRawTagBytes(int[] rawBytes)
{
    if (rawBytes.Length == 0) return null;
    // Walk backwards from the final byte (which must have high bit 0) while preceding bytes have continuation bit 0x80 set.
    int end = rawBytes.Length - 1;
    if (rawBytes[end] < 0 || rawBytes[end] > 127) return null;
    int start = end;
    while (start > 0 && (end - start) < 4 && rawBytes[start - 1] >= 128 && rawBytes[start - 1] <= 255)
        start--;
    ulong tag = 0;
    int shift = 0;
    for (int j = start; j <= end; j++)
    {
        tag |= (ulong)(rawBytes[j] & 0x7F) << shift;
        shift += 7;
    }
    int fnum = (int)(tag >> 3);
    int wt = (int)(tag & 7);
    return fnum > 0 ? (fnum, wt) : null;
}

static string? WriteMethodToProtoType(string target)
{
    int idx = target.LastIndexOf("::", StringComparison.Ordinal);
    var m = idx >= 0 ? target[(idx + 2)..] : target;
    return m switch
    {
        "WriteInt32" or "ForInt32" => "int32",
        "WriteSInt32" or "ForSInt32" => "sint32",
        "WriteFixed32" or "ForFixed32" => "fixed32",
        "WriteSFixed32" or "ForSFixed32" => "sfixed32",
        "WriteUInt32" or "ForUInt32" => "uint32",
        "WriteInt64" or "ForInt64" => "int64",
        "WriteSInt64" or "ForSInt64" => "sint64",
        "WriteFixed64" or "ForFixed64" => "fixed64",
        "WriteSFixed64" or "ForSFixed64" => "sfixed64",
        "WriteUInt64" or "ForUInt64" => "uint64",
        "WriteFloat" or "ForFloat" => "float",
        "WriteDouble" or "ForDouble" => "double",
        "WriteBool" or "ForBool" => "bool",
        "WriteString" or "ForString" => "string",
        "WriteBytes" or "ForBytes" => "bytes",
        "WriteEnum" or "ForEnum" => "enum",
        "WriteMessage" or "ForMessage" => "message",
        _ => null,
    };
}

var enumNameSet = new HashSet<string>(StringComparer.Ordinal);
foreach (var th in md.TypeDefinitions)
{
    var td = md.GetTypeDefinition(th);
    if (GetBaseTypeName(td.BaseType) == "System.Enum")
        enumNameSet.Add(GetTypeDefFullName(th));
}

var outTypes = new List<object>();
int msgCount = 0, enumCount = 0, nestedRealEnumCount = 0, oneofEnumCount = 0, fieldCount = 0, ilConfirmedFields = 0;

foreach (var th in md.TypeDefinitions.OrderBy(GetTypeDefFullName, StringComparer.Ordinal))
{
    var td = md.GetTypeDefinition(th);
    var fullName = GetTypeDefFullName(th);
    var baseName = GetBaseTypeName(td.BaseType);

    if (baseName == "System.Enum")
    {
        var vals = new List<object>();
        foreach (var fh in td.GetFields())
        {
            var fd = md.GetFieldDefinition(fh);
            if ((fd.Attributes & FieldAttributes.Literal) == 0) continue;
            var v = ReadConstantValue(fd.GetDefaultValue());
            vals.Add(new { name = md.GetString(fd.Name), value = v is long lv ? lv : 0L });
        }
        bool isNested = fullName.Contains('+');
        bool isOneofCase = isNested && fullName.EndsWith("OneofCase", StringComparison.Ordinal);
        bool isNestedRealEnum = isNested && !isOneofCase;
        enumCount++;
        if (isOneofCase) oneofEnumCount++;
        if (isNestedRealEnum) nestedRealEnumCount++;

        outTypes.Add(new
        {
            kind = "enum",
            full_name = fullName,
            namespace_name = typeNamespace[th],
            is_nested = isNested,
            is_oneof_case = isOneofCase,
            is_nested_real_enum = isNestedRealEnum,
            enum_values = vals,
        });
        continue;
    }

    if ((td.Attributes & TypeAttributes.Interface) != 0) continue;
    if (td.GetGenericParameters().Count > 0) continue;

    // Collect static *FieldNumber constants and properties
    var fieldNumbers = new Dictionary<string, int>(StringComparer.Ordinal);
    foreach (var fh in td.GetFields())
    {
        var fd = md.GetFieldDefinition(fh);
        var fname = md.GetString(fd.Name);
        if ((fd.Attributes & FieldAttributes.Static) != 0 && fname.EndsWith("FieldNumber", StringComparison.Ordinal))
        {
            var cv = ReadConstantValue(fd.GetDefaultValue());
            if (cv is long lv) fieldNumbers[fname[..^"FieldNumber".Length]] = (int)lv;
        }
    }

    bool hasDescriptorProp = false;
    var hasProps = new HashSet<string>(StringComparer.Ordinal);
    var propList = new List<(string Name, string TypeSig)>();
    foreach (var ph in td.GetProperties())
    {
        var pd = md.GetPropertyDefinition(ph);
        var pname = md.GetString(pd.Name);
        var psig = pd.DecodeSignature(sigProvider, null);
        if (pname == "Descriptor" && psig.ReturnType.Contains("MessageDescriptor", StringComparison.Ordinal))
            hasDescriptorProp = true;
        if (pname.StartsWith("Has", StringComparison.Ordinal) && psig.ReturnType == "System.Boolean")
            hasProps.Add(pname[3..]);
        propList.Add((pname, psig.ReturnType));
    }
    if (!hasDescriptorProp) continue;

    // Scan WriteTo / *InternalWriteTo / .cctor IL for wire-type, map key/val codec & packed evidence
    var ilEvidenceByTag = new Dictionary<int, List<IlFieldEvidence>>();
    var mapCodecByTag = new Dictionary<int, (string? KeyType, string? ValType, int RawTag)>();
    foreach (var mh in td.GetMethods())
    {
        var mdef = md.GetMethodDefinition(mh);
        var mname = md.GetString(mdef.Name);
        if (mname != "WriteTo" && mname != ".cctor" && !mname.EndsWith("InternalWriteTo", StringComparison.Ordinal))
            continue;

        var evs = ScanMethodIl(mdef);
        (int fieldNum, int wireType)? pendingTag = null;
        var recentCodecs = new List<(string ProtoType, int RawTag)>();
        foreach (var ev in evs)
        {
            if (ev.Target.Contains("WriteRawTag", StringComparison.Ordinal))
            {
                pendingTag = DecodeRawTagBytes(ev.IntArgs);
                continue;
            }
            if (ev.Target.Contains("WriteTag", StringComparison.Ordinal) && ev.IntArgs.Length >= 2)
            {
                pendingTag = (ev.IntArgs[^2], ev.IntArgs[^1]);
                continue;
            }
            if (ev.Target.Contains("FieldCodec::For", StringComparison.Ordinal) && ev.IntArgs.Length >= 1)
            {
                int rawTag = ev.IntArgs[0];
                int fnum = (int)((uint)rawTag >> 3);
                int wt = rawTag & 7;
                var ptype = WriteMethodToProtoType(ev.Target);
                if (ptype != null)
                {
                    recentCodecs.Add((ptype, rawTag));
                    if (recentCodecs.Count > 4) recentCodecs.RemoveAt(0);
                    // Only attach directly as a repeated FieldCodec if this is NOT a map entry key/val tag (fnum 1 or 2 inside .cctor right before MapField.Codec)
                    if (fnum > 0)
                    {
                        if (!ilEvidenceByTag.TryGetValue(fnum, out var list))
                            ilEvidenceByTag[fnum] = list = new List<IlFieldEvidence>();
                        bool? isPacked = ptype is ("string" or "bytes" or "message") ? null : (wt == 2);
                        list.Add(new IlFieldEvidence(mname, ev.Target, fnum, wt, ptype, isPacked));
                    }
                }
                pendingTag = null;
                continue;
            }
            if (ev.Target.Contains("MapField", StringComparison.Ordinal) && ev.Target.EndsWith("::.ctor", StringComparison.Ordinal) && ev.IntArgs.Length >= 1 && recentCodecs.Count >= 2)
            {
                // MapField<K,V>.Codec(FieldCodec<K> keyCodec, FieldCodec<V> valueCodec, uint tag)
                int mapRawTag = ev.IntArgs[^1];
                int mapFieldNum = (int)((uint)mapRawTag >> 3);
                var kc = recentCodecs[^2];
                var vc = recentCodecs[^1];
                if (mapFieldNum > 0)
                {
                    mapCodecByTag[mapFieldNum] = (kc.ProtoType, vc.ProtoType, mapRawTag);
                    // Remove the key/val tag=1/tag=2 entries that belonged to this MapField.Codec
                    if (ilEvidenceByTag.TryGetValue(1, out var l1) && l1.Count > 0 && l1[^1].Method == ".cctor") l1.RemoveAt(l1.Count - 1);
                    if (ilEvidenceByTag.TryGetValue(2, out var l2) && l2.Count > 0 && l2[^1].Method == ".cctor") l2.RemoveAt(l2.Count - 1);
                }
                recentCodecs.Clear();
                pendingTag = null;
                continue;
            }
            var wtype = WriteMethodToProtoType(ev.Target);
            if (wtype != null && pendingTag is { } pt)
            {
                if (!ilEvidenceByTag.TryGetValue(pt.fieldNum, out var list))
                    ilEvidenceByTag[pt.fieldNum] = list = new List<IlFieldEvidence>();
                list.Add(new IlFieldEvidence(mname, ev.Target, pt.fieldNum, pt.wireType, wtype, null));
                pendingTag = null;
            }
        }
    }

    var fields = new List<object>();
    foreach (var (pname, psig) in propList)
    {
        if (!fieldNumbers.TryGetValue(pname, out int fnum)) continue;
        bool repeated = false, map = false;
        string? keyClr = null;
        string valClr = psig;
        if (psig.StartsWith("Google.Protobuf.Collections.RepeatedField`1<", StringComparison.Ordinal) && psig.EndsWith('>'))
        {
            repeated = true;
            valClr = psig["Google.Protobuf.Collections.RepeatedField`1<".Length..^1];
        }
        else if (psig.StartsWith("Google.Protobuf.Collections.MapField`2<", StringComparison.Ordinal) && psig.EndsWith('>'))
        {
            map = true;
            var inner = psig["Google.Protobuf.Collections.MapField`2<".Length..^1];
            int comma = inner.IndexOf(',');
            if (comma > 0)
            {
                keyClr = inner[..comma].Trim();
                valClr = inner[(comma + 1)..].Trim();
            }
        }

        bool isOptional = hasProps.Contains(pname);
        string? ilProtoType = null;
        string? ilMapKeyType = null;
        bool? ilPacked = null;
        string wireStatus = "clr_only_unresolved";
        List<IlFieldEvidence>? evList = null;

        if (map && mapCodecByTag.TryGetValue(fnum, out var mc))
        {
            ilMapKeyType = mc.KeyType;
            ilProtoType = mc.ValType;
            wireStatus = (mc.KeyType != null && mc.ValType != null) ? "il_confirmed" : "clr_only_unresolved";
            if (wireStatus == "il_confirmed") ilConfirmedFields++;
            evList = new List<IlFieldEvidence>
            {
                new IlFieldEvidence(".cctor", "MapField.Codec", fnum, mc.RawTag & 7, $"map<{mc.KeyType},{mc.ValType}>", null)
            };
        }
        else if (ilEvidenceByTag.TryGetValue(fnum, out evList) && evList.Count > 0)
        {
            var distinctTypes = evList.Select(e => e.ProtoType).Distinct().ToList();
            if (distinctTypes.Count == 1)
            {
                ilProtoType = distinctTypes[0];
                wireStatus = "il_confirmed";
                ilConfirmedFields++;
            }
            else
            {
                wireStatus = "il_conflicting";
            }
            var packedFlags = evList.Where(e => e.IsPacked.HasValue).Select(e => e.IsPacked!.Value).Distinct().ToList();
            if (packedFlags.Count == 1) ilPacked = packedFlags[0];
        }

        fields.Add(new
        {
            name = pname,
            number = fnum,
            repeated,
            map,
            optional_has_property = isOptional,
            key_clr_type = keyClr,
            value_clr_type = valClr,
            value_is_enum = enumNameSet.Contains(valClr),
            il_map_key_type = ilMapKeyType,
            il_proto_type = ilProtoType,
            il_packed = ilPacked,
            wire_evidence_status = wireStatus,
            il_evidence = evList?.Select(e => new { e.Method, e.Target, e.FieldNumber, e.WireType, e.ProtoType, e.IsPacked }).ToList(),
        });
        fieldCount++;
    }

    fields = fields.OrderBy(f => ((dynamic)f).number).ToList();
    msgCount++;
    outTypes.Add(new
    {
        kind = "message",
        full_name = fullName,
        namespace_name = typeNamespace[th],
        clr_name = fullName,
        fields,
    });
}

Directory.CreateDirectory(Path.GetDirectoryName(outPath) ?? ".");
var result = new
{
    schema = "wuwa_protocol_il_inspect.v1",
    executor = "Antigravity",
    tool = "ProtocolIlInspect/1.0.0",
    assembly = $"{asmName}, Version={asmVersion}",
    sha256 = dllSha256,
    size_bytes = rawBytes.Length,
    type_count = md.TypeDefinitions.Count,
    message_count = msgCount,
    enum_count = enumCount,
    nested_real_enum_count = nestedRealEnumCount,
    oneof_case_enum_count = oneofEnumCount,
    field_count = fieldCount,
    il_confirmed_field_count = ilConfirmedFields,
    types = outTypes,
};

File.WriteAllText(outPath, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }) + "\n");
Console.WriteLine($"[ProtocolIlInspect] assembly={asmName} v={asmVersion} sha256={dllSha256}");
Console.WriteLine($"[ProtocolIlInspect] messages={msgCount} enums={enumCount} (nested_real={nestedRealEnumCount}, oneof={oneofEnumCount}) fields={fieldCount} il_confirmed={ilConfirmedFields}");
return 0;

record IlCallEvent(string Target, int[] IntArgs);
record IlFieldEvidence(string Method, string Target, int FieldNumber, int WireType, string ProtoType, bool? IsPacked);

sealed class SimpleTypeProvider : ISignatureTypeProvider<string, object?>
{
    public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode switch
    {
        PrimitiveTypeCode.Boolean => "System.Boolean",
        PrimitiveTypeCode.Byte => "System.Byte",
        PrimitiveTypeCode.SByte => "System.SByte",
        PrimitiveTypeCode.Int16 => "System.Int16",
        PrimitiveTypeCode.UInt16 => "System.UInt16",
        PrimitiveTypeCode.Int32 => "System.Int32",
        PrimitiveTypeCode.UInt32 => "System.UInt32",
        PrimitiveTypeCode.Int64 => "System.Int64",
        PrimitiveTypeCode.UInt64 => "System.UInt64",
        PrimitiveTypeCode.Single => "System.Single",
        PrimitiveTypeCode.Double => "System.Double",
        PrimitiveTypeCode.String => "System.String",
        PrimitiveTypeCode.Object => "System.Object",
        PrimitiveTypeCode.Void => "System.Void",
        _ => typeCode.ToString(),
    };

    public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
    {
        var td = reader.GetTypeDefinition(handle);
        var name = reader.GetString(td.Name);
        var ns = reader.GetString(td.Namespace);
        if (td.IsNested)
            return GetTypeFromDefinition(reader, td.GetDeclaringType(), 0) + "+" + name;
        return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
    }

    public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
    {
        var tr = reader.GetTypeReference(handle);
        var name = reader.GetString(tr.Name);
        var ns = reader.GetString(tr.Namespace);
        if (tr.ResolutionScope.Kind == HandleKind.TypeReference)
            return GetTypeFromReference(reader, (TypeReferenceHandle)tr.ResolutionScope, 0) + "+" + name;
        return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
    }

    public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
        reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

    public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) =>
        $"{genericType}<{string.Join(",", typeArguments)}>";

    public string GetSZArrayType(string elementType) => elementType + "[]";
    public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[]";
    public string GetByReferenceType(string elementType) => elementType + "&";
    public string GetPointerType(string elementType) => elementType + "*";
    public string GetPinnedType(string elementType) => elementType;
    public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
    public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
    public string GetGenericMethodParameter(object? genericContext, int index) => $"!!{index}";
    public string GetGenericTypeParameter(object? genericContext, int index) => $"!{index}";
}
