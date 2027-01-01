using System.Text.Json;

namespace InstanceSync.Core;

/// <summary>
/// Remembered sync state for one item (e.g. "schematics"). Works for files, server entries, option keys and worlds:
/// every entry is a key with a string value (a fingerprint or the value itself).
/// </summary>
public sealed class KeyedState
{
    /// <summary>The agreed value of every key after the last sync. null = deleted (tombstone).</summary>
    public Dictionary<string, string?> Base { get; set; } = new();
    /// <summary>What each instance had the last time we looked (instance id → key → value).</summary>
    public Dictionary<string, Dictionary<string, string>> Seen { get; set; } = new();
    /// <summary>Extra data for keys whose content is not a file (server list entries as base64 NBT).</summary>
    public Dictionary<string, string> Payload { get; set; } = new();
    /// <summary>Packs loaded from Modrinth in the version for one instance's Minecraft version (instance id → key of
    /// the loaded file → keys of the packs it stands for). They stay in that instance and go when those packs go.</summary>
    public Dictionary<string, Dictionary<string, List<string>>> Variants { get; set; } = new();
    /// <summary>Older pack versions a newer one replaced in an instance, by an update there or one InstanceSync passed
    /// on (instance id → key of the new file → keys of the old versions). They do not come back into that instance while
    /// it has the new file; when the new file is taken out, they count as taken out too.</summary>
    public Dictionary<string, Dictionary<string, List<string>>> Replaced { get; set; } = new();
    /// <summary>Pack updates still to pass on (instance id → key of its old version → key of the new version in another
    /// instance). Done at the next run that can (a running game keeps its packs open).</summary>
    public Dictionary<string, Dictionary<string, string>> Updates { get; set; } = new();
}

public sealed class SyncState
{
    public int Version { get; set; } = 1;
    public Dictionary<string, KeyedState> Items { get; set; } = new();
    /// <summary>Files that already got their one-time backup before the first change (instance id|file → time).</summary>
    public Dictionary<string, DateTime> BackedUp { get; set; } = new();
    /// <summary>Pack files InstanceSync took out of Modrinth instances whose database record is still to be removed
    /// (instance id → "resourcepacks/x.zip", lower case). Done as soon as the Modrinth App is closed.</summary>
    public Dictionary<string, List<string>> ModrinthGone { get; set; } = new();

