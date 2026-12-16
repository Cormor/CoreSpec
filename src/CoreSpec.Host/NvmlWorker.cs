using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using CoreSpec.Native;
using Microsoft.Win32.SafeHandles;

namespace CoreSpec.Host;

/// <summary>
/// Some NVML versions leave a large driver mapping after shutdown. Load it
/// only in a disposable copy of this single file when running unelevated.
/// No command line paths, system-wide endpoint or cross-token activation.
/// </summary>
internal sealed class NvmlSession
{
    internal const string Argument = "--nvml-worker";
    private readonly string? _image;
    private readonly byte[]? _initialHash;
    private readonly bool _measure;
    internal string Mode { get; private set; } = "unused";
    internal bool Exited { get; private set; } = true;
    internal int Replies { get; private set; }
    internal int SensorCount { get; private set; }
    internal double PeakWorkerPrivateWsMb { get; private set; }

    internal NvmlSession(bool measure = false)
    {
        _measure = measure;
        (_image, _initialHash) = CaptureWorkerIdentity();
    }

    private static (string?, byte[]?) CaptureWorkerIdentity()
    {
#if CORESPEC_SINGLE_FILE
        if (!IsStandardProcess()) return (null, null);
        try
        {
            var image = Environment.ProcessPath;
            if (image == null || !Path.IsPathFullyQualified(image)) return (null, null);
            using var file = File.OpenRead(image);
            return (image, Fingerprint(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
#endif
        return (null, null);
    }

    internal INvmlSource? Open(CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested) return null;
        Mode = "in-process";
        if (_image != null && _initialHash != null && IsStandardProcess())
        {
            Worker? child = null;
            try
            {
                // Keep the verified image locked against writes and replacement
                // until the child confirms its private channel is ready.
                using var file = File.OpenRead(_image);
                if (CryptographicOperations.FixedTimeEquals(_initialHash, Fingerprint(file)))
                {
                    child = new Worker(this, cancellation);
                    child.Start(_image);
                    Mode = "worker";
                    return child;
                }
                Mode = "image-changed";
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                child?.Dispose();
                Mode = cancellation.IsCancellationRequested ? "cancelled" : "launch-unavailable";
                if (!Exited || cancellation.IsCancellationRequested) return null;
            }
        }
        return cancellation.IsCancellationRequested ? null : NvmlReader.Open();
    }

    internal static byte[] Fingerprint(Stream stream)
    {
        using var sha = SHA256.Create();
        return sha.ComputeHash(stream);
    }

    // An unavailable token query is NOT evidence of an ordinary token.
    internal static unsafe bool IsStandardProcess()
    {
        if (!Advapi32Api.OpenProcessToken(Kernel32Api.GetCurrentProcess(), NativeConstants.TOKEN_QUERY, out var token))
            return false;
        try
        {
            const int TokenElevation = 20;
            uint elevated = 1;
            return Advapi32Api.GetTokenInformation(token, TokenElevation, (IntPtr)(&elevated), sizeof(uint), out uint size)
                && size == sizeof(uint) && elevated == 0;
        }
        finally { Kernel32Api.CloseHandle(token); }
    }

    internal static int Run()
    {
        if (!IsStandardProcess() || !Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        return Serve(input, output, NvmlReader.Open);
    }

    private const byte Hello = 0x43;
    private const byte Read = 1;
    private const int MaxPayload = 32 * 1024;

    internal static int Serve(Stream input, Stream output, Func<INvmlSource?> open)
    {
        try
        {
            // The parent sends Hello only after it has attached the kill job.
            // If it vanishes before attachment, this process is still bounded.
            var first = Task.Run(input.ReadByte);
            if (!first.Wait(5000) || first.Result != Hello) return 2;
            output.WriteByte(Hello);
            output.Flush();
            if (input.ReadByte() != Read) return 0;
            using var reader = open();
            using var writer = new BinaryWriter(output, System.Text.Encoding.UTF8, leaveOpen: true);
            if (reader == null) { writer.Write(0); return 0; }
            do
            {
                byte[] data = JsonSerializer.SerializeToUtf8Bytes(reader.ReadAll());
                if (data.Length > MaxPayload) return 3;
                writer.Write(data.Length);
                writer.Write(data);
                writer.Flush();
            } while (input.ReadByte() == Read);
            return 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return 3; }
    }

    internal static NvmlGpuSnapshot[]? ReadReply(BinaryReader input)
    {
        int length = input.ReadInt32();
        if (length == 0) return null;
        if (length is < 0 or > MaxPayload) throw new InvalidDataException();
        byte[] bytes = input.ReadBytes(length);
        if (bytes.Length != length) throw new EndOfStreamException();
        var reply = JsonSerializer.Deserialize<NvmlGpuSnapshot[]>(bytes);
        if (reply == null || reply.Length > 16 || Array.Exists(reply, r => r == null))
            throw new InvalidDataException();
        return reply;
    }

    private sealed class Worker : INvmlSource
    {
        private readonly NvmlSession _session;
        private readonly CancellationToken _cancellation;
        private readonly SafeFileHandle _job = new(Kernel32Api.CreateJobObjectW(IntPtr.Zero, null), true);
        private Process? _process;
        private Stream? _requests;
        private BinaryReader? _replies;
        private bool _closed;
        private volatile bool _exited;
        private NvmlProcessIdentity _identity;
        NvmlProcessIdentity INvmlSource.Worker => _exited ? default : _identity;

        internal Worker(NvmlSession session, CancellationToken cancellation)
        {
            _session = session;
            _cancellation = cancellation;
        }

        internal void Start(string image)
        {
            var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            limits.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (_job.IsInvalid || !Kernel32Api.SetInformationJobObject(_job.DangerousGetHandle(), 9, ref limits,
                    (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
                throw new InvalidOperationException();
            _cancellation.ThrowIfCancellationRequested();
            _process = Process.Start(new ProcessStartInfo(image, Argument)
            {
                WorkingDirectory = Path.GetDirectoryName(image)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true
            }) ?? throw new InvalidOperationException();
            _session.Exited = false;
            _requests = _process.StandardInput.BaseStream;
            _replies = new BinaryReader(_process.StandardOutput.BaseStream);
            if (!Kernel32Api.AssignProcessToJobObject(_job.DangerousGetHandle(), _process.Handle) ||
                !Kernel32Api.GetProcessTimes(_process.Handle, out var creation, out _, out _, out _) || creation.ToInt64() <= 0)
                throw new InvalidOperationException();
            _identity = new((uint)_process.Id, creation.ToInt64());
            if (Request(Hello, _replies.ReadByte) != Hello) throw new InvalidDataException();
        }

        // Exactly one outstanding read. On timeout or cancellation the owning
        // sampler (never the STA) closes the job, unblocking the pipe reader.
        private T Request<T>(byte command, Func<T> receive)
        {
            _cancellation.ThrowIfCancellationRequested();
            _requests!.WriteByte(command);
            _requests.Flush();
            return Task.Run(receive).WaitAsync(TimeSpan.FromSeconds(2), _cancellation).GetAwaiter().GetResult();
        }

        public IReadOnlyList<NvmlGpuSnapshot> ReadAll()
        {
            if (_closed) return Array.Empty<NvmlGpuSnapshot>();
            try
            {
                var rows = Request(Read, () => ReadReply(_replies!));
                if (rows != null)
                {
                    _session.Replies++;
                    _session.SensorCount = rows.Length;
                    if (_session._measure)
                    {
                        var m = new PROCESS_MEMORY_COUNTERS_EX2 { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX2>() };
                        if (Kernel32Api.K32GetProcessMemoryInfo(_process!.Handle, ref m, m.cb))
                            _session.PeakWorkerPrivateWsMb = Math.Max(_session.PeakWorkerPrivateWsMb, Math.Round(m.PrivateWorkingSetSize / 1048576d, 2));
                    }
                    return rows;
                }
                _session.Mode = "driver-unavailable";
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (!_cancellation.IsCancellationRequested) _session.Mode = "worker-failed";
            }
            Dispose();
            return Array.Empty<NvmlGpuSnapshot>();
        }

        public void Dispose()
        {
            if (_closed) return;
            _closed = true;
            try { _requests?.Dispose(); } catch (IOException) { }
            try { _process?.WaitForExit(350); }
            finally
            {
                _job.Dispose();
                if (_process != null)
                {
                    _session.Exited = _exited = _process.WaitForExit(1000);
                    _process.Dispose();
                }
                _replies?.Dispose();
            }
        }
    }
}
