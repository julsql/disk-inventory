using System.Globalization;

namespace DiskCore;

/// Langue choisie dans l'app ; elle s'applique au lancement suivant.
public enum AppLanguage { System, Fr, En }

public static class LanguageSetting
{
    private static string DefaultPath =>
        Path.Combine(Path.GetDirectoryName(Database.DefaultPath)!, "language.txt");

    public static AppLanguage Current(string? path = null)
    {
        try
        {
            return Enum.TryParse<AppLanguage>(File.ReadAllText(path ?? DefaultPath).Trim(), true, out var value)
                && Enum.IsDefined(value) ? value : AppLanguage.System;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return AppLanguage.System;
        }
    }

    public static void Save(AppLanguage language, string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, language.ToString().ToLowerInvariant());
    }

    /// Textes, dates et nombres. À appeler avant de construire l'interface.
    public static void Apply(AppLanguage language)
    {
        if (language == AppLanguage.System) return;
        L10n.English = language == AppLanguage.En;
        var culture = CultureInfo.GetCultureInfo(L10n.English ? "en-US" : "fr-FR");
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = culture;
    }
}
