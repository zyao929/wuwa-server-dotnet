using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Wuwa;

public sealed class PbField
{
    public string Name = "";
    public int Id;
    public string Type = "";
    public bool Repeated;
    public bool Map;
    public string? KeyType;
    public string Kind = "scalar"; // scalar | message | enum
    public string? Ref;
    public bool IsMessage => Kind == "message";
    public bool IsEnum => Kind == "enum";
    public bool Packable => !Map && (IsEnum || Type is "int32" or "int64" or "uint32" or "uint64" or "sint32" or "sint64" or "bool"
        or "fixed32" or "sfixed32" or "float" or "fixed64" or "sfixed64" or "double");
}

public sealed class PbType
{
    public string FullName = "";
    public string Name = "";
    public List<PbField> Fields = new();
    public Dictionary<int, PbField> ById = new();
    public Dictionary<string, PbField> ByName = new(StringComparer.Ordinal);
}

public sealed class PbSchema
{
    public Dictionary<int, PbType> Messages = new();
    public Dictionary<string, PbType> Types = new(StringComparer.Ordinal);
    public Dictionary<string, Dictionary<string, int>> Enums = new();
    private readonly Dictionary<string, PbType> _byName = new(StringComparer.Ordinal);

    public static PbSchema Load(string schemaPath)
    {
        var s = new PbSchema();
        var root = J.ReadObjFile(schemaPath);
        if (root["enums"] is JsonObject eo)
        {
            foreach (var kv in eo)
            {
                var vals = new Dictionary<string, int>(StringComparer.Ordinal);
                if (kv.Value is JsonObject vo)
                    foreach (var v in vo) vals[v.Key] = J.Int(v.Value);
                s.Enums[kv.Key] = vals;
            }
        }
        if (root["types"] is JsonObject to)
        {
            foreach (var kv in to)
            {
                var t = new PbType { FullName = kv.Key };
                var o = kv.Value as JsonObject ?? new JsonObject();
                t.Name = J.Str(o["name"], kv.Key);
                if (o["fields"] is JsonArray fa)
                {
                    foreach (var fn in fa)
                    {
                        var fo = fn as JsonObject;
                        if (fo is null) continue;
                        var f = new PbField
                        {
                            Name = J.Str(fo["name"]),
                            Id = J.Int(fo["id"]),
                            Type = J.Str(fo["type"]),
                            Repeated = J.Str(fo["rule"]) == "repeated",
                            Map = J.Bool(fo["map"]),
                            KeyType = fo["keyType"] is null ? null : J.Str(fo["keyType"]),
                            Kind = J.Str(fo["kind"], "scalar"),
                            Ref = fo["ref"] is null ? null : J.Str(fo["ref"]),
                        };
                        if (f.Id == 0 || f.Name.Length == 0) continue;
                        t.Fields.Add(f);
                        t.ById[f.Id] = f;
                        t.ByName[f.Name] = f;
                    }
                }
                s.Types[kv.Key] = t;
                s._byName[t.Name] = t;
            }
        }
        if (root["messages"] is JsonObject mo)
        {
            foreach (var kv in mo)
            {
                if (!int.TryParse(kv.Key, out var id)) continue;
                var full = J.Str(kv.Value);
                if (s.Types.TryGetValue(full, out var t)) s.Messages[id] = t;
            }
        }
        return s;
    }

    public PbType? TypeOf(int msgId) => Messages.TryGetValue(msgId, out var t) ? t : null;

    private PbType? Resolve(PbField f)
    {
        if (f.IsMessage && f.Ref != null && Types.TryGetValue(f.Ref, out var t)) return t;
        if (f.Ref != null && _byName.TryGetValue(f.Ref, out var t2)) return t2;
        return Types.TryGetValue(f.Type, out var t3) ? t3 : null;
    }

    // ---------------- encoding ----------------

    public byte[] Encode(int msgId, JsonObject obj)
    {
        var t = TypeOf(msgId) ?? throw new PbException($"no proto type for MsgID {msgId}");
        return EncodeMessage(t, obj);
    }

    public byte[] EncodeRaw(PbType t, JsonObject obj) => EncodeMessage(t, obj);