    public KeyedState For(string key)
    {
        if (!Items.TryGetValue(key, out var s)) Items[key] = s = new KeyedState();
        return s;
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static SyncState Load(string file)
    {
        try
        {
            if (File.Exists(file)) return JsonSerializer.Deserialize<SyncState>(File.ReadAllText(file), Json) ?? new SyncState();
        }
        catch
        {
            try { File.Copy(file, file + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true); } catch { /* ignore */ }
        }
        return new SyncState();
    }

    public void Save(string file) => PathUtil.AtomicWriteText(file, JsonSerializer.Serialize(this, Json));

    public SyncState DeepClone() => JsonSerializer.Deserialize<SyncState>(JsonSerializer.Serialize(this, Json), Json)!;
}

/// <summary>One instance taking part in the sync of one item.</summary>
public sealed class Replica
{
    public required Instance Instance { get; init; }
    /// <summary>Current key → value, or null if the instance cannot be read right now.</summary>
    public Dictionary<string, string>? Current { get; init; }
    /// <summary>False while the game is running for items that the game would overwrite.</summary>
    public bool CanWrite { get; init; }
    /// <summary>Time used to pick the newest version of a key.</summary>
    public Func<string, DateTime>? TimeOf { get; init; }
    public string Id => Instance.Id;
    public override string ToString() => Instance.Name;
}

public enum OpType { Write, Delete }

public sealed class Op
{
    public required Replica Target { get; init; }
    public required OpType Type { get; init; }
    /// <summary>The target's own version differs from the agreed one: keep it in the trash before replacing it.</summary>
    public bool TrashOld { get; init; }
    public bool Ok { get; set; }
    /// <summary>Value the target really has after the operation, if it differs from the decision's value.</summary>
    public string? ResultValue { get; set; }
}

public sealed class Decision
{
    public required string Key { get; init; }
    public string? NewValue { get; set; }
    public Replica? Source { get; set; }
    public List<Op> Ops { get; } = [];
    public List<Replica> Losers { get; } = [];
}

public sealed class HeldDeletion
{
    public required string StateKey { get; init; }
    public required Instance Instance { get; init; }
    public required int Count { get; init; }
    public required int Total { get; init; }
    public required List<string> Keys { get; init; }
}

public sealed class ReconcileOptions
{
    /// <summary>Keys that disappear are not deleted elsewhere (used for options.txt).</summary>
    public bool IgnoreDeletions { get; init; }
    /// <summary>Compares the real content when two versions have different fingerprints.</summary>
    public Func<Replica, Replica, string, bool>? SameContent { get; init; }
    /// <summary>Lets a mass deletion through once the user confirmed it.</summary>
    public Func<Replica, bool>? AllowMassDelete { get; init; }
    public int MassDeleteMin { get; init; } = 5;
    /// <summary>Keys that are ignored by the mass deletion check (e.g. the server order).</summary>
    public Func<string, bool>? IsMetaKey { get; init; }
}

public sealed class DecideResult
{
    public List<Decision> Decisions { get; } = [];
    public List<HeldDeletion> Held { get; } = [];
    public HashSet<string> HeldKeys { get; } = new();
    public bool IsHeld(Replica r, string key) => HeldKeys.Contains(r.Id + "\n" + key);
}

/// <summary>
/// Three-way sync: compares what every instance has now with what it had last time and with the agreed state.
/// New and changed entries spread to all instances (newest wins), deleted entries are deleted everywhere.
/// </summary>
public static class Reconciler
{
    public static DecideResult Decide(string stateKey, KeyedState st, IReadOnlyList<Replica> replicas, ReconcileOptions opt)
    {
        var res = new DecideResult();
        var readable = replicas.Where(r => r.Current != null).ToList();
        bool IsMeta(string k) => opt.IsMetaKey?.Invoke(k) ?? false;

        // Safety valve: an instance suddenly lost most of its entries (folder deleted, launcher reset ...).
        if (!opt.IgnoreDeletions)
        {
            foreach (var r in readable)
            {
                if (!st.Seen.TryGetValue(r.Id, out var seen) || seen.Count == 0) continue;
                var gone = seen.Keys.Where(k => !IsMeta(k) && !r.Current!.ContainsKey(k)).ToList();
                var total = seen.Keys.Count(k => !IsMeta(k));
                if (gone.Count >= opt.MassDeleteMin && gone.Count * 2 >= total && !(opt.AllowMassDelete?.Invoke(r) ?? false))
                {
                    res.Held.Add(new HeldDeletion { StateKey = stateKey, Instance = r.Instance, Count = gone.Count, Total = total, Keys = gone });
                    foreach (var k in gone) res.HeldKeys.Add(r.Id + "\n" + k);
                }
            }
        }

        var keys = new HashSet<string>(st.Base.Keys, StringComparer.Ordinal);
        foreach (var r in readable)
        {
            keys.UnionWith(r.Current!.Keys);
            if (st.Seen.TryGetValue(r.Id, out var s)) keys.UnionWith(s.Keys);
        }

        foreach (var k in keys.OrderBy(x => x, StringComparer.Ordinal))
        {
            var hasBase = st.Base.TryGetValue(k, out var baseVal);
            var candidates = new List<Replica>();
            var deleters = new List<Replica>();

            foreach (var r in readable)
            {
                if (res.IsHeld(r, k)) continue;
                r.Current!.TryGetValue(k, out var cur);
                string? prev = null;
                var hadPrev = st.Seen.TryGetValue(r.Id, out var seen) && seen.TryGetValue(k, out prev);

                if (cur != null)
                {
                    if (hasBase && cur == baseVal) continue;               // agrees already
                    if (hasBase && hadPrev && cur == prev) continue;       // unchanged, just not updated yet
                    candidates.Add(r);                                     // new or changed here
                }
                else if (!opt.IgnoreDeletions && hadPrev && hasBase && baseVal != null && prev == baseVal)
                {
                    deleters.Add(r);                                       // had the agreed version and deleted it
                }
            }

            var d = new Decision { Key = k };
            if (candidates.Count > 0)
            {
                var winner = candidates
                    .OrderByDescending(r => r.TimeOf?.Invoke(k) ?? DateTime.MinValue)
                    .ThenBy(r => r.Id, StringComparer.Ordinal)
                    .First();
                d.NewValue = winner.Current![k];
                d.Source = winner;
                foreach (var c in candidates)
                {
                    if (c == winner) continue;
                    var cv = c.Current![k];
                    if (cv == d.NewValue) continue;
                    if (opt.SameContent != null && opt.SameContent(c, winner, k)) continue;
                    d.Losers.Add(c);
                }
            }
            else if (deleters.Count > 0)
            {
                d.NewValue = null;
            }
            else if (hasBase)
            {
                d.NewValue = baseVal;
                if (baseVal != null)
                    d.Source = readable.FirstOrDefault(r => !res.IsHeld(r, k) && r.Current!.TryGetValue(k, out var v) && v == baseVal);
            }
            else
            {
                continue; // nobody has it and it was never synced
            }

            foreach (var t in replicas)
            {
                if (t.Current == null || !t.CanWrite || res.IsHeld(t, k)) continue;
                t.Current.TryGetValue(k, out var tcur);
                if (d.NewValue == null)
                {
                    if (tcur != null) d.Ops.Add(new Op { Target = t, Type = OpType.Delete, TrashOld = true });
                }
                else if (tcur != d.NewValue)
                {
                    // Only a version that was changed in this instance and lost against a newer one goes to the
                    // trash. An instance that is simply behind gets the update without filling the trash.
                    var trash = tcur != null && d.Losers.Contains(t);
                    d.Ops.Add(new Op { Target = t, Type = OpType.Write, TrashOld = trash });
                }
            }
            res.Decisions.Add(d);
        }
        return res;
    }

