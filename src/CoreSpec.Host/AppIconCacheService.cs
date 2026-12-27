using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using CoreSpec.Native;

namespace CoreSpec.Host;

/// <summary>
/// Bounded, asynchronous, zero-handle-leak native PE application icon cache service.
/// - Uses pure Win32 ExtractIconExW on .exe/.dll/.cpl local files (zero Shell COM / STA risk).
/// - Never caches or shares System.Drawing.Bitmap across threads; stores only immutable PNG byte[].
/// - Always pairs ExtractIconExW handles with User32Api.DestroyIcon and local Bitmap.Dispose in finally.
/// - Exposes strictly whitelisted 16-hex SHA-256 icon keys; never accepts arbitrary paths from WebView2.
/// </summary>
public sealed class AppIconCacheService : IDisposable
{
    public const int MaxPngCacheEntries = 256;
    public const int MaxNegativeCacheEntries = 512;
    public const int MaxPathRegistryEntries = 1024;
    private const int ExtractQueueCapacity = 64;
    private const int TargetIconPixels = 32;

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".cpl"
    };

    private readonly Func<string, byte[]?> _extractor;
    private readonly object _cacheLock = new();

    // Bounded LRU: key -> immutable PNG bytes
    private readonly Dictionary<string, LinkedListNode<(string Key, byte[] Png)>> _pngMap = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, byte[] Png)> _pngLru = new();

    // Bounded FIFO negative cache: key -> no custom icon (avoids repeated disk I/O)
    private readonly HashSet<string> _negativeSet = new(StringComparer.Ordinal);
    private readonly Queue<string> _negativeQueue = new();

    // Bounded path whitelist registry: key -> normalized path
    private readonly Dictionary<string, string> _keyToPath = new(StringComparer.Ordinal);
    private readonly Queue<string> _pathQueue = new();

    // Fast path-to-key memo (bounded alongside _keyToPath)
    private readonly ConcurrentDictionary<string, string> _pathToKey = new(StringComparer.OrdinalIgnoreCase);

    // In-flight dedupe
    private readonly ConcurrentDictionary<string, byte> _inFlight = new(StringComparer.Ordinal);

    private readonly Channel<(string Key, string Path)> _extractChannel;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _workerTask;
    private volatile bool _disposed;

    public event Action<IReadOnlyList<string>>? IconsReady;

    public AppIconCacheService() : this(ExtractPeIconPngBytes) { }

    internal AppIconCacheService(Func<string, byte[]?> extractor)
    {
        _extractor = extractor ?? throw new ArgumentNullException(nameof(extractor));
        _extractChannel = Channel.CreateBounded<(string Key, string Path)>(new BoundedChannelOptions(ExtractQueueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });
        _workerTask = Task.Run(() => WorkerLoopAsync(_cts.Token));
    }

    public static bool IsValidIconKey(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length != 16) return false;
        for (int i = 0; i < 16; i++)
        {
            char c = key[i];
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                return false;
        }
        return true;
    }

    public static bool TryNormalizeAllowedLocalPePath(string? rawPath, out string normalizedPath)
    {
        normalizedPath = "";
        if (string.IsNullOrWhiteSpace(rawPath)) return false;
        string trimmed = rawPath.Trim().Trim('"');
        if (trimmed.Length < 5) return false;
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
            return false;
        if (!char.IsLetter(trimmed[0]) || trimmed[1] != ':' || (trimmed[2] != '\\' && trimmed[2] != '/'))
            return false;

        try
        {
            string full = Path.GetFullPath(trimmed);
            string ext = Path.GetExtension(full);
            if (!AllowedExtensions.Contains(ext))
                return false;
            normalizedPath = full;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string ComputeIconKey(string normalizedLowerPath)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedLowerPath));
        return Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    /// <summary>
    /// Fast (<1 us, zero disk I/O) registration and cache lookup for an executable path.
    /// Returns null if the path is ineligible or already negative-cached as having no custom icon.
    /// When not yet cached, enqueues async background extraction and returns the key for later ready-swap.
    /// </summary>
    internal int InFlightCountForTest => _inFlight.Count;

    public string? RegisterAndQuery(string? exePath, out bool isReady)
    {
        isReady = false;
        if (_disposed || !TryNormalizeAllowedLocalPePath(exePath, out string normalized))
            return null;

        if (!_pathToKey.TryGetValue(normalized, out string? key))
        {
            key = ComputeIconKey(normalized.ToLowerInvariant());
            if (_pathToKey.Count >= MaxPathRegistryEntries * 2)
                _pathToKey.Clear();
            _pathToKey[normalized] = key;
        }

        bool needEnqueue = false;
        lock (_cacheLock)
        {
            if (_pngMap.TryGetValue(key, out var node))
            {
                _pngLru.Remove(node);
                _pngLru.AddFirst(node);
                isReady = true;
                return key;
            }
            if (_negativeSet.Contains(key))
            {
                return null;
            }

            if (!_keyToPath.ContainsKey(key))
            {
                _keyToPath[key] = normalized;
                _pathQueue.Enqueue(key);
                while (_pathQueue.Count > MaxPathRegistryEntries)
                {
                    string evicted = _pathQueue.Dequeue();
                    _keyToPath.Remove(evicted);
                }
            }
            needEnqueue = true;
        }

        if (needEnqueue && _inFlight.TryAdd(key, 0))
        {
            if (!_extractChannel.Writer.TryWrite((key, normalized)))
            {
                _inFlight.TryRemove(key, out _);
            }
        }
        return key;
    }

    /// <summary>
    /// Strict read-only lookup for the virtual host endpoint. Never triggers synchronous disk I/O
    /// and never resolves unregistered paths.
    /// </summary>
    public bool TryGetCachedPng(string? key, out byte[]? pngBytes)
    {
        pngBytes = null;
        if (_disposed || !IsValidIconKey(key)) return false;

        lock (_cacheLock)
        {
            if (_pngMap.TryGetValue(key!, out var node))
            {
                _pngLru.Remove(node);
                _pngLru.AddFirst(node);
                pngBytes = node.Value.Png;
                return true;
            }
        }
        return false;
    }

    public IReadOnlyList<string> GetReadyKeysSnapshot()
    {
        lock (_cacheLock)
        {
            if (_pngMap.Count == 0) return Array.Empty<string>();
            var list = new List<string>(_pngMap.Count);
            foreach (var k in _pngMap.Keys) list.Add(k);
            return list;
        }
    }

    private async Task WorkerLoopAsync(CancellationToken ct)
    {
        var readyBatch = new List<string>(16);
        try
        {
            var reader = _extractChannel.Reader;
            while (await reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                readyBatch.Clear();
                while (readyBatch.Count < 24 && reader.TryRead(out var item))
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        bool alreadySettled;
                        lock (_cacheLock)
                        {
                            alreadySettled = _pngMap.ContainsKey(item.Key) || _negativeSet.Contains(item.Key);
                        }
                        if (alreadySettled) continue;

                        byte[]? png = null;
                        try
                        {
                            png = _extractor(item.Path);
                        }
                        catch
                        {
                            png = null;
                        }

                        lock (_cacheLock)
                        {
                            if (png is { Length: > 0 })
                            {
                                StorePngLocked(item.Key, png);
                                readyBatch.Add(item.Key);
                            }
                            else
                            {
                                StoreNegativeLocked(item.Key);
                            }
                        }
                    }
                    finally
                    {
                        _inFlight.TryRemove(item.Key, out _);
                    }
                }

                if (readyBatch.Count > 0 && !ct.IsCancellationRequested)
                {
                    try
                    {
                        IconsReady?.Invoke(readyBatch.ToArray());
                    }
                    catch
                    {
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    private void StorePngLocked(string key, byte[] png)
    {
        if (_pngMap.TryGetValue(key, out var existing))
        {
            _pngLru.Remove(existing);
            _pngMap.Remove(key);
        }
        var node = new LinkedListNode<(string Key, byte[] Png)>((key, png));
        _pngLru.AddFirst(node);
        _pngMap[key] = node;

        while (_pngMap.Count > MaxPngCacheEntries && _pngLru.Last != null)
        {
            var tail = _pngLru.Last;
            _pngLru.RemoveLast();
            _pngMap.Remove(tail.Value.Key);
        }
    }

    private void StoreNegativeLocked(string key)
    {
        if (_negativeSet.Add(key))
        {
            _negativeQueue.Enqueue(key);
            while (_negativeQueue.Count > MaxNegativeCacheEntries)
            {
                string oldest = _negativeQueue.Dequeue();
                _negativeSet.Remove(oldest);
            }
        }
    }

    internal static unsafe byte[]? ExtractPeIconPngBytes(string normalizedPath)
    {
        if (!File.Exists(normalizedPath)) return null;

        // First query icon count: 0 means no embedded custom PE icon -> fall back to clean semantic SVG.
        uint count = Shell32Api.ExtractIconExW(normalizedPath, -1, null, null, 0);
        if (count == 0 || count == uint.MaxValue)
            return null;

        IntPtr hLarge = IntPtr.Zero;
        IntPtr hSmall = IntPtr.Zero;
        try
        {
            uint extracted = Shell32Api.ExtractIconExW(normalizedPath, 0, &hLarge, &hSmall, 1);
            if (extracted == 0 || extracted == uint.MaxValue)
                return null;

            // Prefer 32x32 hLarge so 16px/24px slots stay crisp at 125%-200% DPI; fallback to hSmall.
            IntPtr chosen = hLarge != IntPtr.Zero ? hLarge : hSmall;
            if (chosen == IntPtr.Zero) return null;

            using var icon = Icon.FromHandle(chosen);
            using var rawBmp = icon.ToBitmap();
            if (rawBmp.Width <= 0 || rawBmp.Height <= 0) return null;

            using var outBmp = new Bitmap(TargetIconPixels, TargetIconPixels, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(outBmp))
            {
                g.Clear(Color.Transparent);
                g.CompositingMode = CompositingMode.SourceCopy;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(rawBmp, 0, 0, TargetIconPixels, TargetIconPixels);
            }

            using var ms = new MemoryStream(1024);
            outBmp.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hLarge != IntPtr.Zero) User32Api.DestroyIcon(hLarge);
            if (hSmall != IntPtr.Zero) User32Api.DestroyIcon(hSmall);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _extractChannel.Writer.TryComplete();
        _cts.Cancel();
        try { _workerTask.Wait(1000); } catch { }
        _cts.Dispose();
        lock (_cacheLock)
        {
            _pngMap.Clear();
            _pngLru.Clear();
            _negativeSet.Clear();
            _negativeQueue.Clear();
            _keyToPath.Clear();
            _pathQueue.Clear();
        }
        _pathToKey.Clear();
        _inFlight.Clear();
    }
}
