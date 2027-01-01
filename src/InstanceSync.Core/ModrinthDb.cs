using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace InstanceSync.Core;

/// <summary>A record in the Modrinth App database for a pack file that is not in the instance any more.</summary>
public sealed class ModrinthDeadRow
{
    public required Instance Instance { get; init; }
    public required string Db { get; init; }
    public required string FileId { get; init; }
    /// <summary>"resourcepacks/Name.zip", as the Modrinth App stores it.</summary>
    public required string Rel { get; init; }
    /// <summary>The content entry that still points at the file (the Modrinth App had installed or recognised it).</summary>
    public string? EntryId { get; init; }
}

public sealed class ModrinthFixResult
{
    public int Removed { get; set; }
    public int Entries { get; set; }
    public Dictionary<string, int> PerInstance { get; } = new(StringComparer.Ordinal);
    public List<string> Errors { get; } = [];
    public List<string> Backups { get; } = [];
}

/// <summary>
/// The Modrinth App keeps a record of every file in its instances. When a file disappears (deleted by InstanceSync,
/// by hand or moved to a trash), the record stays behind as "missing". An update that wants to write a file of that
/// name then fails with "the updated filename belongs to another content item". These helpers find and remove such
/// records, only for pack folders and only while the Modrinth App is closed.
/// </summary>
public static class ModrinthDb
{
    /// <summary>Folders the Modrinth App tracks and InstanceSync may change. Never "mods".</summary>
    public static readonly string[] Folders = ["resourcepacks", "shaderpacks", "datapacks"];

    /// <summary>Tests replace the process check.</summary>
    public static Func<bool>? RunningOverride { get; set; }

