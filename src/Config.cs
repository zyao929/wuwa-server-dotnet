using System.Text;
using System.Text.Json.Nodes;

namespace Wuwa;

public sealed class GameConfig
{
    private readonly string _root;
    private readonly object _gate = new();
    private readonly Dictionary<string, (string Dir, string File)> _index = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<JsonObject>> _rows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, JsonObject>> _byKey = new(StringComparer.Ordinal);

    // Tables whose name exists in several db_* directories: pin the canonical source.
    // (activitysign exists in both db_activity (21 rows) and db_SevenDaySign (27 rows);
    //  the server's activity-sign logic is written against db_activity.)
    private static readonly Dictionary<string, string> DirOverrides = new(StringComparer.Ordinal)
    {
        ["activitysign"] = "db_activity",
    };

    public GameConfig(string? root = null)
    {
        _root = root ?? Paths.TablesDir;
        BuildIndex();
    }

    private void BuildIndex()
    {
        if (!Directory.Exists(_root)) throw new DirectoryNotFoundException($"tables dir not found: {_root}");
        var files = new Dictionary<string, List<(string Dir, string File, int Pri)>>(StringComparer.Ordinal);
        foreach (var dir in Directory.GetDirectories(_root).OrderBy(d => d, StringComparer.Ordinal))
        {
            var dirName = Path.GetFileName(dir);
            foreach (var file in Directory.GetFiles(dir, "*.csv"))
            {
                var name = Path.GetFileName(file);
                var table = Path.GetFileNameWithoutExtension(name).ToLowerInvariant();
                var pri = dirName.StartsWith("lang_", StringComparison.Ordinal) ? 100 : 10;
                if (DirOverrides.TryGetValue(table, out var pinned) && dirName == pinned) pri = 0;
                if (!files.TryGetValue(table, out var list)) files[table] = list = new();
                list.Add((dirName, file, pri));
            }
        }
        foreach (var (table, list) in files)
        {
            var best = list.OrderBy(x => x.Pri).ThenBy(x => x.Dir, StringComparer.Ordinal).First();
            _index[table] = (best.Dir, best.File);
        }
    }

    public int TableCount => _index.Count;

    public string? SourceFile(string table) => _index.TryGetValue(table.ToLowerInvariant(), out var v) ? v.File : null;

    public List<JsonObject> Load(string table)
    {
        var key = table.ToLowerInvariant();
        lock (_gate)
        {
            if (_rows.TryGetValue(key, out var cached)) return cached;
            List<JsonObject> rows = new();
            if (_index.TryGetValue(key, out var src))
            {
                // Regression guard: never silently return an empty list for a table that exists but failed to read.
                var text = File.ReadAllText(src.File, Encoding.UTF8);
                rows = ParseCsv(text);
            }
            _rows[key] = rows;
            return rows;
        }
    }

    public int Count(string table) => Load(table).Count;

    public JsonObject? ById(string table, long id)
    {
        var key = table.ToLowerInvariant();
        lock (_gate)
        {
            if (!_byKey.TryGetValue(key, out var idx))
            {
                var rows = Load(key);
                idx = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
                foreach (var r in rows)
                {
                    var k = r.TryGetPropertyValue("__key__", out var kn) && kn != null ? J.Str(kn) : (r["Id"] is { } idn ? J.Str(idn) : "");
                    if (k.Length > 0 && !idx.ContainsKey(k)) idx[k] = r;
                }
                _byKey[key] = idx;
            }
            return idx.TryGetValue(id.ToString(), out var row) ? row : null;
        }
    }

    public JsonObject? ById(string table, string id) => ById(table, J.Long(id));
    public JsonObject? ById(string table, JsonNode? id) => ById(table, J.Long(id));

    /// <summary>RFC 4180 CSV parser: handles quoted fields, escaped quotes, embedded commas and newlines.</summary>
    public static List<JsonObject> ParseCsv(string text)
    {
        var result = new List<JsonObject>();
        if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
        var records = new List<List<string>>();
        var rec = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var anyField = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else field.Append(c);
                continue;
            }
            if (c == '"' && field.Length == 0) { inQuotes = true; anyField = true; continue; }
            if (c == ',')
            {
                rec.Add(field.ToString()); field.Clear(); anyField = true;
                continue;
            }
            if (c == '\r' || c == '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                if (anyField || field.Length > 0 || rec.Count > 0)
                {
                    rec.Add(field.ToString()); field.Clear();
                    records.Add(rec); rec = new List<string>(); anyField = false;
                }
                continue;
            }
            field.Append(c); anyField = true;
        }
        if (anyField || field.Length > 0 || rec.Count > 0)
        {
            rec.Add(field.ToString());
            records.Add(rec);
        }
        if (records.Count == 0) return result;
        var header = records[0];
        for (var ri = 1; ri < records.Count; ri++)
        {
            var parts = records[ri];
            if (parts.Count == 1 && parts[0].Length == 0) continue; // blank line
            var o = new JsonObject();
            for (var j = 0; j < header.Count; j++)
            {
                var v = j < parts.Count ? parts[j] : null;
                o[header[j]] = v is null || v.Length == 0 ? null : JsonValue.Create(v);
            }
            result.Add(o);
        }
        return result;
    }
}
