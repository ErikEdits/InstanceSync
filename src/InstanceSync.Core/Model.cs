namespace InstanceSync.Core;

/// <summary>One Minecraft game folder (an "instance") found on this PC.</summary>
public sealed class Instance
{
    public required string Launcher { get; init; }
    public required string Name { get; init; }
    public required string GameDir { get; init; }
    public string Id => PathUtil.Key(GameDir);
    public string? McVersion { get; set; }
    /// <summary>The version comes from the launcher's own data, so it is the instance's one version. Guessed from the
    /// last log (.minecraft plays a different version per profile) it is not.</summary>
    public bool McFixed { get; set; }
    public string? Loader { get; set; }
    public bool IsCustom { get; init; }
    /// <summary>Other clients that also play in this folder (e.g. Lunar, Feather use .minecraft).</summary>
    public string? SharedWith { get; set; }

    public string VersionText =>
        McVersion == null ? (Loader ?? "") : (Loader == null ? McVersion : $"{McVersion} · {Loader}");

    public override string ToString() => $"{Launcher}: {Name}";
}

public enum ItemKind { Folder, Servers, Options, Worlds }

/// <summary>What a finished run changed (for the Windows notifications).</summary>
public sealed record RunSummary(string Trigger, int Copies, int Deletes, int Replaced, int Failed, long Bytes, List<string> Items, bool Stopped)
{
    public int Changes => Copies + Deletes + Replaced;
}

/// <summary>Copies of one item that wait for the user's OK because they are big.</summary>
public sealed record BigItem(long Bytes, int Files, string Item);

/// <summary>Everything that waits for the user's OK.</summary>
public sealed record BigWait(long Bytes, int Files, List<string> Items);

/// <summary>Something that can be synchronised between instances.</summary>
public sealed record SyncItemDef(string Id, ItemKind Kind, string[] Paths, bool Risky = false, bool Custom = false)
{
    public static readonly SyncItemDef Schematics = new("schematics", ItemKind.Folder, ["schematics"]);
    public static readonly SyncItemDef Servers = new("servers", ItemKind.Servers, ["servers.dat"]);
    public static readonly SyncItemDef Options = new("options", ItemKind.Options, ["options.txt"]);
    public static readonly SyncItemDef ResourcePacks = new("resourcepacks", ItemKind.Folder, ["resourcepacks"]);
    public static readonly SyncItemDef ShaderPacks = new("shaderpacks", ItemKind.Folder, ["shaderpacks"]);
    public static readonly SyncItemDef Screenshots = new("screenshots", ItemKind.Folder, ["screenshots"]);
    public static readonly SyncItemDef Xaero = new("xaero", ItemKind.Folder, ["xaero", "XaeroWaypoints", "XaeroWorldMap"]);
    public static readonly SyncItemDef JourneyMap = new("journeymap", ItemKind.Folder, ["journeymap"]);
    public static readonly SyncItemDef Worlds = new("worlds", ItemKind.Worlds, ["saves"], Risky: true);
    public static readonly SyncItemDef Config = new("config", ItemKind.Folder, ["config"], Risky: true);

    public static IReadOnlyList<SyncItemDef> BuiltIn { get; } =
        [Schematics, Servers, Options, ResourcePacks, ShaderPacks, Screenshots, Xaero, JourneyMap, Worlds, Config];

    public static SyncItemDef CustomFolder(string rel)
    {
        var clean = rel.Replace('\\', '/').Trim('/');
        return new SyncItemDef("custom:" + PathUtil.RelKey(clean), ItemKind.Folder, [clean], Custom: true);
    }

    /// <summary>State key for one of the item's paths.</summary>
    public string StateKey(string path) => Id + "|" + PathUtil.RelKey(path);

    /// <summary>Items whose target must not be written while the game runs (the game would overwrite them).</summary>
    public bool WaitsForClosedGame => Kind is ItemKind.Servers or ItemKind.Options or ItemKind.Worlds;
}

/// <summary>Folders that are never offered for syncing. Mods stay per instance on purpose.</summary>
public static class FolderRules
{
    static readonly HashSet<string> Forbidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "mods", "versions", "libraries", "assets", "natives", "bin", "jarmods", "coremods",
        "logs", "crash-reports", "debug", ".fabric", ".quilt", ".mixin.out", ".cache", "cache",
        "server-resource-packs", "downloads", "profilekeys", "telemetry", "local", "minecraft", ".minecraft",
    };

    static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        "schematics", "resourcepacks", "shaderpacks", "screenshots", "xaero", "XaeroWaypoints", "XaeroWorldMap",
        "journeymap", "saves", "config",
    };

    public static bool IsForbidden(string rel)
    {
        var first = rel.Replace('\\', '/').Trim('/').Split('/')[0];
        return first.Length == 0 || Forbidden.Contains(first) || first.EndsWith(".isync-tmp", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Top-level folders found in the instances that are not built-in items, with how many instances have them.</summary>
    public static List<(string Name, int Count)> DetectExtraFolders(IEnumerable<Instance> instances)
    {
        var counts = new Dictionary<string, (string Name, int Count)>(StringComparer.OrdinalIgnoreCase);
        foreach (var inst in instances)
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(inst.GameDir))
                {
                    var name = Path.GetFileName(dir);
                    if (name.StartsWith('.') || IsForbidden(name) || Known.Contains(name)) continue;
                    counts[name] = counts.TryGetValue(name, out var c) ? (c.Name, c.Count + 1) : (name, 1);
                }
            }
            catch { /* unreadable instance */ }
        }
        return counts.Values.OrderByDescending(v => v.Count).ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}

