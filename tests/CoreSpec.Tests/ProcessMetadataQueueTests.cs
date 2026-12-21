using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class ProcessMetadataQueueTests
{
    private static readonly ProcessMeta Resolved = new("example.exe", "", "", true, 3);

    [Fact]
    public void FullQueueDoesNotClaimRejectedKeyAndNextScanRecoversIt()
    {
        using var release = new ManualResetEventSlim();
        int started = 0;
        using var cache = new ProcessMetadataCache(1, (_, _) =>
        {
            Interlocked.Increment(ref started);
            return release.Wait(15_000) ? Resolved : null;
        }, () => 0);

        try
        {
            // Pin both consumers before filling the only free queue slot.
            cache.GetOrSchedule(101, 1);
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref started) == 1, 5000));
            cache.GetOrSchedule(102, 1);
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref started) == 2, 5000));
            cache.GetOrSchedule(103, 1);
            cache.GetOrSchedule(104, 1);
            Assert.Equal(3, cache.EnqueuedCount);
            Assert.Equal(0, cache.CachedCount);
        }
        finally
        {
            release.Set();
        }

        Assert.True(SpinWait.SpinUntil(() => cache.EnqueuedCount == 0, 5000));
        Assert.Equal(3, cache.CachedCount);
        cache.GetOrSchedule(104, 1);
        Assert.True(SpinWait.SpinUntil(() => cache.EnqueuedCount == 0, 5000));
        Assert.Same(Resolved, cache.GetOrSchedule(104, 1));
        Assert.Equal(4, Volatile.Read(ref started));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailureCoolsDownOnlyThatInstanceAndRetriesOnceOnDemand(bool throws)
    {
        long now = 100;
        int attempts = 0;
        using var cache = new ProcessMetadataCache(8, (_, created) =>
        {
            if (created == 2 || Interlocked.Increment(ref attempts) > 1) return Resolved;
            if (throws) throw new IOException();
            return null;
        }, () => Volatile.Read(ref now));

        cache.GetOrSchedule(101, 1);
        Assert.True(SpinWait.SpinUntil(() => cache.EnqueuedCount == 0, 5000));
        Volatile.Write(ref now, 30_099);
        for (int i = 0; i < 100; i++) Assert.Null(cache.GetOrSchedule(101, 1));
        cache.GetOrSchedule(101, 2);
        Assert.True(SpinWait.SpinUntil(() => cache.EnqueuedCount == 0, 5000));
        Assert.Same(Resolved, cache.GetOrSchedule(101, 2));
        Assert.Equal(1, Volatile.Read(ref attempts));

        Volatile.Write(ref now, 30_100);
        Parallel.For(0, 32, _ => cache.GetOrSchedule(101, 1));
        Assert.True(SpinWait.SpinUntil(() => cache.EnqueuedCount == 0, 5000));
        Assert.Same(Resolved, cache.GetOrSchedule(101, 1));
        Assert.Equal(2, Volatile.Read(ref attempts));
    }

    [Fact]
    public void LazyWorkers_ExitToZeroWhenIdle_And_TryGetCachedNeverEnqueues()
    {
        int calls = 0;
        using var cache = new ProcessMetadataCache(8, (_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Resolved;
        }, () => 0, idleTimeoutMs: 80);

        Assert.Equal(0, cache.ActiveWorkerCount);
        Assert.Null(cache.TryGetCached(201, 1));
        Assert.Equal(0, cache.ActiveWorkerCount);
        Assert.Equal(0, cache.EnqueuedCount);
        Assert.Equal(0, Volatile.Read(ref calls));

        cache.GetOrSchedule(201, 1);
        Assert.True(SpinWait.SpinUntil(() => cache.CachedCount == 1, 5000));
        Assert.Same(Resolved, cache.TryGetCached(201, 1));
        Assert.True(SpinWait.SpinUntil(() => cache.ActiveWorkerCount == 0, 3000));
    }
}