    private byte[] EncodeMessage(PbType t, JsonObject obj)
    {
        using var ms = new MemoryStream(128);
        foreach (var f in t.Fields)
        {
            if (!obj.TryGetPropertyValue(f.Name, out var v) || v is null) continue;
            if (f.Map)
            {
                if (v is JsonObject mo)
                    foreach (var kv in mo) WriteMapEntry(ms, f, kv.Key, kv.Value);
                continue;
            }
            if (f.Repeated)
            {
                if (v is JsonArray arr)
                    foreach (var item in arr) if (item is not null) WriteField(ms, f, item);
                continue;
            }
            WriteField(ms, f, v);
        }
        return ms.ToArray();
    }

    private void WriteMapEntry(MemoryStream ms, PbField f, string key, JsonNode? val)
    {
        using var entry = new MemoryStream(32);
        var keyType = f.KeyType ?? "string";
        WriteRawScalarField(entry, 1, keyType, J.V(key));
        if (val is not null)
        {
            // value: message or scalar
            if (f.IsMessage && Resolve(f) is { } vt)
            {
                var sub = val as JsonObject;
                if (sub != null)
                {
                    var bytes = EncodeMessage(vt, sub);
                    WriteTag(entry, 2, 2);
                    WriteVarint(entry, (ulong)bytes.Length);
                    entry.Write(bytes, 0, bytes.Length);
                }
            }
            else if (f.IsEnum)
            {
                WriteRawScalarField(entry, 2, "int32", JsonValue.Create(Convert.ToInt64(EnumValue(f, val))));
            }
            else
            {
                WriteRawScalarField(entry, 2, f.Type, val);
            }
        }
        var eb = entry.ToArray();
        WriteTag(ms, f.Id, 2);
        WriteVarint(ms, (ulong)eb.Length);
        ms.Write(eb, 0, eb.Length);
    }

    private void WriteField(MemoryStream ms, PbField f, JsonNode v)
    {
        if (f.IsMessage)
        {
            var t = Resolve(f);
            if (t is null || v is not JsonObject o) return;
            var bytes = EncodeMessage(t, o);
            WriteTag(ms, f.Id, 2);
            WriteVarint(ms, (ulong)bytes.Length);
            ms.Write(bytes, 0, bytes.Length);
            return;
        }
        if (f.IsEnum)
        {
            WriteTag(ms, f.Id, 0);
            WriteVarint(ms, (ulong)EnumValue(f, v));
            return;
        }
        WriteRawScalarField(ms, f.Id, f.Type, v);
    }

    private long EnumValue(PbField f, JsonNode v)
    {
        if (v is JsonValue jv && jv.TryGetValue<string>(out var s))
        {
            if (f.Ref != null && Enums.TryGetValue(f.Ref, out var map) && map.TryGetValue(s, out var n)) return n;
            if (long.TryParse(s, out var p)) return p;
            return 0;
        }
        return J.Long(v);
    }

