using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace VibeCast.Shelf;

internal enum RunPhase { Starting, Playing, Ended, Failed }

/// <summary>Decides when to step aside for a game and when to come back. Apart from Windows, so that it can be tried without a game.</summary>
/// <param name="visit">Not a game but the window of another program. It ends when that window is left, or when nothing is alive any more.</param>
internal sealed class RunSteps(long begun, bool visit = false)
{
    /// <summary>Another window has to be in front so long. A splash that flashes by is no reason.</summary>
    public const int AsideMs = 1000;
    /// <summary>Some games end and start again, as launchers do.</summary>
    public const int GoneMs = 2500;
    /// <summary>So long nothing at all may happen. Not counted while another window is in front, which may be asking something.</summary>
    public const int WaitMs = 120_000, LongestMs = 20 * 60_000;

    private readonly long _begun = begun;
    private long _other = -1, _gone = -1, _quiet = begun;
    public RunPhase Phase { get; private set; } = RunPhase.Starting;
    public long PlayingSince { get; private set; }
    public long LastAlive { get; private set; }

    /// <param name="other">A window of another program is in front.</param>
    /// <param name="aside">VibeCast has stepped aside already.</param>
    /// <returns>Whether to step aside now.</returns>
    public bool Next(long now, bool alive, bool other, bool aside)
    {
        if (visit) return Visit(now, alive, other, aside);
        if (alive)
        {
            if (Phase == RunPhase.Starting) (Phase, PlayingSince) = (RunPhase.Playing, now);
            (LastAlive, _gone) = (now, -1);
        }
        else if (Phase == RunPhase.Playing)
        {
            if (_gone < 0) _gone = now;
            if (now - _gone >= GoneMs) { Phase = RunPhase.Ended; return false; }
        }
        else if (Phase == RunPhase.Starting)
        {
            if (other) _quiet = now;
            if (now - _quiet >= WaitMs || now - _begun >= LongestMs) { Phase = RunPhase.Failed; return false; }
        }
        if (!other) { _other = -1; return false; }
        if (_other < 0) _other = now;
        return !aside && now - _other >= AsideMs;
    }

    private bool Visit(long now, bool alive, bool other, bool aside)
    {
        if (!alive) { (Phase, LastAlive) = (RunPhase.Ended, now); return false; }
        if (Phase == RunPhase.Starting)
        {
            if (!other) { _other = -1; if (now - _begun >= OpenMs) Phase = RunPhase.Failed; return false; }
            if (_other < 0) _other = now;
            if (now - _other < AsideMs) return false;
            (Phase, PlayingSince) = (RunPhase.Playing, now);
            return !aside;
        }
        // From one window to the next, nothing is in front for a moment.
        if (other) { _gone = -1; return false; }
        if (_gone < 0) _gone = now;
        if (now - _gone >= LeftMs) (Phase, LastAlive) = (RunPhase.Ended, now);
        return false;
    }
    public const int OpenMs = 40_000, LeftMs = 1500;
}

/// <summary>
/// Steps aside for another program, and comes back. VibeCast is minimized then, because so it draws nothing, reads no controller, and leaves the
/// buttons of remotes to the other. Its Home button still brings it back.
/// </summary>
internal sealed class Stand(IPluginHost host)
{
    /// <summary>A test run, which never takes the keyboard from whoever uses the PC.</summary>
    public static readonly bool Quiet = Environment.GetEnvironmentVariable("VIBECAST_WINDOW") is { Length: > 0 };
    private readonly DispatcherTimer _again = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private WindowState _was = host.Window.WindowState;
    private int _tries;
    private bool _ready;

    public bool Aside => host.Window.WindowState == WindowState.Minimized;

    public void StepAside()
    {
        _again.Stop();
        if (Aside) return;
        _was = host.Window.WindowState;
        host.Window.WindowState = WindowState.Minimized;
    }

    /// <summary>Back to the front. Windows does not always allow that at the first try.</summary>
    public void ComeBack()
    {
        if (!_ready) _again.Tick += (_, _) => Try();
        (_ready, _tries) = (true, 0);
        if (Aside) host.Window.WindowState = _was;
        if (Quiet) return;
        Try();
        _again.Start();
    }

    private void Try()
    {
        var w = host.Window;
        if (Aside || ++_tries > 8 || w.IsActive && !Front().Other) { _again.Stop(); return; }
        // Windows lets a program come to the front when it was the last one somebody used. Moving the mouse there and back counts as that.
        mouse_event(1, 1, 0, 0, 0);
        mouse_event(1, -1, 0, 0, 0);
        w.Activate();
        SetForegroundWindow(new WindowInteropHelper(w).Handle);
    }

    public void Stop() => _again.Stop();

    /// <summary>To a window that was in front before.</summary>
    public void GiveWay(nint window)
    {
        if (Quiet) return;
        if (window != 0 && IsWindow(window))
        {
            if (IsIconic(window)) ShowWindow(window, 9);
            SetForegroundWindow(window);
        }
        StepAside(); // Without a known window, Windows shows the one that was in front before.
    }

