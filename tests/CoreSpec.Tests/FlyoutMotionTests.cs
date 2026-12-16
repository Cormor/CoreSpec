using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using CoreSpec.Host;
using CoreSpec.Native;
using Xunit;
using Xunit.Abstractions;
using static CoreSpec.Tests.FlyoutTestFrames;

namespace CoreSpec.Tests;

[Collection("WinForms UI")]
public sealed class FlyoutMotionTests
{
    private readonly ITestOutputHelper _output;

    public FlyoutMotionTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void ReversalsContinueFromTheVisiblePositionAndNeverNeedCatchUpFrames()
    {
        var motion = new FlyoutMotion();
        long start = (long)int.MaxValue - 20;
        motion.Target("pin", true, start);
        long middle = start + FlyoutMotion.DurationMs / 3;
        var entering = motion.Tracks["pin"];
        Assert.Equal(0f, entering.Intensity(start));
        Assert.InRange(entering.Intensity(middle), 0.2f, 0.4f);
        motion.Target("pin", false, middle);
        var leaving = motion.Tracks["pin"];
        Assert.Equal(entering.Intensity(middle), leaving.Intensity(middle));
        Assert.True(leaving.Intensity(middle + 1) < leaving.Intensity(middle));
        motion.Target("pin", true, middle + 10);
        var reversed = motion.Tracks["pin"];
        Assert.Equal(leaving.Intensity(middle + 10), reversed.Intensity(middle + 10));
        motion.Target("pin", true, middle + 20);
        Assert.Equal(reversed, motion.Tracks["pin"]);
        Assert.True(motion.Complete(start + 5000));
        Assert.Equal(1f, reversed.Intensity(start + 5000));
    }

    private static FlyoutHudForm Open()
    {
        var palette = DesignTokenPaletteLoader.Load(new EmbeddedAssetStore(), "telemetry", "dark", "standard");
        var hud = new FlyoutHudForm(palette) { OffscreenMotionPreference = () => true };
        var screen = SystemInformation.VirtualScreen;
        hud.ShowAtOffscreenForVerification(new Point(screen.Right + 400, screen.Top + 100));
        Application.DoEvents();
        return hud;
    }

    // A fully occluded HWND need not receive WM_PAINT, even after Control.Update().
    // Use the real WinForms invalidation rectangles and invoke the form's production
    // OnPaint directly on an in-memory surface. The surface never creates a handle.
    private sealed class OffscreenCanvas : System.Windows.Forms.Control
    {
        private readonly FlyoutHudForm _hud;
        internal Bitmap Image { get; }

        internal OffscreenCanvas(FlyoutHudForm hud)
        {
            _hud = hud;
            Image = new Bitmap(hud.ClientSize.Width, hud.ClientSize.Height);
            PaintRegion(hud.ClientRectangle);
            hud.Invalidated += PaintInvalidated;
        }

        private void PaintInvalidated(object? sender, InvalidateEventArgs args) =>
            PaintRegion(args.InvalidRect);

        internal void PaintRegion(Rectangle clip)
        {
            using var graphics = Graphics.FromImage(Image);
            graphics.SetClip(clip);
            using var args = new PaintEventArgs(graphics, clip);
            InvokePaint(_hud, args);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _hud.Invalidated -= PaintInvalidated;
                Image.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private static void PumpUntil(Func<bool> done)
    {
        var elapsed = Stopwatch.StartNew();
        while (!done() && elapsed.ElapsedMilliseconds < 2000)
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }
        Assert.True(done(), "No offscreen motion paint or timer did not stop in time.");
    }

    private static void AssertStopped(FlyoutHudForm hud)
    {
        Assert.False(hud.MotionRunning);
        Assert.False(hud.HasMotionScene);
    }

