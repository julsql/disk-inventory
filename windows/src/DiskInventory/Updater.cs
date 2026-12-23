using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using DiskCore;
using static DiskCore.L10n;

namespace DiskInventory;

/// Mise à jour depuis les releases GitHub. L'installeur doit avoir l'empreinte annoncée par
/// GitHub et, si l'app est signée, la même signature.
internal static class Updater
{
    private const string Latest = "https://api.github.com/repos/julsql/disk-inventory/releases/latest";

    public static string CurrentVersion =>
        typeof(Updater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion.Split('+')[0] ?? "0";

    /// Installée par l'installeur (et non lancée depuis un dossier de build).
    public static bool IsInstalled => File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    private static HttpClient Client()
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DiskInventory"); // exigé par GitHub
        return client;
    }

    /// null s'il n'y a aucune release pour Windows.
    public static async Task<Release?> FetchLatest()
    {
        using var client = Client();
        using var response = await client.GetAsync(Latest);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode)
            throw new DiskException(Tr("GitHub a répondu %@.", (int)response.StatusCode));
        return Release.Parse(await response.Content.ReadAsStringAsync());
    }

    /// Lance l'installeur, qui remplace l'app puis la relance.
    public static async Task Install(Release release)
    {
        var work = Directory.CreateTempSubdirectory("inventaire-maj-").FullName;
        var setup = Path.Combine(work, $"Inventaire-setup.exe");
        using (var client = Client())
        await using (var download = await client.GetStreamAsync(release.Asset))
        await using (var file = File.Create(setup))
            await download.CopyToAsync(file);

        await using (var file = File.OpenRead(setup))
        {
            if (Convert.ToHexStringLower(await SHA256.HashDataAsync(file)) != release.Sha256)
                throw new DiskException(Tr("La mise à jour est corrompue ou incomplète."));
        }
        if (Signer(Environment.ProcessPath!) is { } signer
            && (Signer(setup) != signer || !IsTrusted(setup)))
            throw new DiskException(Tr("La signature de la mise à jour est invalide."));
        var version = FileVersionInfo.GetVersionInfo(setup).ProductVersion?.Trim();
        if (version == null || !Release.IsNewer(version, CurrentVersion))
            throw new DiskException(Tr("La version téléchargée n'est pas plus récente."));

        Process.Start(new ProcessStartInfo(setup)
        {
            UseShellExecute = true,
            ArgumentList = { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" },
        });
        Application.Current.Shutdown();
    }

    /// null pour un fichier non signé.
    private static string? Signer(string path)
    {
        try
        {
#pragma warning disable SYSLIB0057 // seul moyen de lire le certificat Authenticode d'un .exe
            using var certificate = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            return certificate.Subject;
        }
        catch (CryptographicException) { return null; }
    }

    private static bool IsTrusted(string path)
    {
        var file = new FileInfoData { Size = Marshal.SizeOf<FileInfoData>(), Path = path };
        var pointer = Marshal.AllocHGlobal(file.Size);
        try
        {
            Marshal.StructureToPtr(file, pointer, false);
            var data = new TrustData
            {
                Size = Marshal.SizeOf<TrustData>(), UiChoice = 2 /* aucune fenêtre */,
                UnionChoice = 1 /* fichier */, File = pointer,
            };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            return WinVerifyTrust(-1, ref action, ref data) == 0;
        }
        finally
        {
            Marshal.DestroyStructure<FileInfoData>(pointer);
            Marshal.FreeHGlobal(pointer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfoData
    {
        public int Size;
        [MarshalAs(UnmanagedType.LPWStr)] public string Path;
        public nint Handle, KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public int Size;
        public nint PolicyCallback, SipClient;
        public int UiChoice, RevocationChecks, UnionChoice;
        public nint File;
        public int StateAction;
        public nint StateData, UrlReference;
        public int ProviderFlags, UiContext;
        public nint SignatureSettings;
    }

    [DllImport("wintrust.dll")]
    private static extern int WinVerifyTrust(nint window, ref Guid action, ref TrustData data);
}
