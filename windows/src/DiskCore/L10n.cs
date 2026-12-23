using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DiskCore;

/// Traduit un texte français dans la langue de l'app : anglais sur un PC en anglais, sinon
/// français. La clé est le texte français, chaque `%@` recevant un argument.
public static partial class L10n
{
    public static bool English { get; set; } =
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en";

    public static IReadOnlyDictionary<string, string> Table { get; } = Load();

    public static string Tr(string french, params object?[] arguments)
    {
        var format = English && Table.TryGetValue(french, out var value) ? value : french;
        if (arguments.Length == 0) return format;
        var parts = format.Split("%@");
        var result = new StringBuilder(parts[0]);
        for (var i = 1; i < parts.Length; i++)
            result.Append(i <= arguments.Length ? Convert.ToString(arguments[i - 1]) : "%@").Append(parts[i]);
        return result.ToString();
    }

    [GeneratedRegex("""^"((?:[^"\\]|\\.)*)"\s*=\s*"((?:[^"\\]|\\.)*)";""", RegexOptions.Multiline)]
    private static partial Regex Entry();

    private static Dictionary<string, string> Load()
    {
        var table = new Dictionary<string, string>();
        foreach (var name in new[] { "en.strings", "en-windows.strings" })
        {
            using var stream = typeof(L10n).Assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            foreach (Match match in Entry().Matches(reader.ReadToEnd()))
                table[Unescape(match.Groups[1].Value)] = Unescape(match.Groups[2].Value);
        }
        return table;
    }

    private static string Unescape(string value) =>
        Regex.Replace(value, @"\\(.)", m => m.Groups[1].Value == "n" ? "\n" : m.Groups[1].Value);

    /// Tailles décimales, comme le Finder sur la version Mac.
    public static string Size(long bytes)
    {
        string[] units = English ? ["bytes", "KB", "MB", "GB", "TB"] : ["octets", "Ko", "Mo", "Go", "To"];
        double value = bytes;
        var unit = 0;
        while (value >= 1000 && unit < units.Length - 1) { value /= 1000; unit++; }
        var digits = unit <= 1 ? 0 : unit == 2 ? 1 : 2;
        return $"{Math.Round(value, digits).ToString(CultureInfo.CurrentCulture)} {units[unit]}";
    }
}