    [Fact]
    public void RealTimerPaintsOnlyLocalFramesThenReleasesTheScene()
    {
        using var hud = Open();
        using var canvas = new OffscreenCanvas(hud);
        Assert.True(hud.Visible);
        AssertStopped(hud);
        var clips = new List<Rectangle>();
        hud.Paint += (_, args) => clips.Add(args.ClipRectangle);
        hud.UpdateHover("pin", false);
        Assert.True(hud.MotionRunning);
        Assert.True(hud.HasMotionScene);
        clips.Clear();
        var before = hud.RepaintRequestCountForTest;
        PumpUntil(() => !hud.MotionRunning);
        AssertStopped(hud);
        Assert.True(hud.MotionPaintCount > 0);
        Assert.Contains(clips, clip => clip.Width < hud.ClientSize.Width / 2 && clip.Height < hud.ClientSize.Height / 2);
        Assert.Equal(before, hud.RepaintRequestCountForTest);
        _output.WriteLine($"Local animation paints: {hud.MotionPaintCount}. Full repaint requests during animation: 0.");
        hud.UpdateHover("pin", false);
        AssertStopped(hud);

        // Interrupt both a hover and a logical switch. Neither action waits for its cue.
        hud.UpdateHover("tile:mem", false);
        string? selected = null;
        hud.SortChanged += key => selected = key;
        hud.SelectRanking("mem");
        hud.SetPinned(true);
        Assert.True(hud.IsPinned);
        Assert.Equal("mem", selected);
        Assert.Equal("mem", hud.ActiveSort);
        Assert.True(hud.HasMotionScene);
        hud.HideHud();
        AssertStopped(hud);
        var paints = hud.MotionPaintCount;
        hud.UpdateHover("close", false);
        Application.DoEvents();
        Assert.Equal(paints, hud.MotionPaintCount);
        AssertStopped(hud);
    }

    [Fact]
    public void PauseAndBothMotionPreferencesSettleImmediatelyEvenMidTransition()
    {
        using var hud = Open();
        using var canvas = new OffscreenCanvas(hud);
        hud.UpdateHover("tile:net", false);
        Assert.True(hud.HasMotionScene);
        hud.SetPaused(true);
        AssertStopped(hud);
        hud.SelectRanking("net");
        Assert.Equal("net", hud.ActiveSort);
        AssertStopped(hud);
        hud.SetPaused(false);
        hud.UpdateHover("pin", false);
        Assert.True(hud.HasMotionScene);
        hud.SetReducedMotion(true);
        hud.SetPinned(true);
        Assert.True(hud.IsPinned);
        AssertStopped(hud);
        hud.SetReducedMotion(false);
        hud.UpdateHover("open_console", false);
        Assert.True(hud.HasMotionScene);
        hud.OffscreenMotionPreference = () => false;
        hud.RefreshSystemMotion();
        hud.UpdateHover("close", false);
        AssertStopped(hud);
        hud.OffscreenMotionPreference = () => true;
        hud.RefreshSystemMotion();
        hud.UpdateHover(null, false);
        Assert.True(hud.HasMotionScene);
        hud.Dispose();
        AssertStopped(hud);
    }

    [Fact]
    public void SamePinnedControlActuallyChangesPixelsAtMidpointAndSettlesAtStaticEndpoint()
    {
        using var hud = Open();
        using var canvas = new OffscreenCanvas(hud);
        long now = 1000;
        hud.TickProvider = () => now;
        hud.SetPinned(true);
        int[] PinPixels()
        {
            canvas.PaintRegion(hud.ClientRectangle);
            var image = canvas.Image;
            var layout = hud.CurrentLayout;
            var pin = layout.HeaderPinButtonRect();
            var pixels = new List<int>();
            for (int y = (int)(pin.Top * layout.RenderScale); y < pin.Bottom * layout.RenderScale; y++)
                for (int x = (int)(pin.Left * layout.RenderScale); x < pin.Right * layout.RenderScale; x++)
                    pixels.Add(image.GetPixel(x, y).ToArgb());
            return pixels.ToArray();
        }

        var start = PinPixels();
        now += FlyoutMotion.DurationMs / 2;
        var middle = PinPixels();
        now += FlyoutMotion.DurationMs / 2;
        var end = PinPixels();
        Assert.NotEqual(start, middle);
        Assert.NotEqual(middle, end);
        hud.SetReducedMotion(true);
        Assert.Equal(end, PinPixels());
        AssertStopped(hud);
    }

