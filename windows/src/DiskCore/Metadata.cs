using System.Text.RegularExpressions;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;

namespace DiskCore;

internal sealed record MediaMetadata
{
    public string? TakenAt { get; set; }
    public string? Camera { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public double? Duration { get; set; }
    public string? Codec { get; set; }

    public static readonly HashSet<string> Images =
    [
        "jpg", "jpeg", "png", "heic", "heif", "tif", "tiff", "gif", "bmp", "webp",
        "dng", "cr2", "cr3", "nef", "arw", "raf", "orf", "rw2",
    ];
    private static readonly HashSet<string> AudioVideo =
    [
        "mov", "mp4", "m4v", "avi", "3gp", "mts", "m2ts", "mp3", "m4a", "wav", "aac", "aiff",
        "flac",
    ];

    /// Un fichier illisible par ces bibliothèques n'a simplement pas de métadonnées.
    public static MediaMetadata Read(string path)
    {
        var ext = TypeFilter.FormatOf(path);
        var result = new MediaMetadata();
        try
        {
            if (Images.Contains(ext)) result.ReadImage(path);
            else if (AudioVideo.Contains(ext)) result.ReadMedia(path);
        }
        catch (Exception) { }
        return result;
    }

    private void ReadImage(string path)
    {
        var directories = ImageMetadataReader.ReadMetadata(path);
        var exif = directories.OfType<ExifSubIfdDirectory>().FirstOrDefault();
        TakenAt = exif?.GetString(ExifDirectoryBase.TagDateTimeOriginal);
        var tiff = directories.OfType<ExifIfd0Directory>().FirstOrDefault();
        var camera = string.Join(" ", new[]
        {
            tiff?.GetString(ExifDirectoryBase.TagMake), tiff?.GetString(ExifDirectoryBase.TagModel),
        }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()));
        Camera = camera.Length == 0 ? null : camera;
        if (directories.OfType<GpsDirectory>().FirstOrDefault()?.GetGeoLocation() is { } place)
            (Latitude, Longitude) = (place.Latitude, place.Longitude);

        // Les dimensions sont dans un répertoire propre à chaque format.
        foreach (var directory in directories.Where(d => !d.Name.Contains("Thumbnail")))
        {
            int? Tag(string name) =>
                directory.Tags.FirstOrDefault(t => t.Name == name) is { } tag
                && directory.TryGetInt32(tag.Type, out var value) ? value : null;
            var (width, height) = (Tag("Image Width"), Tag("Image Height"));
            if (width * height > (Width ?? 0) * (Height ?? 0)) (Width, Height) = (width, height);
        }
    }

    private void ReadMedia(string path)
    {
        using var file = TagLib.File.Create(path);
        var properties = file.Properties;
        if (properties == null) return;
        if (properties.Duration > TimeSpan.Zero) Duration = properties.Duration.TotalSeconds;
        if (properties.VideoWidth > 0)
            (Width, Height) = (properties.VideoWidth, properties.VideoHeight);
        var codec = properties.Codecs.FirstOrDefault(c => c is TagLib.IVideoCodec)
            ?? properties.Codecs.FirstOrDefault();
        if (codec?.Description is { Length: > 0 } description)
        {
            var fourcc = Regex.Match(description, @"\(([^()]{3,4})\)");
            Codec = fourcc.Success ? fourcc.Groups[1].Value : description;
        }
    }
}
