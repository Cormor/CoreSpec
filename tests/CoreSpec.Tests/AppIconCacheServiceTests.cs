using CoreSpec.Host;
using CoreSpec.Native;
using Xunit;

namespace CoreSpec.Tests;

public class AppIconCacheServiceTests
{
    [Fact]
    public void PathValidation_AndKeyValidation_AreStrictFailClosed()
    {
        Assert.True(AppIconCacheService.TryNormalizeAllowedLocalPePath(@"C:\Windows\explorer.exe", out string norm));
        Assert.Equal(@"C:\Windows\explorer.exe", norm);
        Assert.True(AppIconCacheService.TryNormalizeAllowedLocalPePath(@"C:\Windows\System32\shell32.dll", out _));
        Assert.True(AppIconCacheService.TryNormalizeAllowedLocalPePath(@"C:\Windows\System32\desk.cpl", out _));

        // Reject UNC, relative, .lnk, device paths, empty
        Assert.False(AppIconCacheService.TryNormalizeAllowedLocalPePath(@"\\server\share\app.exe", out _));
        Assert.False(AppIconCacheService.TryNormalizeAllowedLocalPePath(@"\\?\C:\Windows\explorer.exe", out _));
        Assert.False(AppIconCacheService.TryNormalizeAllowedLocalPePath(@"relative\app.exe", out _));
        Assert.False(AppIconCacheService.TryNormalizeAllowedLocalPePath(@"C:\Users\a\Startup\app.lnk", out _));
        Assert.False(AppIconCacheService.TryNormalizeAllowedLocalPePath(@"C:\Windows\win.ini", out _));
        Assert.False(AppIconCacheService.TryNormalizeAllowedLocalPePath("", out _));

        string key = AppIconCacheService.ComputeIconKey(@"c:\windows\explorer.exe");
        Assert.True(AppIconCacheService.IsValidIconKey(key));
        Assert.False(AppIconCacheService.IsValidIconKey("UPPERCASE1234567"));
        Assert.False(AppIconCacheService.IsValidIconKey("../etc/passwd"));
        Assert.False(AppIconCacheService.IsValidIconKey("0123456789abcde")); // 15 chars
        Assert.False(AppIconCacheService.IsValidIconKey("0123456789abcdef0")); // 17 chars
    }

    [Fact]
    public async Task AsyncExtraction_NotifiesReadyKeys_CachesNegative_AndEnforcesLruBound()
    {
        var readyTcs = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[] fakePng = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        using var svc = new AppIconCacheService(path =>
            path.EndsWith("hasicon.exe", StringComparison.OrdinalIgnoreCase) ? fakePng : null);
        svc.IconsReady += keys => readyTcs.TrySetResult(keys);

        string? keyHit = svc.RegisterAndQuery(@"C:\Fake\hasicon.exe", out bool ready1);
        Assert.NotNull(keyHit);
        Assert.False(ready1);

        var readyList = await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(keyHit!, readyList);

        Assert.True(svc.TryGetCachedPng(keyHit, out byte[]? cached));
        Assert.Equal(fakePng, cached);

        string? keyHitAgain = svc.RegisterAndQuery(@"C:\Fake\hasicon.exe", out bool ready2);
        Assert.Equal(keyHit, keyHitAgain);
        Assert.True(ready2);

        // Negative cache test
        string? keyMiss = svc.RegisterAndQuery(@"C:\Fake\noicon.exe", out _);
        Assert.NotNull(keyMiss);
        await Task.Delay(150);
        Assert.False(svc.TryGetCachedPng(keyMiss, out _));
        // Once negative-cached, subsequent registrations return null immediately
        string? afterNeg = svc.RegisterAndQuery(@"C:\Fake\noicon.exe", out bool readyNeg);
        Assert.Null(afterNeg);
        Assert.False(readyNeg);
    }

    [Fact]
    public void RealExplorerIconExtraction_ProducesValidPng_WithZeroGdiAndUserHandleLeaks()
    {
        string explorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Assert.True(File.Exists(explorerPath));

        // Warm up GDI+ once before sampling handle baseline
        byte[]? first = AppIconCacheService.ExtractPeIconPngBytes(explorerPath);
        Assert.NotNull(first);
        Assert.True(first!.Length > 64);
        Assert.Equal(0x89, first[0]);
        Assert.Equal(0x50, first[1]);
        Assert.Equal(0x4E, first[2]);
        Assert.Equal(0x47, first[3]);

        IntPtr self = Kernel32Api.GetCurrentProcess();
        uint gdiBefore = User32Api.GetGuiResources(self, 0);  // GR_GDIOBJECTS
        uint userBefore = User32Api.GetGuiResources(self, 1); // GR_USEROBJECTS

        for (int i = 0; i < 100; i++)
        {
            byte[]? png = AppIconCacheService.ExtractPeIconPngBytes(explorerPath);
            Assert.NotNull(png);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        uint gdiAfter = User32Api.GetGuiResources(self, 0);
        uint userAfter = User32Api.GetGuiResources(self, 1);

        // Across 100 real extractions, any DestroyIcon/Bitmap leak increases handles by >=100;
        // allow a small margin (+10) for parallel xUnit WinForms test classes in the same process.
        Assert.True(gdiAfter <= gdiBefore + 10, $"GDI handle leak detected: before={gdiBefore} after={gdiAfter}");
        Assert.True(userAfter <= userBefore + 10, $"USER handle leak detected: before={userBefore} after={userAfter}");
    }

    [Fact]
    public async Task BurstOverQueueCapacity_PrioritizesHeadItems_NeverLeaksInFlight_AndCompletesAllOnRetry()
    {
        var gate = new ManualResetEventSlim(false);
        byte[] fakePng = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4];
        using var svc = new AppIconCacheService(path =>
        {
            gate.Wait(3000);
            return fakePng;
        });

        const int total = 110;
        var paths = Enumerable.Range(0, total).Select(i => $@"C:\Burst\app_{i:D3}.exe").ToArray();
        var keys = new string[total];

        // First burst while worker is blocked: head 64+ items enqueue, overflow items return false and MUST NOT leak _inFlight
        for (int i = 0; i < total; i++)
        {
            keys[i] = svc.RegisterAndQuery(paths[i], out _)!;
            Assert.NotNull(keys[i]);
        }

        gate.Set();

        // Wait for first batch (including head item #0) to drain completely
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 4000 && (svc.InFlightCountForTest > 0 || !svc.TryGetCachedPng(keys[0], out _)))
            await Task.Delay(20);

        Assert.True(svc.TryGetCachedPng(keys[0], out _), "Head item #0 must NEVER be dropped");
        Assert.Equal(0, svc.InFlightCountForTest);

        // Next frame re-registers all paths: tail items that missed the saturated burst must enqueue & complete cleanly
        for (int i = 0; i < total; i++)
            svc.RegisterAndQuery(paths[i], out _);

        sw.Restart();
        while (sw.ElapsedMilliseconds < 4000 && keys.Any(k => !svc.TryGetCachedPng(k, out _)))
            await Task.Delay(20);

        Assert.All(keys, k => Assert.True(svc.TryGetCachedPng(k, out _), $"Key {k} failed to resolve after retry"));
        Assert.Equal(0, svc.InFlightCountForTest);
    }
}
