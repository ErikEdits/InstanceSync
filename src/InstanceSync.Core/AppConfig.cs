using System.Text.Json;

namespace InstanceSync.Core;

public sealed class AppConfig
{
    /// <summary>Ids (normalised lower-case paths) of the instances that take part.</summary>
    public List<string> SelectedInstances { get; set; } = [];
    /// <summary>Ids of the enabled sync items (see <see cref="SyncItemDef"/>).</summary>
    public List<string> EnabledItems { get; set; } = [];
    public List<string> OptionCategories { get; set; } = [.. Core.OptionCategories.Default];
    /// <summary>Extra folders (relative to the game folder) the user wants to sync.</summary>
    public List<string> CustomFolders { get; set; } = [];
    /// <summary>Game folders added by hand.</summary>
    public List<string> CustomInstanceDirs { get; set; } = [];
    /// <summary>Worlds: every world (also new ones) instead of only the ticked ones.</summary>
    public bool SyncAllWorlds { get; set; }
    /// <summary>Worlds: the ticked world folders (lower-case names).</summary>
    public List<string> Worlds { get; set; } = [];
    public bool Paused { get; set; }
    public string Language { get; set; } = "de";
    public int TrashDays { get; set; } = 30;
    /// <summary>A run that would copy more than this many MB waits for an OK (0 = never ask).</summary>
    public int ConfirmAboveMb { get; set; } = 500;
    /// <summary>Windows notifications after background syncs, on errors and when something waits for an OK.</summary>
    public bool Notify { get; set; } = true;
    /// <summary>"instance id|folder|pack" of double pack versions the user chose to keep (no banner for them).</summary>
    public List<string> KeepDuplicates { get; set; } = [];
    /// <summary>Resource and shader packs for instances with another Minecraft version: the right version comes from
    /// Modrinth, a pack without one does not come; own packs only if their pack.mcmeta allows it.</summary>
    public bool PacksMatchVersion { get; set; } = true;
    /// <summary>Own packs (not on Modrinth) also come when their pack.mcmeta names other versions.</summary>
    public bool OwnPacksAnyVersion { get; set; }
    /// <summary>A newer version of a pack in one instance goes to the instances with an older version of it (for another
    /// Minecraft version: the version for theirs).</summary>
    public bool PackUpdates { get; set; } = true;
    /// <summary>A pack for another Minecraft version is swapped for the version for the instance's own (from Modrinth).</summary>
    public bool FixWrongPacks { get; set; } = true;
    public bool TrayHintShown { get; set; }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(AppPaths.ConfigFile))
                return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(AppPaths.ConfigFile), Json) ?? new AppConfig();
        }
        catch { /* defaults */ }
        return new AppConfig();
    }

    public void Save() => PathUtil.AtomicWriteText(AppPaths.ConfigFile, JsonSerializer.Serialize(this, Json));

    public AppConfig Clone() => JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(this, Json), Json)!;

    public bool SameSyncSetup(AppConfig o) =>
        SelectedInstances.Order().SequenceEqual(o.SelectedInstances.Order()) &&
        EnabledItems.Order().SequenceEqual(o.EnabledItems.Order()) &&
        OptionCategories.Order().SequenceEqual(o.OptionCategories.Order()) &&
        CustomFolders.Order().SequenceEqual(o.CustomFolders.Order()) &&
        SyncAllWorlds == o.SyncAllWorlds &&
        PacksMatchVersion == o.PacksMatchVersion && OwnPacksAnyVersion == o.OwnPacksAnyVersion &&
        PackUpdates == o.PackUpdates && FixWrongPacks == o.FixWrongPacks &&
        Worlds.Order().SequenceEqual(o.Worlds.Order());

    public bool WorldWanted(string key) => SyncAllWorlds || Worlds.Contains(key);

    /// <summary>All items the user can pick: built-in ones plus their own folders.</summary>
    public IReadOnlyList<SyncItemDef> AllItems() =>
        [.. SyncItemDef.BuiltIn, .. CustomFolders.Select(SyncItemDef.CustomFolder)];

    public IReadOnlyList<SyncItemDef> ActiveItems() =>
        AllItems().Where(i => EnabledItems.Contains(i.Id)).ToList();
}
