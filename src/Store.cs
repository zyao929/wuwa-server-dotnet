using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Wuwa;

public enum PlayerCreateOutcome
{
    Created,
    NameTaken,
    AccountExists,
    InitializationFailed,
    IdPersistFailed,
    SaveFailed,
}

public enum PlayerMutateOutcome
{
    Committed,
    NotFound,
    Rejected,
    SaveFailed,
}

public sealed class PlayerStore
{
    private readonly string _dir;
    private readonly object _gate = new();
    private readonly Dictionary<long, JsonObject> _byId = new();
    private readonly Dictionary<string, long> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<long>> _byAccount = new(StringComparer.Ordinal);
    private long _nextId;

    public PlayerStore(string? dir = null)
    {
        _dir = dir ?? Paths.PlayersDir;
        Directory.CreateDirectory(_dir);
        LoadAll();
    }

    private string FileOf(long id) => Path.Combine(_dir, $"{id}.json");

    private void CleanupTempFiles()
    {
        try
        {
            foreach (var tmp in Directory.GetFiles(_dir, "*.json.*.tmp"))
            {
                try { File.Delete(tmp); } catch { }
            }
            var nextTmp = Path.Combine(_dir, "next_id.txt.tmp");
            if (File.Exists(nextTmp))
            {
                try { File.Delete(nextTmp); } catch { }
            }
        }
        catch (Exception e) { Log.Warn($"[store] temp cleanup failed: {e.Message}"); }
    }

    private void LoadAll()
    {
        CleanupTempFiles();
        long maxId = 100000000;
        foreach (var file in Directory.GetFiles(_dir, "*.json"))
        {
            JsonObject? p;
            try { p = JsonNode.Parse(File.ReadAllText(file)) as JsonObject; }
            catch { continue; }
            if (p is null) continue;
            var id = J.Long(p["playerId"]);
            if (id <= 0 && long.TryParse(Path.GetFileNameWithoutExtension(file), out var fid)) id = fid;
            if (id <= 0) continue;
            if (id > maxId) maxId = id;
            _byId[id] = p;
            var name = J.Str(p["name"]);
            if (name.Length > 0) _byName[name] = id;
            var acc = J.Str(p["accountId"]);
            if (acc.Length > 0)
            {
                if (!_byAccount.TryGetValue(acc, out var list)) _byAccount[acc] = list = new();
                if (!list.Contains(id)) list.Add(id);
            }
        }
        var nextFile = Path.Combine(_dir, "next_id.txt");
        long persisted = 0;
        if (File.Exists(nextFile) && long.TryParse(File.ReadAllText(nextFile).Trim(), out var pn)) persisted = pn;
        _nextId = Math.Max(maxId + 1, Math.Max(persisted, 100000001));
        Log.Info($"[store] loaded {_byId.Count} players, nextId={_nextId}");
    }

    private bool TryPersistNextId(long value)
    {
        var nextFile = Path.Combine(_dir, "next_id.txt");
        var tmp = nextFile + ".tmp";
        try
        {
            if (NextIdFault?.Invoke(value) == true) throw new IOException("injected next_id persist failure");
            File.WriteAllText(tmp, value.ToString());
            File.Move(tmp, nextFile, true);
            return true;
        }
        catch (Exception e)
        {
            Log.Warn($"persist next_id failed: {e.Message}");
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            return false;
        }
    }

    private void PersistNextId()
    {
        if (!TryPersistNextId(_nextId)) throw new IOException("persist next_id failed");
    }

