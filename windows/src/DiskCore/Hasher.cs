using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace DiskCore;

internal static class FileHasher
{
    public const int ChunkSize = 4 * 1024 * 1024;
    private const FileOptions NoBuffering = (FileOptions)0x20000000;

    /// SHA-256 en flux, sans passer par le cache disque sous Windows (la relecture d'une copie
    /// doit venir du disque).
    public static string Sha256(
        string path, CancellationToken token = default, Action<int>? onRead = null)
    {
        if (OperatingSystem.IsWindows())
        {
            var reported = 0L;
            try { return Hash(path, NoBuffering, token, n => { reported += n; onRead?.Invoke(n); }); }
            // Certains partages réseau refusent la lecture directe.
            catch (IOException) when (reported == 0) { }
        }
        return Hash(path, FileOptions.SequentialScan, token, onRead);
    }

    private static unsafe string Hash(
        string path, FileOptions options, CancellationToken token, Action<int>? onRead)
    {
        using var handle = File.OpenHandle(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, options);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // La lecture directe exige un tampon aligné sur les secteurs.
        var buffer = NativeMemory.AlignedAlloc(ChunkSize, 4096);
        try
        {
            var span = new Span<byte>(buffer, ChunkSize);
            long offset = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var count = RandomAccess.Read(handle, span, offset);
                if (count == 0) break;
                hash.AppendData(span[..count]);
                offset += count;
                onRead?.Invoke(count);
                // Fin atteinte : un nouvel appel serait à une position non alignée.
                if (options == NoBuffering && count % 4096 != 0) break;
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        finally { NativeMemory.AlignedFree(buffer); }
    }
}