    /// <summary>The window in front, and whether it is one of another program. The desktop and the taskbar are not.</summary>
    public static (nint Window, bool Other) Front()
    {
        var w = GetForegroundWindow();
        if (w == 0 || GetWindowThreadProcessId(w, out var id) == 0 || id == Environment.ProcessId) return (w, false);
        var name = new StringBuilder(64);
        _ = GetClassNameW(w, name, name.Capacity);
        return (w, name.ToString() is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "XamlExplorerHostIslandWindow" or "ForegroundStaging"));
    }

    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, StringBuilder name, int size);
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] private static extern bool ShowWindow(nint window, int how);
    [DllImport("user32")] private static extern bool IsIconic(nint window);
    [DllImport("user32")] private static extern bool IsWindow(nint window);
    [DllImport("user32")] private static extern void mouse_event(uint flags, int x, int y, uint data, nint extra);
}

/// <summary>One game while it runs, or a visit to the window of another program.</summary>
internal sealed class GameRun : IDisposable
{
    private readonly IPluginHost _host;
    private readonly Func<bool> _alive;
    private readonly Action<TimeSpan>? _ended;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly RunSteps _steps;
    private readonly Stand _stand;
    private bool _asking;
    private nint _window;

    public ShelfGame Game { get; }
    /// <summary>What is being visited, when it isn't a game. Then "alive" says that there is still something to do there.</summary>
    public string? Place { get; }
    public RunPhase Phase { get; private set; }
    public string? Why { get; private set; }
    public bool Over => Phase is RunPhase.Ended or RunPhase.Failed;
    public event Action? Changed;

    public GameRun(IPluginHost host, ShelfGame game, Func<bool> alive, Action<TimeSpan>? ended, string? place = null)
    {
        (_host, Game, _alive, _ended, _steps, _stand, Place) = (host, game, alive, ended, new RunSteps(Environment.TickCount64, place is not null), new Stand(host), place);
        _tick.Tick += (_, _) => Look();
    }

    public void Begin() => _tick.Start();

    public void Fail(string why)
    {
        if (Over) return;
        (Phase, Why) = (RunPhase.Failed, why);
        _tick.Stop();
        Changed?.Invoke();
    }

    private async void Look()
    {
        if (_asking) return;
        _asking = true;
        bool alive;
        try { alive = await Task.Run(_alive); }
        catch (Exception e) { _host.Log($"can't see whether {Place ?? Game.Title} runs: {e.Message}"); alive = false; }
        _asking = false;
        if (Over || !_tick.IsEnabled) return;
        var (front, other) = Stand.Front();
        if (other && (alive || _window == 0)) _window = front;
        if (_steps.Next(Environment.TickCount64, alive, other, _stand.Aside)) _stand.StepAside();
        if (_steps.Phase == Phase) return;
        Phase = _steps.Phase;
        if (Phase == RunPhase.Failed) Why = Place is null ? "It may be waiting for something in a window of its own." : "Its window did not open.";
        if (Over)
        {
            _tick.Stop();
            if (Phase == RunPhase.Ended) _ended?.Invoke(TimeSpan.FromMilliseconds(Math.Max(0, _steps.LastAlive - _steps.PlayingSince)));
            _stand.ComeBack();
        }
        Changed?.Invoke();
    }

    /// <summary>To the game, which has gone on running while VibeCast was in front.</summary>
    public void Return() { if (!Over) _stand.GiveWay(_window); }

    public void Dispose()
    {
        _tick.Stop();
        _stand.Stop();
    }
}

/// <summary>Finds what runs, for games whose first process ends early.</summary>
internal static class Processes
{
    /// <summary>Whether any program in this folder, or a folder inside it, runs.</summary>
    public static bool Under(string folder)
    {
        var start = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(folder)) + "\\";
        return Any(h =>
        {
            var name = new StringBuilder(1024);
            var size = name.Capacity;
            return QueryFullProcessImageNameW(h, 0, name, ref size) && name.ToString().StartsWith(start, StringComparison.OrdinalIgnoreCase);
        });
    }

    /// <summary>Whether any program of this package runs, such as Microsoft.Game_8wekyb3d8bbwe.</summary>
    public static bool Of(string packageFamily) => Any(h =>
    {
        var name = new StringBuilder(256);
        var size = name.Capacity;
        return GetPackageFamilyName(h, ref size, name) == 0 && string.Equals(name.ToString(), packageFamily, StringComparison.OrdinalIgnoreCase);
    });

    private static bool Any(Func<nint, bool> is_)
    {
        var all = Process.GetProcesses();
        try
        {
            foreach (var p in all)
            {
                if (p.Id <= 4) continue;
                var h = OpenProcess(0x1000, false, p.Id); // Only enough to ask for its name, which works for programs with more rights too.
                if (h == 0) continue;
                try { if (is_(h)) return true; }
                finally { CloseHandle(h); }
            }
            return false;
        }
        finally { foreach (var p in all) p.Dispose(); }
    }

    [DllImport("kernel32")] private static extern nint OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(nint process, uint flags, StringBuilder name, ref int size);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern int GetPackageFamilyName(nint process, ref int size, StringBuilder name);
}