/// <summary>Groups of options.txt keys that can be synced separately.</summary>
public static class OptionCategories
{
    public static readonly string[] All = ["keys", "video", "sound", "controls", "chat", "skin", "language", "packs", "other"];
    public static readonly string[] Default = ["keys", "video", "sound", "controls", "chat", "skin", "language", "packs"];

    // Never synced: version marker and one-time tutorial / warning flags.
    static readonly HashSet<string> Excluded = new(StringComparer.Ordinal)
    {
        "version", "tutorialStep", "joinedFirstServer", "onboardAccessibility", "skipMultiplayerWarning",
        "skipRealms32bitWarning", "hideBundleTutorial", "syncChunkWrites", "useNativeTransport",
        "overrideWidth", "overrideHeight", "lastServer",
    };

    static readonly HashSet<string> Video = new(StringComparer.Ordinal)
    {
        "graphicsMode", "fancyGraphics", "renderDistance", "simulationDistance", "prioritizeChunkUpdates", "maxFps",
        "enableVsync", "fullscreen", "fullscreenResolution", "fov", "fovEffectScale", "gamma", "guiScale", "bobView",
        "entityShadows", "ao", "biomeBlendRadius", "renderClouds", "cloudRange", "particles", "mipmapLevels",
        "entityDistanceScaling", "screenEffectScale", "darknessEffectScale", "glintSpeed", "glintStrength",
        "menuBackgroundBlurriness", "attackIndicator", "showAutosaveIndicator", "inactivityFpsLimit",
        "textureFiltering", "maxAnisotropyBit", "cutoutLeaves", "vignette", "improvedTransparency", "weatherRadius",
        "chunkSectionFadeInTime", "useVbo", "renderDistanceChunks",
    };

    static readonly HashSet<string> Sound = new(StringComparer.Ordinal)
    {
        "soundDevice", "showSubtitles", "directionalAudio", "musicFrequency", "showNowPlayingToast", "musicToast",
    };

    static readonly HashSet<string> Controls = new(StringComparer.Ordinal)
    {
        "mouseSensitivity", "invertYMouse", "invertXMouse", "mouseWheelSensitivity", "rawMouseInput",
        "discrete_mouse_scroll", "autoJump", "toggleCrouch", "toggleSprint", "toggleAttack", "toggleUse",
        "sprintWindow", "touchscreen", "operatorItemsTab", "heldItemTooltips", "advancedItemTooltips",
        "pauseOnLostFocus", "allowCursorChanges", "autoSuggestions", "hideServerAddress",
    };

    static readonly HashSet<string> Chat = new(StringComparer.Ordinal)
    {
        "chatVisibility", "chatColors", "chatLinks", "chatLinksPrompt", "chatOpacity", "chatLineSpacing",
        "textBackgroundOpacity", "backgroundForChatOnly", "chatScale", "chatWidth", "chatHeightFocused",
        "chatHeightUnfocused", "chatDelay", "narrator", "hideMatchedNames", "onlyShowSecureChat", "saveChatDrafts",
        "notificationDisplayTime", "panoramaScrollSpeed", "darkMojangStudiosBackground", "hideLightningFlashes",
        "highContrast", "highContrastBlockOutline", "damageTiltStrength", "reducedDebugInfo", "rotateWithMinecart",
    };

    /// <summary>The category of an options.txt key, or null if the key is never synced.</summary>
    public static string? Categorize(string key)
    {
        if (key.Length == 0 || Excluded.Contains(key)) return null;
        if (key.StartsWith("key_", StringComparison.Ordinal)) return "keys";
        if (key.StartsWith("soundCategory_", StringComparison.Ordinal) || Sound.Contains(key)) return "sound";
        if (key.StartsWith("modelPart_", StringComparison.Ordinal) || key == "mainHand") return "skin";
        if (key is "lang" or "forceUnicodeFont" or "japaneseGlyphVariants") return "language";
        if (key is "resourcePacks" or "incompatibleResourcePacks") return "packs";
        if (Video.Contains(key)) return "video";
        if (Controls.Contains(key)) return "controls";
        if (Chat.Contains(key)) return "chat";
        return "other";
    }
}
