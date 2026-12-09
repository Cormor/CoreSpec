using System.Diagnostics;

namespace CoreSpec.TestTarget;

internal static class Program
{
    private static readonly List<Process> Children = new();

    public static int Main(string[] args)
    {
        // Harmless isolated test target used exclusively by CoreSpec automated tests.
        // Parent test harness binds this process to a KILL_ON_JOB_CLOSE Job Object so it can never leak.
        int spawnChildren = 0;
        int maxRunSeconds = 60;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--children" && i + 1 < args.Length && int.TryParse(args[i + 1], out int c))
            {
                spawnChildren = Math.Clamp(c, 0, 4);
                i++;
            }
            else if (args[i] == "--seconds" && i + 1 < args.Length && int.TryParse(args[i + 1], out int s))
            {
                maxRunSeconds = Math.Clamp(s, 1, 120);
                i++;
            }
        }

        string? exePath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exePath))
        {
            for (int i = 0; i < spawnChildren; i++)
            {
                var psi = new ProcessStartInfo(exePath)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true
                };
                psi.ArgumentList.Add("--children");
                psi.ArgumentList.Add("0");
                psi.ArgumentList.Add("--seconds");
                psi.ArgumentList.Add(maxRunSeconds.ToString());
                var child = Process.Start(psi);
                if (child != null)
                {
                    Children.Add(child);
                }
            }
        }

        // Emit machine-readable ready line: READY <pid> <childPid1,childPid2,...>
        Console.WriteLine($"READY {Environment.ProcessId} {string.Join(',', Children.Select(p => p.Id))}");
        Console.Out.Flush();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(maxRunSeconds));
        try
        {
            // Keep process alive cleanly without spinning CPU
            var readTask = Task.Run(() =>
            {
                while (!cts.IsCancellationRequested)
                {
                    string? line = Console.ReadLine();
                    if (line == null || line.Trim().Equals("EXIT", StringComparison.OrdinalIgnoreCase))
                    {
                        cts.Cancel();
                        break;
                    }
                }
            });

            cts.Token.WaitHandle.WaitOne();
            _ = readTask;
        }
        finally
        {
            foreach (var child in Children)
            {
                try
                {
                    if (!child.HasExited)
                        child.Kill();
                }
                catch
                {
                }
                child.Dispose();
            }
        }

        return 0;
    }
}