    private void WriteRawScalarField(MemoryStream ms, int fieldId, string type, JsonNode v)
    {
        switch (type)
        {
            case "int32":
            case "int64":
            {
                var n = J.Long(v);
                WriteTag(ms, fieldId, 0);
                if (n < 0) WriteVarint(ms, unchecked((ulong)n)); else WriteVarint(ms, (ulong)n);
                break;
            }
            case "uint32":
            case "uint64":
            {
                var n = J.Long(v);
                WriteTag(ms, fieldId, 0);
                WriteVarint(ms, unchecked((ulong)n));
                break;
            }
            case "sint32":
            {
                var n = (int)J.Long(v);
                WriteTag(ms, fieldId, 0);
                WriteVarint(ms, (ulong)((n << 1) ^ (n >> 31)) & 0xFFFFFFFFUL);
                break;
            }
            case "sint64":
            {
                var n = J.Long(v);
                WriteTag(ms, fieldId, 0);
                WriteVarint(ms, unchecked((ulong)((n << 1) ^ (n >> 63))));
                break;
            }
            case "bool":
            {
                WriteTag(ms, fieldId, 0);
                WriteVarint(ms, J.Bool(v) ? 1UL : 0UL);
                break;
            }
            case "fixed32":
            {
                WriteTag(ms, fieldId, 5);
                Span<byte> b = stackalloc byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(b, unchecked((uint)J.Long(v)));
                ms.Write(b);
                break;
            }
            case "sfixed32":
            {
                WriteTag(ms, fieldId, 5);
                Span<byte> b = stackalloc byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(b, unchecked((int)J.Long(v)));
                ms.Write(b);
                break;
            }
            case "float":
            {
                WriteTag(ms, fieldId, 5);
                Span<byte> b = stackalloc byte[4];
                BinaryPrimitives.WriteSingleLittleEndian(b, (float)J.Num(v));
                ms.Write(b);
                break;
            }
            case "fixed64":
            {
                WriteTag(ms, fieldId, 1);
                Span<byte> b = stackalloc byte[8];
                BinaryPrimitives.WriteUInt64LittleEndian(b, unchecked((ulong)J.Long(v)));
                ms.Write(b);
                break;
            }
            case "sfixed64":
            {
                WriteTag(ms, fieldId, 1);
                Span<byte> b = stackalloc byte[8];
                BinaryPrimitives.WriteInt64LittleEndian(b, J.Long(v));
                ms.Write(b);
                break;
            }
            case "double":
            {
                WriteTag(ms, fieldId, 1);
                Span<byte> b = stackalloc byte[8];
                BinaryPrimitives.WriteDoubleLittleEndian(b, J.Num(v));
                ms.Write(b);
                break;
            }
            case "string":
            {
                var bytes = Encoding.UTF8.GetBytes(J.Str(v));
                WriteTag(ms, fieldId, 2);
                WriteVarint(ms, (ulong)bytes.Length);
                ms.Write(bytes, 0, bytes.Length);
                break;
            }
            case "bytes":
            {
                var bytes = BytesFromNode(v);
                WriteTag(ms, fieldId, 2);
                WriteVarint(ms, (ulong)bytes.Length);
                ms.Write(bytes, 0, bytes.Length);
                break;
            }
            default:
                // Unresolved enum-like types are encoded as varint.
                {
                    var n = J.Long(v);
                    WriteTag(ms, fieldId, 0);
                    WriteVarint(ms, unchecked((ulong)n));
                    break;
                }
        }
    }

    public static byte[] BytesFromNode(JsonNode? v)
    {
        if (v is null) return Array.Empty<byte>();
        if (v is JsonArray arr)
        {
            var list = new List<byte>();
            foreach (var x in arr) list.Add((byte)J.Int(x));
            return list.ToArray();
        }
        var s = J.Str(v);
        if (s.Length == 0) return Array.Empty<byte>();
        try { return Convert.FromBase64String(s); } catch { return Encoding.UTF8.GetBytes(s); }
    }

    private static void WriteTag(Stream s, int fieldId, int wire) => WriteVarint(s, (ulong)((fieldId << 3) | wire));

    private static void WriteVarint(Stream s, ulong v)
    {
        while (v >= 0x80)
        {
            s.WriteByte((byte)(v | 0x80));
            v >>= 7;
        }
        s.WriteByte((byte)v);
    }

    // ---------------- decoding ----------------

    public JsonObject Decode(int msgId, byte[] data, bool defaults = true)
    {
        var t = TypeOf(msgId) ?? throw new PbException($"no proto type for MsgID {msgId}");
        return DecodeMessage(t, data, defaults);
    }

    private JsonObject DecodeMessage(PbType t, ReadOnlySpan<byte> data, bool defaults)
    {
        var obj = new JsonObject();
        if (defaults)
        {
            foreach (var f in t.Fields)
            {
                if (f.Map) obj[f.Name] = new JsonObject();
                else if (f.Repeated) obj[f.Name] = new JsonArray();
                else if (f.IsMessage) obj[f.Name] = null;
                else if (f.IsEnum) obj[f.Name] = 0;
                else
                {
                    switch (f.Type)
                    {
                        case "string": obj[f.Name] = ""; break;
                        case "bytes": obj[f.Name] = ""; break;
                        case "bool": obj[f.Name] = false; break;
                        case "float":
                        case "double": obj[f.Name] = 0.0; break;
                        default: obj[f.Name] = 0L; break;
                    }
                }
            }
        }
        var pos = 0;
        var depth = 0;
        ParseFields(t, data, ref pos, obj, depth);
        return obj;
    }