    /// <summary>Stores the outcome so the next run knows what changed.</summary>
    public static void Commit(KeyedState st, IReadOnlyList<Replica> replicas, DecideResult res)
    {
        foreach (var d in res.Decisions)
        {
            foreach (var r in replicas)
            {
                if (r.Current == null || res.IsHeld(r, d.Key)) continue;
                if (!st.Seen.TryGetValue(r.Id, out var seen)) st.Seen[r.Id] = seen = new Dictionary<string, string>();
                var op = d.Ops.FirstOrDefault(o => o.Target == r);
                string? val;
                if (op != null && op.Ok) val = op.ResultValue ?? (op.Type == OpType.Delete ? null : d.NewValue);
                else if (op != null && d.Losers.Contains(r))
                {
                    // Replacing a losing version failed: forget it, so the next run treats it as a conflict again
                    // (and keeps it in the trash) instead of silently overwriting it.
                    seen.Remove(d.Key);
                    continue;
                }
                else r.Current.TryGetValue(d.Key, out val);
                if (val == null) seen.Remove(d.Key); else seen[d.Key] = val;
            }
            st.Base[d.Key] = d.NewValue;
        }

        // Instances that are readable get their full picture, so drop keys they no longer have.
        var decided = res.Decisions.Select(d => d.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var r in replicas)
        {
            if (r.Current == null || !st.Seen.TryGetValue(r.Id, out var seen)) continue;
            foreach (var k in seen.Keys.ToList())
                if (!r.Current.ContainsKey(k) && !res.IsHeld(r, k) && !decided.Contains(k)) seen.Remove(k);
        }

        // Forget deletions once no instance remembers the key any more.
        foreach (var (k, v) in st.Base.ToList())
            if (v == null && !st.Seen.Values.Any(s => s.ContainsKey(k)))
            {
                st.Base.Remove(k);
                st.Payload.Remove(k);
            }
    }
}
