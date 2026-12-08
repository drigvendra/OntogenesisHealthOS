using System.Text;

namespace HealthOS.Core.Documents;

/// <summary>Binary content storage. Keys are generated internally (tenant/document/version), never from user input.</summary>
public interface IObjectStore
{
    Task PutAsync(string key, Stream content, CancellationToken ct);

    Task<Stream?> OpenReadAsync(string key, CancellationToken ct);
}

public sealed class StorageOptions
{
    /// <summary>"filesystem" (development and single-server deployments). S3-compatible storage is a later deployment task.</summary>
    public string Provider { get; set; } = "filesystem";

    public string FileSystemRoot { get; set; } = ".data/objects";
}

/// <summary>Stores objects as files under a root directory; writes are atomic (temp file + rename).</summary>
public sealed class FileSystemObjectStore(string root) : IObjectStore
{
    private readonly string _root = Path.GetFullPath(root);

    private string PathFor(string key)
    {
        if (key.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(key))
        {
            throw new ArgumentException("Invalid object key.", nameof(key));
        }

        var full = Path.GetFullPath(Path.Combine(_root, key.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(_root, StringComparison.Ordinal) ? full : throw new ArgumentException("Invalid object key.", nameof(key));
    }

    public async Task PutAsync(string key, Stream content, CancellationToken ct)
    {
        var path = PathFor(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path))
        {
            throw new InvalidOperationException("Objects are immutable and cannot be overwritten.");
        }

        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        await using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            await content.CopyToAsync(f, ct).ConfigureAwait(false);
        }

        File.Move(temp, path);
    }

    public Task<Stream?> OpenReadAsync(string key, CancellationToken ct)
    {
        var path = PathFor(key);
        return Task.FromResult<Stream?>(File.Exists(path) ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true) : null);
    }
}

/// <summary>Malware scanning hook. Production deployments must plug in a real scanner (e.g. ClamAV).</summary>
public interface IMalwareScanner
{
    /// <returns>"clean", "infected" or "not-scanned".</returns>
    Task<string> ScanAsync(string filePath, CancellationToken ct);
}

/// <summary>Default when no scanner is configured: records honestly that the file was not scanned.</summary>
public sealed class NoMalwareScanner : IMalwareScanner
{
    public Task<string> ScanAsync(string filePath, CancellationToken ct) => Task.FromResult("not-scanned");
}

/// <summary>
/// Allowed file types by extension, confirmed by the file's actual leading bytes (a renamed executable
/// is rejected). Content type is taken from this table, never from the client.
/// </summary>
public static class FileTypePolicy
{
    private static readonly byte[] Pdf = "%PDF"u8.ToArray();
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] Zip = [0x50, 0x4B, 0x03, 0x04];

    private static readonly Dictionary<string, (string ContentType, Func<byte[], int, bool> Check)> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = ("application/pdf", (b, n) => StartsWith(b, n, Pdf)),
        [".png"] = ("image/png", (b, n) => StartsWith(b, n, Png)),
        [".jpg"] = ("image/jpeg", (b, n) => StartsWith(b, n, Jpeg)),
        [".jpeg"] = ("image/jpeg", (b, n) => StartsWith(b, n, Jpeg)),
        [".docx"] = ("application/vnd.openxmlformats-officedocument.wordprocessingml.document", (b, n) => StartsWith(b, n, Zip)),
        [".xlsx"] = ("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", (b, n) => StartsWith(b, n, Zip)),
        // DICOM files carry "DICM" after a 128-byte preamble (stored and downloadable; not rendered in the browser).
        [".dcm"] = ("application/dicom", (b, n) => n >= 132 && b.AsSpan(128, 4).SequenceEqual("DICM"u8)),
        [".txt"] = ("text/plain", IsText),
        [".md"] = ("text/markdown", IsText),
        [".csv"] = ("text/csv", IsText),
    };

    public static IEnumerable<string> AllowedExtensions => Types.Keys;

    /// <summary>Returns the content type, or null with a reason when the file is not acceptable.</summary>
    public static (string? ContentType, string? Problem) Check(string fileName, byte[] head, int count)
    {
        var ext = Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(ext) || !Types.TryGetValue(ext, out var t))
        {
            return (null, $"File type not allowed. Allowed: {string.Join(", ", Types.Keys)}.");
        }

        return t.Check(head, count) ? (t.ContentType, null) : (null, "The file's content does not match its extension.");
    }

    private static bool StartsWith(byte[] b, int n, byte[] magic) => n >= magic.Length && b.AsSpan(0, magic.Length).SequenceEqual(magic);

    private static bool IsText(byte[] b, int n)
    {
        if (n == 0 || b.AsSpan(0, n).Contains((byte)0))
        {
            return false;
        }

        try
        {
            _ = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(b, 0, TrimIncompleteUtf8(b, n));
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    // The sampled head may cut a multi-byte character; ignore up to 3 trailing continuation bytes.
    private static int TrimIncompleteUtf8(byte[] b, int n)
    {
        var end = n;
        for (var i = 0; i < 3 && end > 0 && (b[end - 1] & 0xC0) == 0x80; i++)
        {
            end--;
        }

        return end > 0 && b[end - 1] >= 0xC0 ? end - 1 : end;
    }
}
