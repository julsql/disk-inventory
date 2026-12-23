using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using static DiskCore.L10n;

namespace DiskCore;

/// Résumé d'un crash, lu dans le journal des événements Windows. Ne reprend que la pile et le
/// type d'erreur : ni message d'exception ni chemin, qui pourraient nommer des fichiers.
public sealed record CrashReport(
    string Version, string System, string Error, string Location, string Trace)
{
    public DateTime Date { get; init; } = DateTime.Now;

    public string Summary => Tr("Version : %@\nSystème : %@\nErreur : %@\nEmplacement : %@\n\n%@",
        Version, System, Error, Location, Trace);

    /// Corps attendu par le collecteur `/crash-report`, qui garde la fin d'une trace trop longue :
    /// on tronque ici pour conserver le haut de la pile.
    public Dictionary<string, string> Payload(string comment)
    {
        var note = comment.Length == 0
            ? "" : $"\n\nCommentaire : {comment[..Math.Min(comment.Length, 500)]}";
        var room = Math.Max(3000 - note.Length, 0);
        return new()
        {
            ["app"] = "disk-inventory", ["version"] = Version, ["os"] = System, ["error"] = Error,
            ["location"] = Location, ["trace"] = Trace[..Math.Min(Trace.Length, room)] + note,
        };
    }

    /// Message de l'événement « .NET Runtime » 1026 ; null s'il concerne un autre programme.
    public static CrashReport? Parse(string message, string process, string version, string system)
    {
        var lines = message.Replace("\r", "").Split('\n');
        if (!lines.Any(l => l.Trim() == $"Application: {process}")) return null;
        var errors = Regex.Matches(message, @"(?:Exception Info: |---> )([\w.+`]+)")
            .Select(m => m.Groups[1].Value).ToList();
        var frames = lines.Select(l => l.Trim()).Where(l => l.StartsWith("at "))
            // Ne garde que le nom du fichier source, sans son dossier.
            .Select(l => Regex.Replace(l[3..], @" in .*[\\/]([^\\/]+):line (\d+)$", " ($1:$2)"))
            .Take(30).ToList();
        var location = frames.FirstOrDefault(
            f => f.StartsWith("DiskInventory.") || f.StartsWith("DiskCore.")) ?? "";
        return new CrashReport(
            version, system, errors.Count == 0 ? "?" : string.Join(" <- ", errors), location,
            string.Join("\n", frames.Select((f, i) => $"{i} {f}")));
    }

    public static string CurrentSystem =>
        $"{RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture})";

    /// Dernier crash de `process` survenu après `since`.
    public static CrashReport? Latest(string process, DateTime since, string version)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var start = since.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
        var query = new EventLogQuery("Application", PathType.LogName,
            "*[System[Provider[@Name='.NET Runtime'] and EventID=1026 "
            + $"and TimeCreated[@SystemTime>='{start}']]]") { ReverseDirection = true };
        try
        {
            using var reader = new EventLogReader(query);
            while (reader.ReadEvent() is { } entry)
            {
                using (entry)
                {
                    var text = new StringBuilder();
                    foreach (var property in entry.Properties) text.AppendLine(property.Value?.ToString());
                    if (Parse(text.ToString(), process, version, CurrentSystem) is { } report)
                        return report with { Date = entry.TimeCreated ?? DateTime.Now };
                }
            }
        }
        catch (Exception error) when (error is EventLogException or UnauthorizedAccessException) { }
        return null;
    }
}