    public static JsonObject NewPlayer(long id, string accountId, string name, int sex)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return new JsonObject
        {
            ["playerId"] = id,
            ["accountId"] = accountId,
            ["name"] = name,
            ["sex"] = sex,
            ["level"] = 1,
            ["exp"] = 0,
            ["worldLevel"] = 1,
            ["createdAt"] = now,
            ["lastLoginAt"] = 0,
            ["sceneId"] = 8,
            ["pos"] = new JsonObject { ["x"] = 0, ["y"] = 0, ["z"] = 0 },
            ["rot"] = 0,
            ["currency"] = new JsonObject { ["1"] = 0, ["2"] = 0 },
            ["items"] = new JsonObject(),
            ["roles"] = new JsonObject(),
            ["weapons"] = new JsonObject(),
            ["phantoms"] = new JsonArray(),
            ["gacha"] = new JsonObject
            {
                ["pity5"] = 0, ["pity4"] = 0, ["guaranteed"] = false, ["total"] = 0,
                ["history"] = new JsonArray(), ["byPool"] = new JsonObject(),
            },
            ["quests"] = new JsonObject(),
            ["activities"] = new JsonObject(),
        };
    }

    public bool NameExists(string name)
    {
        lock (_gate) return _byName.ContainsKey(name);
    }

    public long? GetIdByName(string name)
    {
        lock (_gate) return _byName.TryGetValue(name, out var id) ? id : null;
    }

    public long? FindByAccount(string accountId) => FindByAccount(accountId, null);
    public long? FindByAccount(string accountId, string? preferredName)
    {
        if (string.IsNullOrEmpty(accountId)) return null;
        lock (_gate)
        {
            if (!_byAccount.TryGetValue(accountId, out var list) || list.Count == 0) return null;
            if (preferredName != null && _byName.TryGetValue(preferredName, out var nid) && list.Contains(nid)) return nid;
            return list.OrderBy(x => x).First();
        }
    }

    public List<JsonObject> ListByAccount(string accountId)
    {
        lock (_gate)
        {
            if (!_byAccount.TryGetValue(accountId, out var list)) return new();
            var outList = new List<JsonObject>();
            foreach (var id in list.OrderBy(x => x))
            {
                var p = GetUnlocked(id);
                if (p != null) outList.Add(p);
            }
            return outList;
        }
    }

    public JsonObject? Get(long id)
    {
        lock (_gate) return GetUnlocked(id);
    }

    private JsonObject? GetUnlocked(long id)
    {
        if (id <= 0) return null;
        if (_byId.TryGetValue(id, out var cached)) return cached;
        var f = FileOf(id);
        if (!File.Exists(f)) return null;
        try
        {
            var p = JsonNode.Parse(File.ReadAllText(f)) as JsonObject;
            if (p is null) return null;
            _byId[id] = p;
            var name = J.Str(p["name"]);
            if (name.Length > 0) _byName[name] = id;
            var acc = J.Str(p["accountId"]);
            if (acc.Length > 0)
            {
                if (!_byAccount.TryGetValue(acc, out var list)) _byAccount[acc] = list = new();
                if (!list.Contains(id)) list.Add(id);
            }
            return p;
        }
        catch (Exception e)
        {
            Log.Warn($"read save {id} failed: {e.Message}");
            return null;
        }
    }

    public JsonObject? GetByName(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        lock (_gate)
        {
            if (!_byName.TryGetValue(name, out var id)) return null;
            return GetUnlocked(id);
        }
    }

    /// <summary>Create a player. Never overwrites an existing save slot. Returns null if the name is taken.</summary>
    public JsonObject? Create(string accountId, string name, int sex)
    {
        lock (_gate)
        {
            if (_byName.ContainsKey(name)) return null;
            long id;
            do { id = _nextId++; } while (File.Exists(FileOf(id)) || _byId.ContainsKey(id));
            var p = NewPlayer(id, accountId, name, sex);
            PublishUnlocked(p);
            PersistNextId();
            Save(p);
            return p;
        }
    }

    /// <summary>
    /// Atomically create a complete player: initialize first, persist the player file, then publish indexes.
    /// The next_id allocation is persisted before the player write; a failed player save may therefore leave
    /// an unused ID gap, which is safe because allocation never goes backwards or reuses an existing save.
    /// </summary>
    public PlayerCreateOutcome TryCreateInitialized(string accountId, string name, int sex, bool uniqueAccount,
        Action<JsonObject> initialize, out JsonObject? player)
    {
        player = null;
        lock (_gate)
        {
            if (_byName.ContainsKey(name)) return PlayerCreateOutcome.NameTaken;
            if (uniqueAccount && !string.IsNullOrEmpty(accountId)
                && _byAccount.TryGetValue(accountId, out var accountIds) && accountIds.Count > 0)
                return PlayerCreateOutcome.AccountExists;

            long id = _nextId;
            while (File.Exists(FileOf(id)) || _byId.ContainsKey(id)) id++;
            var p = NewPlayer(id, accountId, name, sex);
            try
            {
                initialize(p);
            }
            catch (Exception e)
            {
                Log.Warn($"[store] initialize player {id} failed: {e.Message}");
                return PlayerCreateOutcome.InitializationFailed;
            }

            var previousNextId = _nextId;
            _nextId = id + 1;
            if (!TryPersistNextId(_nextId))
            {
                _nextId = previousNextId;
                return PlayerCreateOutcome.IdPersistFailed;
            }
            if (!Save(p))
            {
                // Keep the persisted next_id reservation: the gap is safe across restart.
                return PlayerCreateOutcome.SaveFailed;
            }
            PublishUnlocked(p);
            player = p;
            return PlayerCreateOutcome.Created;
        }
    }

    private void PublishUnlocked(JsonObject p)
    {
        var id = J.Long(p["playerId"]);
        if (id <= 0) return;
        _byId[id] = p;
        var name = J.Str(p["name"]);
        if (name.Length > 0) _byName[name] = id;
        var acc = J.Str(p["accountId"]);
        if (acc.Length > 0)
        {
            if (!_byAccount.TryGetValue(acc, out var list)) _byAccount[acc] = list = new();
            if (!list.Contains(id)) list.Add(id);
        }
    }

    /// <summary>Test-only hook: return true to throw inside the real Save failure path before file I/O.</summary>
    internal Func<JsonObject, bool>? SaveFault { get; set; }

    /// <summary>Test-only hook: return true to throw after the temp file is written, before the atomic move.</summary>
    internal Func<JsonObject, bool>? SaveCommitFault { get; set; }

    /// <summary>Test-only hook: return true to fail the next_id metadata persistence.</summary>
    internal Func<long, bool>? NextIdFault { get; set; }

    public bool Save(JsonObject p)
    {
        lock (_gate) return SaveUnlocked(p);
    }

    private bool SaveUnlocked(JsonObject p)
    {
        var id = J.Long(p["playerId"]);
        if (id <= 0) return false;
        var path = FileOf(id);
        var tmp = path + "." + Environment.ProcessId + "." + Environment.CurrentManagedThreadId + ".tmp";
        try
        {
            if (SaveFault?.Invoke(p) == true) throw new IOException("injected PlayerStore.Save failure");
            File.WriteAllText(tmp, J.ToJson(p, true));
            if (SaveCommitFault?.Invoke(p) == true) throw new IOException("injected PlayerStore.Save commit failure");
            File.Move(tmp, path, true);
            return true;
        }
        catch (Exception e)
        {
            Log.Warn($"save {id} failed: {e.Message}");
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            return false;
        }
    }

    /// <summary>
    /// Atomically validate, mutate, persist, and publish a player update under _gate.
    /// Mutations run on a deep clone; live in-memory state is updated in-place ONLY after Save succeeds.
    /// </summary>
    public PlayerMutateOutcome TryUpdatePlayer<TResult>(long playerId, Func<JsonObject, (bool Commit, TResult Result)> mutate, out TResult? result)
    {
        result = default;
        lock (_gate)
        {
            var live = GetUnlocked(playerId);
            if (live is null) return PlayerMutateOutcome.NotFound;

            var working = (JsonObject)live.DeepClone();
            var (commit, res) = mutate(working);
            result = res;
            if (!commit) return PlayerMutateOutcome.Rejected;

            if (!SaveUnlocked(working)) return PlayerMutateOutcome.SaveFailed;

            foreach (var key in live.Select(kv => kv.Key).ToList())
                if (!working.ContainsKey(key)) live.Remove(key);
            foreach (var (key, val) in working)
                live[key] = val?.DeepClone();

            return PlayerMutateOutcome.Committed;
        }
    }

    public void RegisterName(JsonObject p)
    {
        lock (_gate)
        {
            var name = J.Str(p["name"]);
            var id = J.Long(p["playerId"]);
            if (name.Length > 0 && id > 0) _byName[name] = id;
        }
    }

    public IReadOnlyCollection<long> AllIds { get { lock (_gate) return _byId.Keys.ToList(); } }
}

