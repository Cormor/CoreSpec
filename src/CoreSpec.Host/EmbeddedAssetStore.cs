using System.Reflection;
using System.Text;

namespace CoreSpec.Host;

/// <summary>
/// Normalized reader for EmbeddedResource UI & design-token assets.
/// Handles Windows MSBuild backslash separators transparently.
/// </summary>
public sealed class EmbeddedAssetStore
{
    private readonly Assembly _assembly;
    private readonly Dictionary<string, string> _pathToResourceName = new(StringComparer.OrdinalIgnoreCase);

    public EmbeddedAssetStore(Assembly? assembly = null)
    {
        _assembly = assembly ?? Assembly.GetExecutingAssembly();
        foreach (string resName in _assembly.GetManifestResourceNames())
        {
            string normalized = resName.Replace('\\', '/');
            if (normalized.StartsWith("ui/", StringComparison.OrdinalIgnoreCase))
            {
                string rel = normalized["ui/".Length..];
                _pathToResourceName[rel] = resName;
            }
        }
    }

    public int AssetCount => _pathToResourceName.Count;

    public bool TryOpenStream(string relativePath, out Stream? stream, out string contentType)
    {
        stream = null;
        contentType = "application/octet-stream";

        string key = (relativePath ?? "").TrimStart('/').Replace('\\', '/');
        if (string.IsNullOrEmpty(key)) key = "index.html";

        if (!_pathToResourceName.TryGetValue(key, out string? resName))
            return false;

        stream = _assembly.GetManifestResourceStream(resName);
        if (stream == null)
            return false;

        contentType = GetMimeType(key);
        return true;
    }

    public bool TryReadBytes(string relativePath, out byte[] data, out string contentType)
    {
        data = Array.Empty<byte>();
        contentType = "application/octet-stream";

        string key = (relativePath ?? "").TrimStart('/').Replace('\\', '/');
        if (string.IsNullOrEmpty(key)) key = "index.html";

        if (!_pathToResourceName.TryGetValue(key, out string? resName))
            return false;

        using Stream? stream = _assembly.GetManifestResourceStream(resName);
        if (stream == null) return false;

        using var ms = new MemoryStream((int)Math.Min(stream.Length, 16 * 1024 * 1024));
        stream.CopyTo(ms);
        data = ms.ToArray();
        contentType = GetMimeType(key);
        return true;
    }

    public string? ReadUtf8(string relativePath)
    {
        return TryReadBytes(relativePath, out byte[] data, out _)
            ? Encoding.UTF8.GetString(data)
            : null;
    }

    private static string GetMimeType(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".html" or ".htm" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" or ".mjs" => "application/javascript; charset=utf-8",
            ".json" => "application/json; charset=utf-8",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".ico" => "image/x-icon",
            ".txt" => "text/plain; charset=utf-8",
            ".woff2" => "font/woff2",
            _ => "application/octet-stream"
        };
    }
}
