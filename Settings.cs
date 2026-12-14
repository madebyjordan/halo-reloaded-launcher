using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HaloReloaded;

internal sealed record Choice(string Label, string Value);
internal sealed record RangeSpec(double Min, double Max, double Step);
internal sealed record Setting(string Key, string Group, string Label, string Help, string Default,
    Choice[] Choices, RangeSpec? Range)
{
    // Use each package's schema so the two games can add options independently.
    public static List<Setting> Load(Title t, Installation install)
    {
        var file = Path.Combine(install.Directory, "recomplauncher.json");
        if (Path.GetFileName(install.Entry) == MacGame.Launcher)
            file = Path.Combine(Path.GetDirectoryName(install.Entry)!, "..", "Resources", "recomplauncher.json");
        if (!File.Exists(file) || new FileInfo(file).Length > 512 * 1024) return Fallback(t);
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        if (!doc.RootElement.TryGetProperty("settings", out var fields) ||
            !doc.RootElement.TryGetProperty("repo", out var repo) || repo.GetString() != t.Repo) return Fallback(t);
        var settings = new List<Setting>();
        foreach (var field in fields.EnumerateArray().Take(100))
        {
            var defaults = field.GetProperty("defaults").EnumerateObject().ToArray();
            if (defaults.Length != 1) continue;
            string key = defaults[0].Name;
            if (!Ini.ValidKey(key)) continue;
            var choices = new List<Choice>();
            RangeSpec? range = null;
            if (field.TryGetProperty("choices", out var values))
            {
                foreach (var item in values.EnumerateArray().Take(200))
                    if (item.GetProperty("set").TryGetProperty(key, out var value))
                        choices.Add(new(item.GetProperty("label").GetString()!, value.GetString()!));
            }
            if (field.TryGetProperty("slider", out var slider) && slider.GetProperty("key").GetString() == key)
            {
                range = new(slider.GetProperty("min").GetDouble(), slider.GetProperty("max").GetDouble(),
                    slider.GetProperty("step").GetDouble());
                if (range.Min >= range.Max || range.Step <= 0) continue;
            }
            if (choices.Count == 0 && range == null) continue;
            settings.Add(new(key, field.GetProperty("group").GetString()!, field.GetProperty("label").GetString()!,
                field.TryGetProperty("help", out var hint) ? hint.GetString()! : "",
                defaults[0].Value.GetString()!, choices.ToArray(), range));
        }
        return settings.Count == 0 ? Fallback(t) : settings;
    }

    private static List<Setting> Fallback(Title t) =>
    [
        new("display/window_mode", "Display", "Window mode", "", "fullscreen",
            [new("Fullscreen", "fullscreen"), new("Borderless", "borderless"), new("Windowed", "windowed")], null),
        new("display/fps_cap", "Display", "Frame rate", "", t == Title.Halo3 ? "30" : "60",
            new[] { "30", "60", "120", "144", "240", "0" }.Select(n => new Choice(n == "0" ? "Uncapped" : n + " FPS", n)).ToArray(), null),
        new("display/vsync", "Display", "VSync", "", "auto",
            [new("Automatic", "auto"), new("On", "1"), new("Off", "0")], null)
    ];
}

internal static class Ini
{
    public static bool ValidKey(string key) => Regex.IsMatch(key, @"\A[a-zA-Z_0-9]+/[a-zA-Z_0-9]+\z");
    private static string ReadText(string path)
    {
        if (!File.Exists(path)) return "";
        if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("The settings file is too large.");
        return new UTF8Encoding(false, true).GetString(File.ReadAllBytes(path));
    }

    private static IEnumerable<(int Index, string Key, string Value)> Entries(string[] lines)
    {
        string section = "";
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            if (line[0] == '[' && line.IndexOf(']') is int close && close > 0)
            {
                section = line[1..close].Trim();
                continue;
            }
            var split = line.IndexOf('=');
            if (split <= 0 || section == "") continue;
            string raw = line[(split + 1)..];
            int comment = raw.IndexOfAny([';', '#']);
            yield return (i, section + "/" + line[..split].Trim(), (comment < 0 ? raw : raw[..comment]).Trim());
        }
    }

    public static Dictionary<string, string> Read(string path)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, key, value) in Entries(ReadText(path).Split('\n'))) result[key] = value;
        return result;
    }

    public static void Apply(string path, IReadOnlyDictionary<string, string> changes)
    {
        if (changes.Count == 0) return;
        LibraryStore.AtomicText(path, Updated(path, changes));
    }

    internal static string Updated(string path, IReadOnlyDictionary<string, string> changes)
    {
        var original = ReadText(path);
        string nl = original.Contains("\r\n") ? "\r\n" : "\n";
        var lines = original.Replace("\r\n", "\n").Split('\n').ToList();
        foreach (var (key, value) in changes)
        {
            if (!ValidKey(key) || value.IndexOfAny(['\r', '\n', '\0']) >= 0)
                throw new InvalidDataException("Unsupported settings entry.");
            var parts = key.Split('/');
            var entries = Entries(lines.ToArray()).Where(x => key.Equals(x.Key, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (entries.Length > 0)
            {
                foreach (var (index, _, _) in entries)
                {
                    string line = lines[index];
                    int at = line.IndexOf('=') + 1;
                    while (at < line.Length && char.IsWhiteSpace(line[at])) ++at;
                    int end = line.IndexOfAny([';', '#'], at);
                    if (end < 0) end = line.Length;
                    while (end > at && char.IsWhiteSpace(line[end - 1])) --end;
                    lines[index] = line[..at] + value + line[end..];
                }
            }
            else
            {
                string header = "[" + parts[0] + "]";
                int index = lines.FindLastIndex(l => l.Trim().TrimStart('\uFEFF').Equals(header, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                {
                    if (lines[^1].Length != 0) lines.Add("");
                    index = lines.Count - 1;
                    lines[index] = header;
                    lines.Add("");
                }
                lines.Insert(index + 1, parts[1] + "=" + value);
            }
        }
        return string.Join(nl, lines);
    }
}
