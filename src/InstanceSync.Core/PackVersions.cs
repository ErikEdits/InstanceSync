using System.Text.RegularExpressions;

namespace InstanceSync.Core;

/// <summary>
/// Recognises different versions of the same resource or shader pack by their name:
/// "LIGHT-Shaders-1.9.1.zip" and "LIGHT-Shaders-1.9.2.zip" are the same pack ("light shaders") in two versions.
/// A name without a version number (e.g. "Anime Waifu Pack.zip") belongs to no family and is always its own pack.
/// </summary>
public static partial class PackVersions
{
    public readonly record struct Family(string Name, int[] Version);

    // 1.9.2, v2.1.2, r5.5.1, mc1.21.1, 1_21_1 ... (at least one dot or underscore between numbers), or v10 / r5
    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?:mc)?[vr]?\d+(?:[._]\d+)+[a-z]?(?![\p{N}])|(?<![\p{L}\p{N}])[vr]\d+(?![\p{N}.])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionToken();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?:alpha|beta|pre|rc|snapshot)\d*(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StageToken();

    [GeneratedRegex(@"§.", RegexOptions.CultureInvariant)]
    private static partial Regex ColorCode();

    [GeneratedRegex(@"[^\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Separators();

    [GeneratedRegex(@"\d+", RegexOptions.CultureInvariant)]
    private static partial Regex Number();

    static readonly string[] Extensions = [".zip", ".jar", ".rar", ".7z", ".mcpack"];

    /// <summary>The pack name without version, or null if the name has no version number.</summary>
    public static Family? Of(string entryName)
    {
        var name = entryName.Trim();
        if (name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) name = name[..^9];
        foreach (var ext in Extensions)
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) { name = name[..^ext.Length]; break; }
        name = ColorCode().Replace(name, "").ToLowerInvariant();

        var tokens = VersionToken().Matches(name);
        if (tokens.Count == 0) return null;
        var version = tokens.SelectMany(t => Number().Matches(t.Value).Select(n => int.TryParse(n.Value, out var v) ? v : 0)).ToArray();
        var rest = VersionToken().Replace(name, " ");
        rest = StageToken().Replace(rest, " ");
        rest = Separators().Replace(rest, " ").Trim();
        if (!rest.Any(char.IsLetter)) return null;
        return new Family(rest, version);
    }

    /// <summary>Compares two version number lists (1.9.10 is newer than 1.9.2).</summary>
    public static int Compare(int[] a, int[] b)
    {
        for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var x = i < a.Length ? a[i] : 0;
            var y = i < b.Length ? b[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    // "1.21.11", "1.21", "26.3" – not "v1.4", "r5.10" or a date like "2026.12.0"
    [System.Text.RegularExpressions.GeneratedRegex(@"(?<![\p{L}\p{N}.])(1\.\d{1,2}(?:\.\d{1,2})?|2[5-9]\.\d{1,2}(?:\.\d{1,2})?)(?![\p{N}]|\.\d)")]
    private static partial System.Text.RegularExpressions.Regex McToken();

    /// <summary>
    /// How well a pack name fits the Minecraft version of an instance: 3 = names exactly that version,
    /// 2 = names the same line (1.21.5 for 1.21.11), 1 = names no version, 0 = names only other versions.
    /// </summary>
    public static int McFit(string name, string? mc)
    {
        if (string.IsNullOrWhiteSpace(mc)) return 1;
        var tokens = McToken().Matches(name).Select(m => m.Groups[1].Value).ToList();
        if (tokens.Count == 0) return 1;
        if (tokens.Contains(mc)) return 3;
        static string Line(string v) { var p = v.Split('.'); return p[0] == "1" && p.Length > 1 ? p[0] + "." + p[1] : p[0]; }
        return tokens.Any(t => Line(t) == Line(mc)) ? 2 : 0;
    }
}