    public sealed class IsolatedFocusAttribute : FactAttribute
    {
        public IsolatedFocusAttribute()
        {
            if (Environment.GetEnvironmentVariable("CORESPEC_ISOLATED_HUD_FOCUS") != "1")
                Skip = "Run alone on a non-input Windows desktop with CORESPEC_ISOLATED_HUD_FOCUS=1.";
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("user32.dll")] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetUserObjectInformationW(IntPtr handle, int index, StringBuilder name, int bytes, out int needed);
    [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetFocus();
    [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr SendMessageW(IntPtr hwnd, int msg, IntPtr w, IntPtr l);

    private static void RequireIsolatedDesktop()
    {
        static string NameOf(IntPtr desktop)
        {
            Assert.NotEqual(IntPtr.Zero, desktop);
            var name = new StringBuilder(256);
            Assert.True(GetUserObjectInformationW(desktop, 2 /* UOI_NAME */, name, name.Capacity * 2, out _));
            Assert.NotEmpty(name.ToString());
            return name.ToString();
        }
        string here = NameOf(GetThreadDesktop(Kernel32Api.GetCurrentThreadId()));
        Assert.False(here.Equals("Default", StringComparison.OrdinalIgnoreCase));
        IntPtr input = OpenInputDesktop(0, false, 1 /* DESKTOP_READOBJECTS */);
        try { Assert.False(here.Equals(NameOf(input), StringComparison.OrdinalIgnoreCase)); }
        finally { if (input != IntPtr.Zero) CloseDesktop(input); }
    }

    [IsolatedFocus]
    public void IsolatedPeerKeepsFocusAndIdleHudReleasesMotionResources()
    {
        RequireIsolatedDesktop();
        var screen = SystemInformation.VirtualScreen;
        var origin = new Point(screen.Right + 400, screen.Top + 100);
        using var peer = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
            Location = new Point(screen.Right + 50, screen.Top + 100), Size = new Size(220, 80) };
        using var field = new TextBox();
        peer.Controls.Add(field);
        peer.Show();
        Assert.True(field.Focus());
        Application.DoEvents();
        Assert.Equal(peer.Handle, GetActiveWindow());
        Assert.Equal(field.Handle, GetFocus());
        var foreground = User32Api.GetForegroundWindow();
        _output.WriteLine("Foreground evidence: " + (foreground == IntPtr.Zero ? "unavailable (NULL)"
            : foreground == peer.Handle ? "peer observed" : "not the peer; thread focus only"));

        int losses = 0, activations = 0;
        field.LostFocus += (_, _) => losses++;
        var palette = DesignTokenPaletteLoader.Load(new EmbeddedAssetStore(), "telemetry", "dark", "standard");
        using var hud = new FlyoutHudForm(palette) { OffscreenMotionPreference = () => true };
        hud.Activated += (_, _) => activations++;
        void CheckPeer()
        {
            Assert.Equal(peer.Handle, GetActiveWindow());
            Assert.Equal(field.Handle, GetFocus());
            Assert.Equal(0, losses);
            Assert.Equal(0, activations);
            IntPtr current = User32Api.GetForegroundWindow();
            if (hud.IsHandleCreated) Assert.NotEqual(hud.Handle, current);
            if (foreground == peer.Handle) Assert.Equal(peer.Handle, current);
        }

        CheckPeer();
        hud.ShowAtOffscreenForVerification(origin);
        CheckPeer();
        using var canvas = new OffscreenCanvas(hud);
        long styles = GetWindowLongPtrW(hud.Handle, -20 /* GWL_EXSTYLE */).ToInt64();
        _output.WriteLine($"HUD extended window style: 0x{styles:X}");
        Assert.NotEqual(0L, styles & NativeConstants.WS_EX_NOACTIVATE);
        Assert.NotEqual(0L, styles & NativeConstants.WS_EX_TOPMOST);
        CheckPeer();
        Assert.Equal((IntPtr)NativeConstants.MA_NOACTIVATE, SendMessageW(hud.Handle,
            NativeConstants.WM_MOUSEACTIVATE, hud.Handle, (IntPtr)0x02010001 /* WM_LBUTTONDOWN, HTCLIENT */));
        CheckPeer();

        // Raise the WinForms event directly; no input queue, hardware pointer or TrackMouseEvent.
        var move = typeof(System.Windows.Forms.Control).GetMethod("OnMouseMove",
            BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<Action<MouseEventArgs>>(hud);
        var layout = hud.CurrentLayout;
        var pin = layout.HeaderPinButtonRect();
        void Hover(float x, float y) => move(new MouseEventArgs(MouseButtons.None, 0,
            (int)(x * layout.RenderScale), (int)(y * layout.RenderScale), 0));
        void EnterPin() => Hover(pin.Left + pin.Width / 2, pin.Top + pin.Height / 2);
        EnterPin();
        Assert.Equal(Cursors.Hand, hud.Cursor);
        Assert.True(hud.MotionRunning && hud.HasMotionScene);
        CheckPeer();
        Thread.Sleep(30);
        Hover(45, layout.CoreBoxY + 10);
        Assert.Equal(Cursors.Default, hud.Cursor);
        PumpUntil(() => !hud.MotionRunning);
        AssertStopped(hud);
        CheckPeer();
        EnterPin();
        PumpUntil(() => !hud.MotionRunning);
        AssertStopped(hud);
        Assert.Equal(Cursors.Hand, hud.Cursor);
        int paints = hud.MotionPaintCount, requests = hud.RepaintRequestCountForTest;
        var idle = Stopwatch.StartNew();
        PumpUntil(() => idle.ElapsedMilliseconds >= 300);
        Assert.Equal(paints, hud.MotionPaintCount);
        Assert.Equal(requests, hud.RepaintRequestCountForTest);
        CheckPeer();

        // Two synthetic lifetimes, real ranking, HWND, paint, hover and
        // MouseDown handlers. No physical input or cross-window messaging.
        hud.SetPinned(true);
        hud.SetSortBy("cpu");
        var first = Entry(101, false) with { CpuPct = 60 };
        var second = Entry(102, false) with { CpuPct = 20 };
        var hits = new List<(uint Pid, long Created)>();
        hud.LocateProcessRequested += (pid, ct) => hits.Add((pid, ct));
        var down = typeof(System.Windows.Forms.Control).GetMethod("OnMouseDown",
            BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<Action<MouseEventArgs>>(hud);
        var row = Row(hud);
        void HoldRow() => move(new MouseEventArgs(MouseButtons.None, 0, row.X, row.Y, 0));
        void HitRow() => down(new MouseEventArgs(MouseButtons.Left, 1, row.X, row.Y, 0));
        Deliver(hud, Frame(first, second));
        canvas.PaintRegion(hud.ClientRectangle);
        HoldRow();
        var reordered = Frame(first with { CpuPct = 1 }, second);
        Deliver(hud, reordered);
        canvas.PaintRegion(hud.ClientRectangle);
        HitRow();
        Assert.Equal((first.Pid, first.CreateTime), Assert.Single(hits));
        CheckPeer();
        Hover(45, layout.CoreBoxY + 10);
        canvas.PaintRegion(hud.ClientRectangle);
        HoldRow();
        HitRow();
        Assert.Equal((second.Pid, second.CreateTime), hits[1]);
        CheckPeer();
        Hover(45, layout.CoreBoxY + 10);
        HoldRow();
        Deliver(hud, Frame(first, second with { Key = "102:12346", CreateTime = 12346 }));
        canvas.PaintRegion(hud.ClientRectangle);
        HitRow();
        Assert.Equal(2, hits.Count);
        CheckPeer();
        _output.WriteLine("Row 1: held PID 101 after reorder, then PID 102 after leaving; recycled PID ignored.");
        hud.SetPinned(false);

        void InterruptAndHide()
        {
            hud.HideHud();
            hud.ShowAtOffscreenForVerification(origin);
            EnterPin();
            Assert.True(hud.MotionRunning && hud.HasMotionScene);
            hud.HideHud();
            Application.DoEvents();
            AssertStopped(hud);
            Assert.False(hud.Visible);
            CheckPeer();
        }
        using var self = Process.GetCurrentProcess();
        (int Gdi, int User, int Handles) Resources()
        {
            self.Refresh();
            int gdi = (int)User32Api.GetGuiResources(self.Handle, 0);
            int user = (int)User32Api.GetGuiResources(self.Handle, 1);
            Assert.True(gdi > 0 && user > 0 && self.HandleCount > 0);
            return (gdi, user, self.HandleCount);
        }
        InterruptAndHide();
        _ = Resources();
        InterruptAndHide();
        var before = Resources();
        for (int i = 0; i < 12; i++) InterruptAndHide();
        var after = Resources();
        _output.WriteLine($"Peer active/focus preserved; losses={losses}, HUD activations={activations}; " +
            $"idle 300ms: no animation paints or full requests. 12 interruptions GDI/USER/handles {before} -> {after}.");
        Assert.True(after.Gdi - before.Gdi <= 2 && after.User - before.User <= 2 && after.Handles - before.Handles <= 10);
    }
}