    private void ParseFields(PbType t, ReadOnlySpan<byte> data, ref int pos, JsonObject obj, int depth)
    {
        if (depth > 64) throw new PbException("message nesting too deep");
        while (pos < data.Length)
        {
            var tag = ReadVarint(data, ref pos);
            if (tag == 0) break;
            var fieldId = (int)(tag >> 3);
            var wire = (int)(tag & 7);
            if (fieldId <= 0) throw new PbException("invalid field id");
            if (!t.ById.TryGetValue(fieldId, out var f))
            {
                Skip(data, ref pos, wire);
                continue;
            }
            if (f.Map)
            {
                var len = checked((int)ReadVarint(data, ref pos));
                if (pos + len > data.Length) throw new PbException("truncated map");
                var slice = data.Slice(pos, len);
                pos += len;
                var mp = obj[f.Name] as JsonObject ?? new JsonObject();
                obj[f.Name] = mp;
                ParseMapEntry(f, slice, mp);
                continue;
            }
            if (f.Repeated && wire == 2 && f.Packable)
            {
                var len = checked((int)ReadVarint(data, ref pos));
                if (pos + len > data.Length) throw new PbException("truncated packed");
                var end = pos + len;
                var arr = obj[f.Name] as JsonArray ?? new JsonArray();
                obj[f.Name] = arr;
                while (pos < end) arr.Add(ReadScalarValue(f, data, ref pos, end));
                if (pos != end) throw new PbException("packed field overran");
                continue;
            }
            if (f.IsMessage)
            {
                if (wire != 2) { Skip(data, ref pos, wire); continue; }
                var len = checked((int)ReadVarint(data, ref pos));
                if (pos + len > data.Length) throw new PbException("truncated message");
                var subType = Resolve(f) ?? throw new PbException($"unresolved message type {f.Type}");
                var sub = DecodeMessage(subType, data.Slice(pos, len), true);
                pos += len;
                if (f.Repeated)
                {
                    var arr = obj[f.Name] as JsonArray ?? new JsonArray();
                    obj[f.Name] = arr;
                    arr.Add(sub);
                }
                else obj[f.Name] = sub;
                continue;
            }
            // string / bytes / scalar
            if (f.Repeated)
            {
                var arr = obj[f.Name] as JsonArray ?? new JsonArray();
                obj[f.Name] = arr;
                arr.Add(ReadScalarValue(f, data, ref pos, data.Length));
            }
            else obj[f.Name] = ReadScalarValue(f, data, ref pos, data.Length);
        }
    }

    private void ParseMapEntry(PbField f, ReadOnlySpan<byte> entry, JsonObject mp)
    {
        var pos = 0;
        JsonNode? key = null;
        JsonNode? val = null;
        var keyType = f.KeyType ?? "string";
        while (pos < entry.Length)
        {
            var tag = ReadVarint(entry, ref pos);
            var fid = (int)(tag >> 3);
            var wire = (int)(tag & 7);
            if (fid == 1)
            {
                key = ReadRawScalar(keyType, entry, ref pos, entry.Length);
            }
            else if (fid == 2)
            {
                if (f.IsMessage && Resolve(f) is { } vt)
                {
                    var len = checked((int)ReadVarint(entry, ref pos));
                    if (pos + len > entry.Length) throw new PbException("truncated map value");
                    val = DecodeMessage(vt, entry.Slice(pos, len), true);
                    pos += len;
                }
                else if (f.IsEnum)
                {
                    val = (long)EnumValueFromField(f, ReadRawScalar("int32", entry, ref pos, entry.Length));
                }
                else
                {
                    val = ReadRawScalar(f.Type, entry, ref pos, entry.Length);
                }
            }
            else Skip(entry, ref pos, wire);
        }
        var ks = key is null ? "" : J.Str(key);
        mp[ks] = val ?? (f.IsMessage ? null : (f.Type == "string" ? "" : JsonValue.Create(0L)));
    }

    private static long EnumValueFromField(PbField f, JsonNode n) => J.Long(n);

    private JsonNode ReadScalarValue(PbField f, ReadOnlySpan<byte> data, ref int pos, int end)
    {
        if (f.IsEnum)
        {
            var n = (long)ReadVarint(data, ref pos);
            // Return enum number (handlers use numeric codes).
            return JsonValue.Create(unchecked((int)n))!;
        }
        return ReadRawScalar(f.Type, data, ref pos, end);
    }

