using System.Diagnostics;
using System.Runtime.InteropServices;
using GlassCoder.Tools.Processes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GlassCoder.Tools.Windows;

/// <summary>
/// The real <see cref="IWindowPlacement"/>, over <c>SetWindowPos</c> (workplan task 86).
/// <para>
/// The first interop in the launch path, and it is here rather than in <c>GlassCoder.Tools</c>
/// beside <see cref="WindowPresence"/> for the reason this project exists: <c>Tools</c> targets
/// <c>net10.0</c> and stays there, and a window manager call in it would be a platform assumption
/// in a library that has none. <see cref="UiAutomationProbe"/>'s own note about needing no interop
/// is still true of the probe - this is a different job, done before the probe starts.
/// </para>
/// <para>
/// <strong>Nothing here throws and nothing here is required.</strong> A window that will not move
/// is a demonstration the operator arranges by hand, not a launch that failed, and the evidence
/// the launch reports does not depend on any of it - the same bargain
/// <see cref="UiAutomationProbe"/> strikes for a control it cannot find.
/// </para>
/// </summary>
public sealed class WindowPlacement : IWindowPlacement
{
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint MonitorDefaultToNearest = 0x00000002;

    private readonly ILogger<WindowPlacement> _logger;

    /// <summary>Creates the placement.</summary>
    /// <param name="logger">Where a window that could not be moved is recorded, and nowhere else.</param>
    public WindowPlacement(ILogger<WindowPlacement>? logger = null) =>
        _logger = logger ?? NullLogger<WindowPlacement>.Instance;

    /// <inheritdoc />
    public bool Centre(int processId, IntPtr anchorWindow)
    {
        if (!OperatingSystem.IsWindows() || anchorWindow == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            IntPtr target = MainWindow(processId);

            // Nothing drawn yet, or nothing a move would help. A maximised window is already
            // wholly on one monitor, and moving it means restore-move-remaximise - three visible
            // frames of stagecraft to fix a case that is not broken.
            if (target == IntPtr.Zero || IsIconic(target) || IsZoomed(target))
            {
                return false;
            }

            if (!GetWindowRect(target, out Rect window) ||
                !GetWindowRect(anchorWindow, out Rect anchor) ||
                !WorkArea(anchorWindow, out Rect work))
            {
                return false;
            }

            ScreenRectangle placed = WindowCentring.Centre(Screen(window), Screen(anchor), Screen(work));

            // No size, no z-order, no activation. The size because the probe's clipping oracle
            // reads this window and a resize would rewrite what it sees; the activation because
            // bringing the window forward is the probe's own job and doing it twice, from two
            // places, is how a window whose bindings commit on focus loss commits twice.
            return SetWindowPos(
                target,
                IntPtr.Zero,
                (int)placed.Left,
                (int)placed.Top,
                0,
                0,
                SwpNoSize | SwpNoZOrder | SwpNoActivate);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException
            or EntryPointNotFoundException or DllNotFoundException)
        {
            _logger.LogDebug(ex, "The launched window could not be placed over the shell");
            return false;
        }
    }

    /// <summary>
    /// The window the launched process is showing.
    /// <para>
    /// <see cref="Process.MainWindowHandle"/>, which is the same handle
    /// <see cref="WindowPresence"/> waits for - so by the time this is called it is known to be
    /// non-zero. The <see cref="Process.Refresh"/> is not optional for the same reason it is not
    /// optional there: without it the handle is whatever it was when the object was created.
    /// </para>
    /// </summary>
    private static IntPtr MainWindow(int processId)
    {
        using Process process = Process.GetProcessById(processId);
        process.Refresh();
        return process.MainWindowHandle;
    }

    /// <summary>
    /// The usable area of the monitor a window is on - the panel less the taskbar, which is what
    /// keeps a centred window's title bar reachable.
    /// </summary>
    private static bool WorkArea(IntPtr window, out Rect area)
    {
        area = default;

        IntPtr monitor = MonitorFromWindow(window, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return false;
        }

        MonitorInfo info = new() { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info))
        {
            return false;
        }

        area = info.Work;
        return true;
    }

    /// <summary>A Win32 rectangle in the seam's own terms - edges to origin and extent.</summary>
    private static ScreenRectangle Screen(Rect rect) =>
        new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr window, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr window);
}