    public static bool AppRunning()
    {
        if (RunningOverride != null) return RunningOverride();
        try
        {
            foreach (var p in Process.GetProcesses())
                using (p)
                {
                    var n = p.ProcessName;
                    if (n.Contains("modrinth", StringComparison.OrdinalIgnoreCase) || n.StartsWith("theseus", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
        }
        catch { /* cannot list processes: assume it is closed */ }
        return false;
    }

    /// <summary>The app.db of the Modrinth App an instance belongs to, or null.</summary>
    public static string? DbOf(Instance inst)
    {
        if (!inst.Launcher.StartsWith("Modrinth", StringComparison.OrdinalIgnoreCase)) return null;
        var profiles = Path.GetDirectoryName(inst.GameDir);
        if (profiles == null || !Path.GetFileName(profiles).Equals("profiles", StringComparison.OrdinalIgnoreCase)) return null;
        var db = Path.Combine(Path.GetDirectoryName(profiles)!, "app.db");
        return File.Exists(db) ? db : null;
    }

    /// <summary>True for a pack path ("resourcepacks\x.zip") inside a Modrinth instance.</summary>
    public static bool Tracks(Instance inst, string relFromGameDir)
    {
        var rel = relFromGameDir.Replace('\\', '/');
        var top = rel.Split('/')[0];
        return Folders.Contains(top, StringComparer.OrdinalIgnoreCase) && DbOf(inst) != null;
    }

    static SqliteConnection Open(string db, bool write)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = db,
            Mode = write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly,
            Pooling = false, // let go of the file at once
            DefaultTimeout = 15,
        }.ToString();
        var con = new SqliteConnection(cs);
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "PRAGMA busy_timeout = 5000;" + (write ? " PRAGMA foreign_keys = ON;" : "");
        cmd.ExecuteNonQuery();
        return con;
    }

    /// <summary>Database instance id → InstanceSync instance (matched by the profile folder name).</summary>
    static Dictionary<string, Instance> Map(SqliteConnection con, IEnumerable<Instance> instances)
    {
        var byName = new Dictionary<string, Instance>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in instances) byName.TryAdd(Path.GetFileName(i.GameDir), i);
        var map = new Dictionary<string, Instance>(StringComparer.Ordinal);
        using var cmd = con.CreateCommand();
        cmd.CommandText = "select id, path from instances";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var name = Path.GetFileName(r.GetString(1).TrimEnd('/', '\\'));
            if (byName.TryGetValue(name, out var inst)) map[r.GetString(0)] = inst;
        }
        return map;
    }

    static IEnumerable<IGrouping<string, Instance>> ByDb(IEnumerable<Instance> instances) =>
        instances.Select(i => (Inst: i, Db: DbOf(i))).Where(x => x.Db != null)
            .GroupBy(x => x.Db!, x => x.Inst, StringComparer.OrdinalIgnoreCase);

    static bool Exists(string p) => File.Exists(p) || Directory.Exists(p);

    /// <summary>
    /// Records of pack files that are gone. <paramref name="only"/> limits the search to some paths
    /// (instance, "resourcepacks/x.zip").
    /// </summary>
    public static List<ModrinthDeadRow> FindDead(IEnumerable<Instance> instances, Func<Instance, string, bool>? only = null, List<string>? errors = null)
    {
        var list = new List<ModrinthDeadRow>();
        foreach (var g in ByDb(instances))
        {
            try
            {
                using var con = Open(g.Key, write: false);
                var map = Map(con, g);
                using var cmd = con.CreateCommand();
                cmd.CommandText = """
                    select f.id, f.instance_id, f.relative_path,
                           (select e.id from instance_content_entries e where e.file_id = f.id limit 1)
                    from instance_files f
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (!map.TryGetValue(r.GetString(1), out var inst)) continue;
                    var rel = r.GetString(2).Replace('\\', '/');
                    var top = rel.Split('/')[0];
                    if (!Folders.Contains(top, StringComparer.OrdinalIgnoreCase)) continue;
                    if (only != null && !only(inst, rel.ToLowerInvariant())) continue;
                    var full = Path.Combine(inst.GameDir, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (Exists(full) || Exists(full + ".disabled") ||
                        (full.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) && Exists(full[..^".disabled".Length])))
                        continue;
                    list.Add(new ModrinthDeadRow
                    {
                        Instance = inst, Db = g.Key, FileId = r.GetString(0), Rel = rel,
                        EntryId = r.IsDBNull(3) ? null : r.GetString(3),
                    });
                }
            }
            catch (Exception ex) { errors?.Add(g.Key + ": " + ex.Message); }
        }
        return list;
    }

    /// <summary>
    /// Removes these records (and the content entries that point at them). Each database is changed in one
    /// transaction. What is removed is written to a JSON file in <paramref name="backupDir"/> first.
    /// </summary>
    public static ModrinthFixResult RemoveDead(IReadOnlyList<ModrinthDeadRow> rows, string backupDir)
    {
        var res = new ModrinthFixResult();
        if (rows.Count == 0) return res;
        if (AppRunning()) { res.Errors.Add(Loc.T("modrinth.running")); return res; }
        foreach (var g in rows.GroupBy(r => r.Db, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                // the file could have come back since the search
                var dead = g.Where(r =>
                {
                    var full = Path.Combine(r.Instance.GameDir, r.Rel.Replace('/', Path.DirectorySeparatorChar));
                    return !Exists(full) && !Exists(full + ".disabled");
                }).ToList();
                if (dead.Count == 0) continue;
                using var con = Open(g.Key, write: true);
                using var tx = con.BeginTransaction();
                Exec(con, tx, "create temp table if not exists isync_dead (id text primary key)");
                Exec(con, tx, "delete from isync_dead");
                foreach (var r in dead) Exec(con, tx, "insert or ignore into isync_dead (id) values ($id)", ("$id", r.FileId));

                const string entries = "select id from instance_content_entries where file_id in (select id from isync_dead)";
                var parts = new (string Table, string Where)[]
                {
                    ("instance_content_update_checks", $"content_entry_id in ({entries})"),
                    ("instance_content_entries", "file_id in (select id from isync_dead)"),
                    ("instance_content_locks", "file_id in (select id from isync_dead)"),
                    ("store_instance_files", "file_id in (select id from isync_dead)"),
                    ("instance_files", "id in (select id from isync_dead)"),
                };
                var tables = Tables(con, tx);
                var backup = new Dictionary<string, object>
                {
                    ["database"] = g.Key,
                    ["time"] = DateTime.Now.ToString("O"),
                    ["note"] = "Records InstanceSync removed from the Modrinth App database (files that no longer exist).",
                };
                foreach (var (table, where) in parts)
                    if (tables.Contains(table)) backup[table] = Rows(con, tx, $"select * from \"{table}\" where {where}");
                Directory.CreateDirectory(backupDir);
                var file = Path.Combine(backupDir, $"modrinth-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json");
                File.WriteAllText(file, JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true }));
                res.Backups.Add(file);

                var entryCount = 0;
                var fileCount = 0;
                foreach (var (table, where) in parts)
                {
                    if (!tables.Contains(table)) continue;
                    var n = Exec(con, tx, $"delete from \"{table}\" where {where}");
                    if (table == "instance_content_entries") entryCount = n;
                    if (table == "instance_files") fileCount = n;
                }
                Exec(con, tx, "drop table isync_dead");
                tx.Commit();
                res.Removed += fileCount;
                res.Entries += entryCount;
                foreach (var r in dead) res.PerInstance[r.Instance.Name] = res.PerInstance.GetValueOrDefault(r.Instance.Name) + 1;
            }
            catch (Exception ex) { res.Errors.Add(ex.Message); }
        }
        return res;
    }

    /// <summary>
    /// For one Modrinth instance: pack file ("resourcepacks/x.zip", lower case) → its Modrinth version and the
    /// version the Modrinth App wants to switch it to (its "update"). Empty for other instances.
    /// </summary>
    public static Dictionary<string, (string? Version, string? UpdateTo)> Versions(Instance inst)
    {
        var result = new Dictionary<string, (string?, string?)>(StringComparer.Ordinal);
        var db = DbOf(inst);
        if (db == null) return result;
        try
        {
            using var con = Open(db, write: false);
            var ids = Map(con, [inst]).Keys.ToList();
            if (ids.Count == 0) return result;
            using var cmd = con.CreateCommand();
            cmd.CommandText = """
                select f.relative_path, e.version_id, u.update_version_id
                from instance_files f
                join instance_content_entries e on e.file_id = f.id
                left join instance_content_update_checks u on u.content_entry_id = e.id
                where f.instance_id = $id
                """;
            cmd.Parameters.AddWithValue("$id", ids[0]);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                result[r.GetString(0).Replace('\\', '/').ToLowerInvariant()] =
                    (r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2));
        }
        catch { /* unknown database format: no hints */ }
        return result;
    }

    /// <summary>Minecraft version and loader of every profile folder, from the Modrinth App database.</summary>
    public static Dictionary<string, (string? Mc, string? Loader)> GameVersions(string db)
    {
        var result = new Dictionary<string, (string?, string?)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var con = Open(db, write: false);
            using var cmd = con.CreateCommand();
            cmd.CommandText = """
                select i.path, s.game_version, s.loader
                from instances i left join instance_content_sets s on s.id = i.applied_content_set_id
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
                result[Path.GetFileName(r.GetString(0).TrimEnd('/', '\\'))] =
                    (r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2));
        }
        catch { /* older or newer app: versions come from the logs */ }
        return result;
    }

    static HashSet<string> Tables(SqliteConnection con, SqliteTransaction tx)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        using var cmd = con.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "select name from sqlite_master where type = 'table'";
        using var r = cmd.ExecuteReader();
        while (r.Read()) set.Add(r.GetString(0));
        return set;
    }

    static int Exec(SqliteConnection con, SqliteTransaction tx, string sql, params (string Name, object Value)[] args)
    {
        using var cmd = con.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        return cmd.ExecuteNonQuery();
    }

    static List<Dictionary<string, object?>> Rows(SqliteConnection con, SqliteTransaction tx, string sql)
    {
        var list = new List<Dictionary<string, object?>>();
        using var cmd = con.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (int i = 0; i < r.FieldCount; i++)
            {
                var v = r.IsDBNull(i) ? null : r.GetValue(i);
                row[r.GetName(i)] = v is byte[] b ? "base64:" + Convert.ToBase64String(b) : v;
            }
            list.Add(row);
        }
        return list;
    }
}