    private JsonNode ReadRawScalar(string type, ReadOnlySpan<byte> data, ref int pos, int end)
    {
        switch (type)
        {
            case "string":
            {
                var len = checked((int)ReadVarint(data, ref pos));
                if (pos + len > end) throw new PbException("truncated string");
                var s = Encoding.UTF8.GetString(data.Slice(pos, len));
                pos += len;
                return JsonValue.Create(s)!;
            }
            case "bytes":
            {
                var len = checked((int)ReadVarint(data, ref pos));
                if (pos + len > end) throw new PbException("truncated bytes");
                var b64 = Convert.ToBase64String(data.Slice(pos, len));
                pos += len;
                return JsonValue.Create(b64)!;
            }
            case "bool":
            {
                var n = ReadVarint(data, ref pos);
                return JsonValue.Create(n != 0)!;
            }
            case "int32":
            {
                var n = ReadVarint(data, ref pos);
                return JsonValue.Create(unchecked((int)(uint)n))!;
            }
            case "uint32":
            {
                var n = ReadVarint(data, ref pos);
                return JsonValue.Create((uint)n)!;
            }
            case "int64":
            {
                var n = ReadVarint(data, ref pos);
                return JsonValue.Create(unchecked((long)n))!;
            }
            case "uint64":
            {
                var n = ReadVarint(data, ref pos);
                return JsonValue.Create(n)!;
            }
            case "sint32":
            {
                var n = (uint)ReadVarint(data, ref pos);
                var v = (int)((n >> 1) ^ (uint)-(int)(n & 1));
                return JsonValue.Create(v)!;
            }
            case "sint64":
            {
                var n = ReadVarint(data, ref pos);
                var v = unchecked((long)((n >> 1) ^ (ulong)-(long)(n & 1)));
                return JsonValue.Create(v)!;
            }
            case "fixed32":
            case "sfixed32":
            case "float":
            {
                if (pos + 4 > end) throw new PbException("truncated 32-bit field");
                var span = data.Slice(pos, 4);
                pos += 4;
                if (type == "fixed32") return JsonValue.Create(BinaryPrimitives.ReadUInt32LittleEndian(span))!;
                if (type == "sfixed32") return JsonValue.Create(BinaryPrimitives.ReadInt32LittleEndian(span))!;
                return JsonValue.Create((double)BinaryPrimitives.ReadSingleLittleEndian(span))!;
            }
            case "fixed64":
            case "sfixed64":
            case "double":
            {
                if (pos + 8 > end) throw new PbException("truncated 64-bit field");
                var span = data.Slice(pos, 8);
                pos += 8;
                if (type == "fixed64") return JsonValue.Create(BinaryPrimitives.ReadUInt64LittleEndian(span))!;
                if (type == "sfixed64") return JsonValue.Create(BinaryPrimitives.ReadInt64LittleEndian(span))!;
                return JsonValue.Create(BinaryPrimitives.ReadDoubleLittleEndian(span))!;
            }
            default:
            {
                // unknown/enum-like type: varint
                var n = ReadVarint(data, ref pos);
                return JsonValue.Create(unchecked((int)(uint)n))!;
            }
        }
    }

    private static ulong ReadVarint(ReadOnlySpan<byte> data, ref int pos)
    {
        ulong result = 0;
        var shift = 0;
        for (var i = 0; i < 10; i++)
        {
            if (pos >= data.Length) throw new PbException("truncated varint");
            var b = data[pos++];
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return result;
            shift += 7;
        }
        throw new PbException("varint too long");
    }

    private static void Skip(ReadOnlySpan<byte> data, ref int pos, int wire)
    {
        switch (wire)
        {
            case 0: ReadVarint(data, ref pos); break;
            case 1: if (pos + 8 > data.Length) throw new PbException("truncated"); pos += 8; break;
            case 2:
            {
                var len = checked((int)ReadVarint(data, ref pos));
                if (pos + len > data.Length) throw new PbException("truncated");
                pos += len;
                break;
            }
            case 5: if (pos + 4 > data.Length) throw new PbException("truncated"); pos += 4; break;
            default: throw new PbException($"unsupported wire type {wire}");
        }
    }
}

public sealed class PbException : Exception
{
    public PbException(string msg) : base(msg) { }
}
