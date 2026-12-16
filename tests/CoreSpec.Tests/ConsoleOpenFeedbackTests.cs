using CoreSpec.Host;
using Microsoft.Web.WebView2.Core;
using Xunit;

namespace CoreSpec.Tests;

public sealed class ConsoleOpenFeedbackTests
{
    private readonly List<(string Menu, string? Hint)> _presented = new();
    private readonly List<Exception> _logged = new();

    private ConsoleOpenFeedback Create() =>
        new((menu, hint) => _presented.Add((menu, hint)), _logged.Add);

    [Fact]
    public async Task MissingRuntimeExplainsRepairAndSuccessfulRetryClearsTheMenuHint()
    {
        var feedback = Create();
        var failure = new InvalidOperationException("C:\\private", new WebView2RuntimeNotFoundException());
        await feedback.ObserveAsync(() => Task.FromException(failure));
        var notice = Assert.Single(_presented);
        Assert.Contains("重试", notice.Menu);
        Assert.Contains("WebView2", notice.Menu);
        Assert.Contains("安装或修复", notice.Hint);
        Assert.DoesNotContain("private", notice.Hint);
        Assert.Same(failure, Assert.Single(_logged));

        await feedback.ObserveAsync(() => Task.CompletedTask);
        Assert.Equal(2, _presented.Count);
        Assert.Equal(ConsoleOpenFeedback.OpenLabel, _presented[1].Menu);
        Assert.Null(_presented[1].Hint);
    }

    [Fact]
    public async Task SynchronousConstructionFailureIsNotMisreportedAsMissingRuntime()
    {
        await Create().ObserveAsync(() => throw new UnauthorizedAccessException("private details"));
        var notice = Assert.Single(_presented);
        Assert.Contains("重试", notice.Menu);
        Assert.Contains("日志", notice.Hint);
        Assert.DoesNotContain("安装", notice.Hint);
        Assert.DoesNotContain("private", notice.Hint);
    }

    [Fact]
    public async Task OlderFailureCannotOverwriteANewerSuccess()
    {
        var feedback = Create();
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var older = feedback.ObserveAsync(() => pending.Task);
        await feedback.ObserveAsync(() => Task.CompletedTask);
        pending.SetException(new WebView2RuntimeNotFoundException());
        await older;
        Assert.Null(Assert.Single(_presented).Hint);
    }

    [Fact]
    public async Task ShutdownStopsPendingNotificationsAndFutureOpens()
    {
        var feedback = Create();
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempt = feedback.ObserveAsync(() => pending.Task);
        feedback.Close();
        pending.SetException(new InvalidOperationException());
        await attempt;
        bool launched = false;
        await feedback.ObserveAsync(() => { launched = true; return Task.CompletedTask; });
        Assert.False(launched);
        Assert.Empty(_presented);
    }

    [Fact]
    public async Task UnavailableShellDoesNotRethrowOrStartAnotherAttempt()
    {
        int attempts = 0;
        var feedback = new ConsoleOpenFeedback((_, _) => throw new ObjectDisposedException("shell"), _logged.Add);
        await feedback.ObserveAsync(() =>
        {
            attempts++;
            return Task.FromException(new InvalidOperationException());
        });
        Assert.Equal(1, attempts);
        Assert.IsType<InvalidOperationException>(_logged[0]);
        Assert.IsType<ObjectDisposedException>(_logged[1]);
    }
}
