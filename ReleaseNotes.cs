using System.Text.RegularExpressions;

namespace HaloReloaded;

// GitHub release text as a few plain lines. The dialog links to the full page.
internal static class ReleaseNotes
{
    public static string Summary(string? markdown, int maxLines = 4, int maxLength = 360)
    {
        var lines = new List<string>();
        int length = 0;
        bool more = false;
        foreach (var raw in Regex.Replace(markdown ?? "", "<!--.*?-->", "", RegexOptions.Singleline).Split('\n'))
        {
            string line = raw.Trim();
            bool heading = line.StartsWith('#');
            // Both games end their notes with a list of download files. Updates do not need it.
            if (heading && Regex.IsMatch(line, "download|which file|checksum", RegexOptions.IgnoreCase)) break;
            // The dialog already says what this is.
            if (heading && Regex.IsMatch(line, @"^#+\s*(new|what.?s new|changes|changelog|highlights|release notes)\W*$", RegexOptions.IgnoreCase)) continue;
            line = Regex.Replace(line.TrimStart('#').Trim(), @"!?\[([^\]]*)\]\([^)]*\)", "$1");
            line = Regex.Replace(line, @"\*\*|__|`", "");
            line = Regex.Replace(line, @"^[-*+]\s+", "•  ");
            if (line.Length == 0 || Regex.IsMatch(line, @"^[-=*_]{3,}$")) continue;
            if (lines.Count == maxLines || length + line.Length > maxLength) { more = true; break; }
            length += line.Length;
            lines.Add(line);
        }
        if (lines.Count == 0 && more)
        {
            // One long paragraph. Stop at a word instead of showing nothing.
            string text = Regex.Replace(markdown!.Trim(), @"\s+", " ");
            int end = text.LastIndexOf(' ', Math.Min(text.Length - 1, maxLength));
            return text[..(end > 0 ? end : Math.Min(text.Length, maxLength))] + "…";
        }
        return string.Join("\n", lines) + (more ? "\n…" : "");
    }
}
