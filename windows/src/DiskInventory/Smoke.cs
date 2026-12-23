using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DiskCore;

namespace DiskInventory;

/// `Inventaire.exe --smoke <dossier>` (CI) : scanne un petit dossier, affiche chaque vue et en
/// enregistre une image. Une erreur d'affichage fait échouer le processus.
internal static class Smoke
{
    public static async Task Run(AppModel model, MainWindow window, string output)
    {
        Directory.CreateDirectory(output);
        var sample = Directory.CreateTempSubdirectory("inventaire-smoke-").FullName;
        Directory.CreateDirectory(Path.Combine(sample, "photos"));
        foreach (var name in new[] { "a.txt", "copie.txt", @"photos\image.jpg" })
            await File.WriteAllTextAsync(Path.Combine(sample, name), "contenu");

        model.Scan(LocalSource.VolumeFor(sample, "Exemple"), false);
        while (model.IsBusy) await Task.Delay(200);

        for (var index = 0; index < window.Sections.Items.Count; index++)
            await Show(window, index, Path.Combine(output, $"{index}.png"));
        FileList.StartAsTree = false;
        window.Sections.SelectedIndex = 0;
        await Show(window, 1, Path.Combine(output, "liste.png"));

        // L'exemple ne doit pas rester dans l'inventaire.
        foreach (var disk in model.Disks.Where(d => LocalSource.PathOf(d.Uuid) == sample).ToList())
            model.Forget(disk);
        Directory.Delete(sample, true);
    }

    private static async Task Show(MainWindow window, int section, string path)
    {
        window.Sections.SelectedIndex = section;
        await Task.Delay(1500);
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap(
            (int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var context = background.RenderOpen())
            context.DrawRectangle(Brushes.White, null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
        bitmap.Render(background);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        await using var file = File.Create(path);
        encoder.Save(file);
    }
}