public sealed class TokenRec
{
    public string UserId = "";
    public string Name = "";
    public string Ip = "";
    public long At;
}

public sealed class TokenStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, TokenRec> _map = new(StringComparer.Ordinal);
    public long TtlMs { get; }
    public int MaxEntries { get; }
    private long _issued, _resolved, _expired, _evicted;

    public TokenStore(long? ttl = null, int? max = null)
    {
        TtlMs = ttl ?? (long.TryParse(Environment.GetEnvironmentVariable("WUWA_TOKEN_TTL_MS"), out var t) && t > 0 ? t : 12 * 3600 * 1000L);
        MaxEntries = max ?? (int.TryParse(Environment.GetEnvironmentVariable("WUWA_TOKEN_MAX"), out var m) && m > 0 ? m : 5000);
    }

    public string Issue(string userId, string name = "", string ip = "")
    {
        var token = $"p{userId}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant()}";
        lock (_gate)
        {
            _map[token] = new TokenRec { UserId = userId, Name = name, Ip = ip, At = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
            _issued++;
            if (_map.Count > MaxEntries)
            {
                var oldest = _map.OrderBy(kv => kv.Value.At).Take(_map.Count - MaxEntries).Select(kv => kv.Key).ToList();
                foreach (var k in oldest) { _map.Remove(k); _evicted++; }
            }
        }
        return token;
    }

    public TokenRec? Resolve(string? token)
    {
        if (string.IsNullOrEmpty(token)) return null;
        lock (_gate)
        {
            if (!_map.TryGetValue(token, out var rec)) return null;
            if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - rec.At > TtlMs)
            {
                _map.Remove(token);
                _expired++;
                return null;
            }
            _resolved++;
            return rec;
        }
    }

    public JsonObject Snapshot()
    {
        lock (_gate)
        {
            return new JsonObject
            {
                ["size"] = _map.Count, ["ttlMs"] = TtlMs, ["issued"] = _issued,
                ["resolved"] = _resolved, ["expired"] = _expired, ["evicted"] = _evicted,
            };
        }
    }
}
