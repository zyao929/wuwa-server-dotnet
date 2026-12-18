using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Wuwa;

public static class J
{
    public static JsonObject Obj() => new();
    public static JsonArray Arr() => new();
    public static JsonObject? AsObj(JsonNode? n) => n as JsonObject;
    public static JsonArray? AsArr(JsonNode? n) => n as JsonArray;

    public static double Num(JsonNode? n, double def = 0)
    {
        if (n is null) return def;
        try
        {
            if (n is JsonValue v)
            {
                if (v.TryGetValue<double>(out var d)) return d;
                if (v.TryGetValue<long>(out var l)) return l;
                if (v.TryGetValue<int>(out var i)) return i;
                if (v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var pd)) return pd;
                if (v.TryGetValue<bool>(out var b)) return b ? 1 : 0;
            }
        }
        catch { }
        return def;
    }

    public static long Long(JsonNode? n, long def = 0) => (long)Math.Truncate(Num(n, def));
    public static int Int(JsonNode? n, int def = 0) => (int)Math.Truncate(Num(n, def));

    public static string Str(JsonNode? n, string def = "")
    {
        if (n is null) return def;
        try
        {
            if (n is JsonValue v)
            {
                if (v.TryGetValue<string>(out var s)) return s;
                if (v.TryGetValue<bool>(out var b)) return b ? "true" : "false";
                if (v.TryGetValue<double>(out var d)) return d.ToString(CultureInfo.InvariantCulture);
                if (v.TryGetValue<long>(out var l)) return l.ToString(CultureInfo.InvariantCulture);
            }
        }
        catch { }
        return def;
    }

    public static bool Bool(JsonNode? n, bool def = false)
    {
        if (n is null) return def;
        try
        {
            if (n is JsonValue v)
            {
                if (v.TryGetValue<bool>(out var b)) return b;
                if (v.TryGetValue<double>(out var d)) return d != 0;
                if (v.TryGetValue<string>(out var s)) return s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch { }
        return def;
    }

    public static JsonNode? V(string s) => JsonValue.Create(s);
    public static JsonNode? V(long l) => JsonValue.Create(l);
    public static JsonNode? V(int i) => JsonValue.Create(i);
    public static JsonNode? V(double d) => JsonValue.Create(d);
    public static JsonNode? V(bool b) => JsonValue.Create(b);

    public static JsonObject Clone(JsonObject o) => (JsonObject)o.DeepClone();

    public static JsonObject ToObj(JsonNode? n) => n as JsonObject ?? new JsonObject();

    /// <summary>Read a JSON object file into a mutable JsonNode (independent of JsonDocument lifetime).</summary>
    public static JsonNode? ReadFile(string path)
    {
        return JsonNode.Parse(File.ReadAllText(path));
    }

    public static JsonObject ReadObjFile(string path) => (JsonObject)(ReadFile(path) ?? new JsonObject());

    public static string ToJson(JsonNode? n, bool indented = false) =>
        n?.ToJsonString(new JsonSerializerOptions { WriteIndented = indented, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) ?? "null";
}

public static class Paths
{
    public static string Root { get; private set; } = ResolveRoot();
    public static string ProtocolDir => Path.Combine(Root, "ProtocolData");
    public static string TablesDir => Environment.GetEnvironmentVariable("WUWA_TABLES") ?? Path.Combine(Root, "Tables");
    public static string DataDir => Path.Combine(Root, "data");
    public static string PlayersDir => Environment.GetEnvironmentVariable("WUWA_PLAYERS_DIR") ?? Path.Combine(DataDir, "players");

    static string ResolveRoot()
    {
        var env = Environment.GetEnvironmentVariable("WUWA_ROOT");
        if (!string.IsNullOrEmpty(env) && Directory.Exists(Path.Combine(env, "data"))) return Path.GetFullPath(env);
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 10 && dir != null; i++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "ProtocolData")) && Directory.Exists(Path.Combine(dir.FullName, "data")))
                return dir.FullName;
        }
        var cwd = Directory.GetCurrentDirectory();
        if (Directory.Exists(Path.Combine(cwd, "ProtocolData"))) return cwd;
        return AppContext.BaseDirectory;
    }
}

public sealed class Log
{
    private static readonly object Gate = new();
    private static long _lastWarn;

    public static bool Verbose { get; } = Environment.GetEnvironmentVariable("WUWA_VERBOSE") == "1";

    static string Ts() => DateTime.Now.ToString("HH:mm:ss");

    public static void Info(string msg)
    {
        if (!Verbose && Environment.GetEnvironmentVariable("WUWA_QUIET") == "1") return;
        lock (Gate) Console.WriteLine($"{Ts()} {msg}");
    }

    public static void Warn(string msg)
    {
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastWarn) < 200) return;
        Interlocked.Exchange(ref _lastWarn, now);
        lock (Gate) Console.Error.WriteLine($"{Ts()} WARN {msg}");
    }

    public static void Error(string msg)
    {
        lock (Gate) Console.Error.WriteLine($"{Ts()} ERROR {msg}");
    }
}
