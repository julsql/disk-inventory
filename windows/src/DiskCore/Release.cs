using System.Text.Json;
using System.Text.RegularExpressions;

namespace DiskCore;

/// <param name="Sha256">Empreinte de l'installeur, fournie par GitHub.</param>
public sealed record Release(string Version, Uri Asset, Uri Page, string Notes, string Sha256)
{
    public const string AssetSuffix = "-setup.exe";

    /// Réponse de l'API GitHub `releases/latest` ; null sans installeur Windows vérifiable.
    public static Release? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            foreach (var asset in root.GetProperty("assets").EnumerateArray())
            {
                if (!asset.GetProperty("name").GetString()!.EndsWith(AssetSuffix)) continue;
                var url = new Uri(asset.GetProperty("browser_download_url").GetString()!);
                var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
                if (url.Scheme != "https" || url.Host != "github.com" || !digest.StartsWith("sha256:"))
                    return null;
                return new Release(
                    root.GetProperty("tag_name").GetString()!, url,
                    new Uri(root.GetProperty("html_url").GetString()!),
                    Clean(root.TryGetProperty("body", out var body) ? body.GetString() ?? "" : ""),
                    digest["sha256:".Length..].ToLowerInvariant());
            }
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException
            or InvalidOperationException or UriFormatException) { }
        return null;
    }

    /// Retire les hash de commit et les images, et simplifie le Markdown de bloc (non rendu).
    public static string Clean(string notes)
    {
        (string, string)[] rules =
        [
            (@" \([0-9a-f]{40}( & [0-9a-f]{40})*\)", ""),
            (@"<img\b[^>]*>", ""),
            (@"<!--[\s\S]*?-->", ""),
            (@"(?m)^#{1,6} +(.*?)\r?$", "**$1**"),
            (@"(?m)^(\s*)[*-] +", "$1• "),
        ];
        return rules.Aggregate(
            notes.Replace("\r\n", "\n"), (text, rule) => Regex.Replace(text, rule.Item1, rule.Item2))
            .Trim();
    }

    public static bool IsNewer(string candidate, string current)
    {
        static List<int> Parts(string version) =>
            version.Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToList();
        var (a, b) = (Parts(candidate), Parts(current));
        while (a.Count < b.Count) a.Add(0);
        while (b.Count < a.Count) b.Add(0);
        for (var i = 0; i < a.Count; i++)
            if (a[i] != b[i]) return a[i] > b[i];
        return false;
    }
}
