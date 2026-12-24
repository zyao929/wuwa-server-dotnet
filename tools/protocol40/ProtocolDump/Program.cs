using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Google.Protobuf.Collections;

var asmDir = Path.GetFullPath(args[0]);
var outDir = Path.GetFullPath(args[1]);
Directory.CreateDirectory(outDir);
AssemblyLoadContext.Default.Resolving += (ctx, name) => {
    var p = Path.Combine(asmDir, name.Name + ".dll");
    return File.Exists(p) ? ctx.LoadFromAssemblyPath(p) : null;
};
var asm = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(asmDir, "Aki.Protocol.dll"));
var types = asm.GetTypes();
Console.WriteLine($"Assembly: {asm.FullName}; types={types.Length}");
var typeMap = new List<object>();
int msgCount = 0, fieldCount = 0;
foreach (var t in types.OrderBy(t => t.FullName)) {
    if (t.IsEnum) {
        var vals = new List<object>();
        foreach (var name in Enum.GetNames(t)) {
            var raw = Enum.Parse(t, name);
            var v = Convert.ToInt64(raw);
            vals.Add(new { name, value = v });
        }
        typeMap.Add(new { kind = "enum", full_name = t.FullName, enum_values = vals });
        continue;
    }
    if (!t.IsClass || t.IsGenericTypeDefinition) continue;
    var dp = t.GetProperty("Descriptor", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
    if (dp == null || dp.PropertyType != typeof(Google.Protobuf.Reflection.MessageDescriptor)) continue;
    var fields = new List<object>();
    foreach (var prop in t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)) {
        var nf = t.GetField(prop.Name + "FieldNumber", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        if (nf == null) continue;
        var num = Convert.ToInt32(nf.GetValue(null));
        var pt = prop.PropertyType;
        bool repeated = pt.IsGenericType && pt.GetGenericTypeDefinition() == typeof(RepeatedField<>);
        bool map = pt.IsGenericType && pt.GetGenericTypeDefinition() == typeof(MapField<,>);
        Type valType = pt;
        Type? keyType = null;
        if (repeated) valType = pt.GetGenericArguments()[0];
        if (map) { keyType = pt.GetGenericArguments()[0]; valType = pt.GetGenericArguments()[1]; }
        fields.Add(new {
            name = prop.Name, number = num, repeated, map,
            key_clr_type = keyType?.FullName, value_clr_type = valType.FullName,
            value_is_enum = valType.IsEnum, value_is_message = valType.IsClass && !valType.IsGenericTypeDefinition
        });
    }
    fields = fields.OrderBy(f => ((dynamic)f).number).ToList();
    fieldCount += fields.Count;
    msgCount++;
    typeMap.Add(new { kind = "message", full_name = t.FullName, namespace_name = t.Namespace, clr_name = t.FullName, fields });
}
var opts = new JsonSerializerOptions { WriteIndented = true };
File.WriteAllText(Path.Combine(outDir, "assembly_type_map.json"), JsonSerializer.Serialize(new {
    assembly = asm.FullName, sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(asmDir, "Aki.Protocol.dll")))).ToLowerInvariant(),
    type_count = types.Length, message_count = msgCount, enum_count = types.Count(t => t.IsEnum), field_count = fieldCount, types = typeMap
}, opts));
Console.WriteLine($"WROTE messages={msgCount} enums={types.Count(t => t.IsEnum)} fields={fieldCount}");
