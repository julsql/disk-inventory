using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Windows;
using DiskCore;

namespace DiskInventory;

internal static class Program
{
    /// Aussi surveillé par l'installeur, qui attend la fermeture de l'app.
    private const string Name = "fr.julsql.disk-inventory";

    private static string PipeName => $"{Name}-{Environment.UserName}";

    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(true, Name, out var first);
        var files = args.Where(File.Exists).Select(Path.GetFullPath).ToList();
        if (!first)
        {
            // Une seule instance : les fichiers ouverts lui sont transmis.
            Forward(files);
            return;
        }
        LanguageSetting.Apply(LanguageSetting.Current());
        var app = new Application();
#pragma warning disable WPF0001 // thème Windows 11, clair ou sombre selon le système
        app.ThemeMode = ThemeMode.System;
#pragma warning restore WPF0001
        var model = new AppModel(app.Dispatcher);
        var window = new MainWindow(model);
        app.SessionEnding += (_, e) => e.Cancel = model.IsBusy;
        window.ContentRendered += async (_, _) =>
        {
            if (args is ["--smoke", var output])
            {
                await Smoke.Run(model, window, output);
                app.Shutdown();
                return;
            }
            files.ForEach(model.ImportInventory);
            if (LastCrash() is { } crash) Dialogs.Crash(model, crash);
            await model.CheckForUpdate(silent: true);
        };
        _ = Listen(model, window);
        app.Run(window);
        if (!window.Restart) return;
        // Libéré avant de relancer, sinon la nouvelle instance se croit en double.
        mutex.ReleaseMutex();
        Process.Start(Environment.ProcessPath!);
    }

    private static void Forward(List<string> files)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            pipe.Connect(3000);
            using var writer = new StreamWriter(pipe);
            foreach (var file in files) writer.WriteLine(file);
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException) { }
    }

    private static async Task Listen(AppModel model, Window window)
    {
        while (true)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(
                    PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                using var reader = new StreamReader(pipe);
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
                while (await reader.ReadLineAsync() is { } file) model.ImportInventory(file);
            }
            catch (IOException) { await Task.Delay(1000); }
        }
    }

    /// Crash survenu depuis le précédent lancement.
    private static CrashReport? LastCrash()
    {
        var path = Path.Combine(Path.GetDirectoryName(Database.DefaultPath)!, "last-launch.txt");
        try
        {
            var previous = File.Exists(path) ? File.ReadAllLines(path) : [];
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllLines(path, [DateTime.UtcNow.ToString("o"), Updater.CurrentVersion]);
            if (previous.Length < 2 || !DateTime.TryParse(
                    previous[0], null, System.Globalization.DateTimeStyles.RoundtripKind, out var since))
                return null;
            return CrashReport.Latest("Inventaire.exe", since, previous[1]);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
}
