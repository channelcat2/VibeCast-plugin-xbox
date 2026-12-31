using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using System.Windows.Threading;

namespace VibeCast.Shelf;

internal enum RunPhase { Starting, Playing, Ended, Failed }

/// <summary>Whose window is in front. Client is the program the game comes from, such as Steam.</summary>
internal enum InFront { Nobody, Us, Game, Client, Other }

/// <summary>What to do with VibeCast's own window.</summary>
internal enum Step
{
    None,
    /// <summary>Above all others, so that nobody sees what goes on under it.</summary>
    Cover,
    /// <summary>Right behind the window of the game, which gets the front.</summary>
    HandOver,
    /// <summary>Right behind the window of the client, which asks something that only somebody in front of it can answer.</summary>
    ShowClient,
    /// <summary>Right behind the window that is in front.</summary>
    ShowOther,
    /// <summary>In front, although the game is there: somebody went away before it was, and may go to it when they like.</summary>
    Stay,
}

/// <summary>What is known about a game on its way. Asked for four times a second at most, on another thread.</summary>
internal sealed record RunNews(bool Alive)
{
    /// <summary>What is being done now, such as "Fetching your saved games".</summary>
    public string? Words { get; init; }
    /// <summary>How much of that is done, from 0 to 1.</summary>
    public double? Share { get; init; }
    /// <summary>The client waits for an answer in a window of its own, and for which.</summary>
    public string? Asks { get; init; }
    /// <summary>It will not start, and why.</summary>
    public string? Failed { get; init; }
    /// <summary>What may help against that.</summary>
    public GameAction? Remedy { get; init; }
    /// <summary>It is loading or setting something up. That may take long, and windows of others that come up belong to it.</summary>
    public bool Loading { get; init; }
    /// <summary>
    /// The game has not been asked for yet, because something comes first that may take long, such as an update. Whoever leaves the page then
    /// does not want it to come up later, over whatever they do by that time. Goes with <see cref="Launch.GiveUp"/>.
    /// </summary>
    public bool Waits { get; init; }
    /// <summary>What else can be done while it waits, such as start without the update. The same one each time, or the page is painted again.</summary>
    public GameAction? Instead { get; init; }
    /// <summary>The game has ended, and what it saved is still being taken care of.</summary>
    public bool Saving { get; init; }
}

/// <summary>What is on the screen at one moment.</summary>
/// <param name="Window">The largest window of the game, or 0. A minimized one counts too.</param>
/// <param name="Fills">That window fills its display, as games do and launchers don't.</param>
/// <param name="Exited">No program of the game runs any more, whatever the client still says. Only looked for when a window was shown and is gone.</param>
internal readonly record struct Sight(bool Alive, nint Window, InFront Front, bool Asks = false, bool Loading = false, bool Fills = false, bool Exited = false);

/// <summary>Decides when a game gets the screen and when VibeCast has it again. Apart from Windows, so that it can be tried without a game.</summary>
/// <param name="visit">Not a game but the window of another program. It ends when that window is left, or when nothing is alive any more.</param>
/// <param name="tells">The client says when it asks something. Otherwise any window of it that stays in front may be a question.</param>
internal sealed class RunSteps(long begun, bool visit = false, bool tells = false)
{
    /// <summary>Another window has to be there so long. One that flashes by is no reason.</summary>
    public const int AsideMs = 1000, WindowMs = 250, AsksMs = 1200, OtherMs = 1500, SilentMs = 6000;
    /// <summary>Some games end and start again, as launchers do. Until one has filled the screen for a while, it may be one of those.</summary>
    public const int GoneMs = 2500, SettledMs = 5000;
    /// <summary>One that has been played is over as soon as its programs are gone, or when it has had no window for a while and is only cleaning up.</summary>
    public const int QuickMs = 150, HiddenMs = 1000;
    /// <summary>After that a new window of it is still waited for: so long after its last sign of life, and at most so long in all.</summary>
    public const int WatchMs = 8000, WatchMostMs = 60_000;
    /// <summary>So long nothing at all may happen. Not counted while something is loaded or asked.</summary>
    public const int WaitMs = 120_000;
    public const int OpenMs = 40_000, LeftMs = 1500;
    private const int PushMs = 3000, PushEachMs = 250, StayMs = 10_000;

    private readonly long _begun = begun;
    private readonly HashSet<nint> _handed = [];
    private long _other = -1, _gone = -1, _quiet = begun, _asks = -1, _client = -1, _window = -1, _fills = -1, _empty = -1, _again = -1, _endedAt, _pushFrom = -1, _pushed, _stayed = -1;
    private nint _coming;
    private bool _covers, _reached;
    public RunPhase Phase { get; private set; } = RunPhase.Starting;
    public long PlayingSince { get; private set; }
    public long LastAlive { get; private set; }
    /// <summary>Its window was seen and has the screen, or had it.</summary>
    public bool Shown => _handed.Count > 0;
    /// <summary>It was shown and has no window now. It is ending, or a launcher makes way for the game.</summary>
    public bool Between => Shown && Phase == RunPhase.Playing && _coming == 0;
    /// <summary>It has filled the screen for a while, or was asked to close. So when it goes, it is over.</summary>
    public bool Settled { get; set; }
    /// <summary>Somebody left before the game was there, and it may bring up another window that takes the screen.</summary>
    public bool Stays(long now) => Aside && Called && now - _stayed < StayMs;
    /// <summary>Somebody went back to VibeCast while the game goes on.</summary>
    public bool Called { get; private set; }
    /// <summary>Somebody left before it was there, so it does not get the screen by itself.</summary>
    public bool Aside { get; set; }
    /// <summary>It has ended, and may still come back, as when a launcher that filled the screen starts the game.</summary>
    public bool Watches(long now) => !visit && Phase == RunPhase.Ended && now - _endedAt < WatchMostMs && now - Math.Max(LastAlive, _endedAt) < WatchMs;

    /// <summary>Back to the game.</summary>
    public void Return() => (Called, Aside, _reached, _pushFrom) = (false, false, false, -1);

    public Step Next(long now, Sight s)
    {
        if (visit) return Visit(now, s);
        if (Phase == RunPhase.Ended) return Again(now, s);
        if (s.Window != 0) _empty = -1; else if (_empty < 0) _empty = now;
        // Something else may be in front of it for a moment. Without a window nothing counts any more, or the gap after a launcher would.
        if (s.Window != 0 && !s.Fills) _fills = -1;
        else if (_fills < 0 && s.Window != 0 && s.Front == InFront.Game) _fills = now;
        Settled |= _fills >= 0 && now - _fills >= SettledMs;
        if (s.Window == 0) _fills = -1;
        if (Settled && Shown && s.Window == 0 && now - _empty >= (s.Exited || !s.Alive ? QuickMs : HiddenMs)) return End(now, _empty);
        if (s.Alive)
        {
            if (Phase == RunPhase.Starting) (Phase, PlayingSince) = (RunPhase.Playing, now);
            (LastAlive, _gone) = (now, -1);
        }
        else if (Phase == RunPhase.Playing)
        {
            if (_gone < 0) _gone = now;
            if (now - _gone >= GoneMs) return End(now, _gone);
        }
        else if (Phase == RunPhase.Starting)
        {
            if (s.Asks || s.Loading || s.Front == InFront.Other) _quiet = now;
            if (now - _quiet >= WaitMs) { Phase = RunPhase.Failed; return Step.None; }
        }

        // It takes the front by itself, which somebody who went away did not ask for.
        if (s.Front == InFront.Game && Stays(now)) return Push(now) ? Step.Stay : Step.None;
        if (s.Front == InFront.Game && !(Aside && !Called)) (_reached, Called, Aside) = (true, false, false);
        // The front was the game's and is ours now, with its window still there: somebody pressed Home. When the window is gone, Windows did that.
        else if (s.Front == InFront.Us && _reached && s.Window != 0 && _handed.Contains(s.Window)) Called = true;
        else if (s.Window == 0) _reached = false;
        if (Called) return Step.None;

        if (s.Window != 0)
        {
            if (s.Window != _coming) (_coming, _window) = (s.Window, now);
            if (_handed.Contains(s.Window))
            {
                // Windows does not always give the front away at the first try.
                return s.Front is InFront.Us or InFront.Client && !_reached && Push(now) ? Step.HandOver : Step.None;
            }
            if (now - _window < WindowMs) return Cover();
            return Hand(now, s.Window);
        }
        (_coming, _window) = (0, -1);

        if (s.Asks) { if (_asks < 0) _asks = now; } else _asks = -1;
        if (s.Front == InFront.Client) { if (_client < 0) _client = now; } else _client = -1;
        if (s.Front == InFront.Other) { if (_other < 0) _other = now; } else _other = -1;
        if (_asks >= 0 && now - _asks >= AsksMs || !tells && _client >= 0 && now - _client >= SilentMs) return Uncover(Step.ShowClient);
        if (_other >= 0 && now - _other >= OtherMs && !s.Loading) return Uncover(Step.ShowOther);
        // Between two windows of a game nothing is covered: VibeCast lies behind it all, and the next one belongs in front of it.
        return Shown || s.Front == InFront.Other && !s.Loading || _asks >= 0 ? Step.None : Cover();
    }

    private Step End(long now, long since)
    {
        (Phase, _endedAt, _again) = (RunPhase.Ended, now, -1);
        LastAlive = Math.Min(LastAlive, since);
        return Step.None;
    }

    /// <summary>It was over, and has a window again.</summary>
    private Step Again(long now, Sight s)
    {
        if (s.Alive && !s.Exited) LastAlive = now;
        if (s.Window == 0) { _again = -1; return Step.None; }
        if (_again < 0) _again = now;
        if (now - _again < WindowMs) return Step.None;
        (Phase, PlayingSince, LastAlive, _gone, _empty, _fills, _coming, Settled, Called, _reached) = (RunPhase.Playing, now, now, -1, -1, -1, s.Window, false, false, false);
        return Hand(now, s.Window);
    }

    private Step Hand(long now, nint window)
    {
        _handed.Add(window);
        (_covers, _pushFrom) = (false, -1);
        Push(now);
        if (!Aside) return Step.HandOver;
        (Called, _stayed) = (true, now);
        return Step.Stay;
    }

    private bool Push(long now)
    {
        if (_pushFrom < 0) _pushFrom = now;
        else if (now - _pushed < PushEachMs || now - _pushFrom > (Aside ? StayMs : PushMs)) return false;
        _pushed = now;
        return true;
    }

    private bool _uncovered;
    private Step Cover()
    {
        if (_covers || Shown) return Step.None;
        (_covers, _uncovered) = (true, false);
        return Step.Cover;
    }
    private Step Uncover(Step how)
    {
        if (_uncovered) return Step.None;
        (_covers, _uncovered) = (false, true);
        return how;
    }

    private Step Visit(long now, Sight s)
    {
        if (!s.Alive) { (Phase, LastAlive) = (RunPhase.Ended, now); return Step.None; }
        var other = s.Front is InFront.Client or InFront.Other;
        if (Phase == RunPhase.Starting)
        {
            if (!other) { _other = -1; if (now - _begun >= OpenMs) Phase = RunPhase.Failed; return Step.None; }
            if (_other < 0) _other = now;
            if (now - _other < AsideMs) return Step.None;
            (Phase, PlayingSince) = (RunPhase.Playing, now);
            return Step.ShowOther;
        }
        // From one window to the next, nothing is in front for a moment.
        if (other) { _gone = -1; return Step.None; }
        if (_gone < 0) _gone = now;
        if (now - _gone >= LeftMs) (Phase, LastAlive) = (RunPhase.Ended, now);
        return Step.None;
    }
}

/// <summary>
/// Where VibeCast's window is among the others while another program is on: above all of them while a game is on its way, and right behind its
/// window from then on. It is never minimized, so the desktop is not seen in between. The page says so with <see cref="Screen.Behind"/>, and then
/// remotes and controllers are left to the game.
/// </summary>
internal sealed class Stand(IPluginHost host)
{
    /// <summary>
    /// A test run, which never takes the keyboard from whoever uses the PC. On a Windows desktop of its own it may, and with VIBECAST_DESKTOP=current,
    /// which somebody has asked for.
    /// </summary>
    public static readonly bool Quiet = Environment.GetEnvironmentVariable("VIBECAST_WINDOW") is { Length: > 0 }
        && Environment.GetEnvironmentVariable("VIBECAST_DESKTOP") != "current" && !IsUnseen();
    private readonly DispatcherTimer _again = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private int _tries;
    private bool _ready, _covers;

    private nint Ours => new WindowInteropHelper(host.Window).Handle;

    /// <summary>
    /// Above all others, without taking the keyboard. Windows only does that for a program that may come to the front, and says nothing when it doesn't.
    /// The client takes that right with its first window, so this comes before it is asked for anything.
    /// </summary>
    public void Cover()
    {
        if (Quiet) return;
        _covers = true;
        SetWindowPos(Ours, -1, 0, 0, 0, 0, 0x13);
        if (Above) return;
        Nudge();
        SetWindowPos(Ours, -1, 0, 0, 0, 0, 0x13);
    }

    private bool Above => (GetWindowLongW(Ours, -20) & 8) != 0;

    /// <summary>Tries again when it should lie above all others and doesn't.</summary>
    public void Keep() { if (_covers && !Above) Cover(); }

    /// <summary>One window among others again, and right behind this one.</summary>
    /// <param name="front">It also gets the keyboard.</param>
    public void Behind(nint window, bool front)
    {
        _again.Stop();
        if (Quiet) return;
        Uncover();
        if (window == 0 || !IsWindow(window)) return;
        if (IsIconic(window)) ShowWindowAsync(window, 9);
        if (front) { Nudge(); SetForegroundWindow(window); }
        // Behind one that is above all others, the uppermost ordinary place is right.
        if ((GetWindowLongW(window, -20) & 8) != 0) return;
        SetWindowPos(window, 0, 0, 0, 0, 0, 0x4013); // Without waiting for the game, which may be busy.
        SetWindowPos(Ours, window, 0, 0, 0, 0, 0x13);
    }

    public void Uncover()
    {
        if (!_covers) return;
        _covers = false;
        SetWindowPos(Ours, -2, 0, 0, 0, 0, 0x13);
    }

    /// <summary>Back to the front, and above all others until it has settled. Windows does not always allow that at the first try.</summary>
    public void ComeBack()
    {
        if (!_ready) _again.Tick += (_, _) => Try();
        (_ready, _tries) = (true, 0);
        if (Quiet) return;
        Cover();
        Try();
        _again.Start();
    }

    private void Try()
    {
        if (++_tries > 10 || _tries > 4 && host.Window.IsActive) { _again.Stop(); Uncover(); return; }
        if (host.Window.IsActive && GetForegroundWindow() == Ours) return;
        Nudge();
        host.Window.Activate();
        SetForegroundWindow(Ours);
    }

    /// <summary>Windows lets a program change the front when it was the last one somebody used. Moving the mouse there and back counts as that.</summary>
    private static void Nudge()
    {
        mouse_event(1, 1, 0, 0, 0);
        mouse_event(1, -1, 0, 0, 0);
    }

    public void Stop() { _again.Stop(); Uncover(); }

    // ---- What is there ----

    /// <summary>The window in front, and whose it is. The desktop and the taskbar are nobody's.</summary>
    public static (nint Window, InFront Whose) Front(Func<int, bool> game, string[] client)
    {
        var w = GetForegroundWindow();
        if (w == 0 && Unseen) w = Uppermost();
        if (w == 0 || GetWindowThreadProcessId(w, out var id) == 0) return (0, InFront.Nobody);
        if (id == Environment.ProcessId) return (w, InFront.Us);
        if (Class(w) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "XamlExplorerHostIslandWindow" or "ForegroundStaging") return (w, InFront.Nobody);
        return (w, Belongs(w, id, game) ? InFront.Game : IsOf(id, client) ? InFront.Client : InFront.Other);
    }

    /// <summary>The largest window of the game that somebody can see. One in front counts before all others.</summary>
    public static nint WindowOf(Func<int, bool> game)
    {
        var (best, most, front) = ((nint)0, 0L, GetForegroundWindow());
        Each((w, id) =>
        {
            if (Room(w) is not { } room || room < 300 * 180 || !Belongs(w, id, game)) return true;
            if (w == front) { best = w; return false; }
            if (room > most) (best, most) = (w, room);
            return true;
        });
        return best;
    }

    /// <summary>It is still there, but minimized, as some games are when another window comes to the front.</summary>
    public static bool Minimized(nint window) => window != 0 && IsWindow(window) && IsWindowVisible(window) && IsIconic(window);

    /// <summary>It covers its display, but for the taskbar perhaps.</summary>
    public static bool Fills(nint window)
    {
        var m = new Monitor { Size = Marshal.SizeOf<Monitor>() };
        if (window == 0 || !GetWindowRect(window, out var r) || !GetMonitorInfoW(MonitorFromWindow(window, 2), ref m)) return false;
        long w = Math.Min(r.R, m.All.R) - Math.Max(r.L, m.All.L), h = Math.Min(r.B, m.All.B) - Math.Max(r.T, m.All.T);
        return w > 0 && h > 0 && w * h >= 0.9 * ((long)(m.All.R - m.All.L) * (m.All.B - m.All.T));
    }

    /// <summary>The process of a window, or 0.</summary>
    public static int ProgramOf(nint window) => GetWindowThreadProcessId(window, out var id) == 0 ? 0 : id;

    /// <summary>The uppermost window of these programs.</summary>
    public static nint WindowOf(string[] programs)
    {
        nint found = 0;
        Each((w, id) => { if (Room(w) is > 200 * 100 && IsOf(id, programs)) found = w; return found == 0; });
        return found;
    }

    /// <summary>Asks a game to close, as the cross in the corner of its window does.</summary>
    public static void Close(nint window) { if (window != 0) PostMessageW(window, 0x10, 0, 0); }

    private static bool Belongs(nint window, int id, Func<int, bool> game)
    {
        if (game(id)) return true;
        if (Class(window) != "ApplicationFrameWindow") return false;
        // Windows gives apps from the store a frame of its own, with the app's window in it.
        var found = false;
        EnumChildWindows(window, (c, _) => { GetWindowThreadProcessId(c, out var child); return !(found = child != id && game(child)); }, 0);
        return found;
    }

    private static bool IsOf(int id, string[] programs)
    {
        try { using var p = Process.GetProcessById(id); return programs.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }

    /// <summary>How many pixels it has, or null when nobody can see it.</summary>
    private static long? Room(nint w)
    {
        if (!IsWindowVisible(w) || IsIconic(w) || (GetWindowLongW(w, -20) & 0x80) != 0) return null; // Not the small helpers.
        if (DwmGetWindowAttribute(w, 14, out var cloaked, 4) == 0 && cloaked != 0 || !GetWindowRect(w, out var r)) return null;
        return (long)(r.R - r.L) * (r.B - r.T);
    }

    private static void Each(Func<nint, int, bool> look) => EnumWindows((w, _) => { GetWindowThreadProcessId(w, out var id); return id == Environment.ProcessId || look(w, id); }, 0);

    private static string Class(nint window)
    {
        var name = new StringBuilder(64);
        _ = GetClassNameW(window, name, name.Capacity);
        return name.ToString();
    }

    /// <summary>On the desktop of VibeCast's tools/unseen.ps1 nothing is ever in front, so the uppermost window stands for it.</summary>
    private static readonly bool Unseen = IsUnseen();
    private static bool IsUnseen()
    {
        var name = new StringBuilder(80);
        return GetUserObjectInformationW(GetThreadDesktop(GetCurrentThreadId()), 2, name, 160, out _) && name.ToString() == "VibeCastUnseen";
    }
    private static nint Uppermost()
    {
        nint found = 0;
        EnumWindows((w, _) => { if (Room(w) is > 300 * 180) found = w; return found == 0; }, 0);
        return found;
    }

    private struct Rect { public int L, T, R, B; }
    private struct Monitor { public int Size; public Rect All, Work; public int Flags; }
    [DllImport("user32")] private static extern nint MonitorFromWindow(nint window, int otherwise);
    [DllImport("user32")] private static extern bool GetMonitorInfoW(nint monitor, ref Monitor info);
    private delegate bool Every(nint window, nint with);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern int GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, StringBuilder name, int size);
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] private static extern bool ShowWindowAsync(nint window, int how);
    [DllImport("user32")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32")] private static extern int GetWindowLongW(nint window, int which);
    [DllImport("user32")] private static extern bool PostMessageW(nint window, int message, nint a, nint b);
    [DllImport("user32")] private static extern bool EnumWindows(Every each, nint with);
    [DllImport("user32")] private static extern bool EnumChildWindows(nint window, Every each, nint with);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] private static extern bool IsIconic(nint window);
    [DllImport("user32")] private static extern bool IsWindow(nint window);
    [DllImport("user32")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint window, int which, out int value, int size);
    [DllImport("user32")] private static extern void mouse_event(uint flags, int x, int y, uint data, nint extra);
    [DllImport("user32")] private static extern nint GetThreadDesktop(uint thread);
    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformationW(nint of, int which, StringBuilder value, int size, out int needs);
}

/// <summary>How a store starts a game and follows it. Start and Look are called on other threads, one call at a time, so that a slow start never holds up the page.</summary>
internal sealed record Launch(Action Start, Func<RunNews> Look, Func<int, bool> Mine)
{
    /// <summary>
    /// The program it comes from, such as "Steam", and the names of its processes. Without one, Start has started the game's own program. Then Cancel ends
    /// that. What a client starts can't be taken back, so the game stays in the background when somebody leaves.
    /// </summary>
    public string Client { get; init; } = "";
    public string[] Programs { get; init; } = [];
    /// <summary>Look says when the client asks something.</summary>
    public bool Tells { get; init; }
    /// <summary>How long somebody played, after it ended.</summary>
    public Action<TimeSpan>? Ended { get; init; }
    /// <summary>Somebody went away while it waits, so it must not start any more. False when it is too late for that.</summary>
    public Func<bool>? GiveUp { get; init; }
}

/// <summary>One game while it runs, or a visit to the window of another program.</summary>
internal sealed class GameRun : IDisposable
{
    private const int StartingMs = 100, PlayedMs = 1000, CalledMs = 500, EndedMs = 250, StopMs = 4000;
    private readonly IPluginHost _host;
    private readonly Launch _how;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(StartingMs) };
    private readonly RunSteps _steps;
    private readonly Stand _stand;
    private readonly long _begun = Environment.TickCount64;
    private readonly DateTime _pressed = DateTime.Now;
    private readonly CancellationTokenSource _end = new();
    private bool _asking, _once, _slow, _canceled, _asked, _was;
    private nint _window, _told, _noted;
    private long _savedBy, _waited;
    private bool _swapping;
    private Process? _program;

    public ShelfGame Game { get; }
    /// <summary>What is being visited, when it isn't a game. Then "alive" says that there is still something to do there.</summary>
    public string? Place { get; }
    public string Client => _how.Client;
    public RunPhase Phase { get; private set; }
    public RunNews News { get; private set; } = new(false);
    public string? Why { get; private set; }
    public bool Over => Phase is RunPhase.Ended or RunPhase.Failed;
    /// <summary>The game was seen on the screen.</summary>
    public bool Shown => _steps.Shown;
    /// <summary>Somebody went back to VibeCast while the game goes on.</summary>
    public bool Called => _steps.Called;
    /// <summary>It is not there yet, or a launcher has just made way for it.</summary>
    public bool Coming => !Over && (!Shown || _steps.Between && !_steps.Settled);
    /// <summary>It was started from here, so Cancel really ends it.</summary>
    public bool Stops => _how.Client.Length == 0;
    /// <summary>It takes longer than usual, and perhaps the client knows why.</summary>
    public bool Slow => _slow && !Shown && !Over;
    /// <summary>It is over, but not everything is saved.</summary>
    public bool Saving => Phase == RunPhase.Ended && News.Saving && Environment.TickCount64 < _savedBy;
    public event Action? Changed;
    /// <summary>Opens the page that stands behind the game, unless it is there already. Called before the game has the screen again.</summary>
    public Action? Behind { get; init; }
    /// <summary>For the top of VibeCast's menu over the game.</summary>
    public Func<Task<System.Windows.Media.Imaging.BitmapSource?>?>? Picture { get; init; }

    public GameRun(IPluginHost host, ShelfGame game, Launch how, string? place = null)
    {
        (_host, Game, _how, Place) = (host, game, how, place);
        (_steps, _stand) = (new RunSteps(_begun, place is not null, how.Tells), new Stand(host));
        _tick.Tick += (_, _) => Look();
        _host.Window.Activated += OnFront;
    }

    private long Since => Environment.TickCount64 - _begun;
    private void Note(string what) { if (Place is null) _host.Log($"{Game.Title}: {what}"); }

    /// <summary>Windows gives VibeCast the front as soon as the window of the game is gone, so there is no reason to wait for the next look.</summary>
    private void OnFront(object? sender, EventArgs e) => Now();
    /// <summary>Looks at once.</summary>
    private void Now()
    {
        if (!_tick.IsEnabled) return;
        if (_asking) _once = true; else Look();
    }

    /// <summary>Hides what is about to come up. Before the client hears of it.</summary>
    public void Cover() { if (Place is null) _stand.Cover(); }

    public void Begin() => _tick.Start();

    /// <summary>Starts it once the page that says so can be seen. Windows may take a second or more for a large program, and the page goes on meanwhile.</summary>
    public async void Start()
    {
        await Task.WhenAny(_host.Window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded).Task, Task.Delay(250));
        var drawn = Since;
        if (_end.IsCancellationRequested || _canceled) return;
        string? wrong = null;
        _asked = true;
        try { await Task.Run(_how.Start); }
        catch (Exception e) { wrong = e.Message; _host.Log($"{Game.Title} was not started: {e}"); }
        Note($"Play at {_pressed:HH:mm:ss.fff}, page drawn after {drawn} ms, asked for the game in {Since - drawn} ms");
        if (_canceled) { if (wrong is null) End(); return; }
        if (_end.IsCancellationRequested || Over) return;
        if (wrong is not null) { Fail(wrong); return; }
        Begin();
        Look();
    }

    public void Fail(string why)
    {
        if (Over) return;
        (Phase, Why) = (RunPhase.Failed, why);
        _tick.Stop();
        _stand.Stop();
        Failed();
        Changed?.Invoke();
    }

    /// <summary>Whoever went away hears of it all the same.</summary>
    private void Failed()
    {
        Note($"failed after {Since} ms: {Why}");
        if (_steps.Aside) _host.Tell($"Couldn't start {Game.Title}", Why ?? "", MenuIcons.Pad);
    }

    /// <summary>The page is open again, so the game may come up over it.</summary>
    public void Attend() { if (!Over && !Shown) _steps.Aside = false; }

    /// <summary>
    /// Somebody left before the game was there. It stays off when it still waits for something, and ends when it was started from here. What a client is
    /// starting goes on, but does not take the screen.
    /// </summary>
    public void Leave()
    {
        if (Place is not null || !Coming) return;
        var off = _how.GiveUp?.Invoke() == true;
        if (!off && !Stops) { _steps.Aside = true; Note($"left after {Since} ms, so it stays in the background"); return; }
        _canceled = true;
        Phase = RunPhase.Ended;
        News = new(false);
        _tick.Stop();
        _stand.Stop();
        Untell();
        Note($"canceled after {Since} ms");
        if (!off && _asked) End();
        Changed?.Invoke();
    }

    private bool _ending;
    /// <summary>Ends the game's own programs that began after Play was pressed, and no others. One that is just starting is waited for.</summary>
    private void End()
    {
        if (_ending || !Stops) return; // Whatever a client starts is never touched, however the press and the start met.
        _ending = true;
        var stop = _end.Token;
        Task.Run(async () =>
        {
            for (var until = Environment.TickCount64 + StopMs; Environment.TickCount64 < until && !stop.IsCancellationRequested; await Task.Delay(150))
                EndOwn(_how, _pressed);
        });
    }

    /// <summary>One round of that. Says which it ended.</summary>
    /// <param name="since">When Play was pressed. What ran before that stays.</param>
    internal static List<int> EndOwn(Launch how, DateTime since)
    {
        var ended = new List<int>();
        if (how.Client.Length > 0) return ended;
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                try { if (p.Id > 4 && p.Id != Environment.ProcessId && how.Mine(p.Id) && p.StartTime >= since) { p.Kill(); ended.Add(p.Id); } }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { } // It has just ended, or can't be.
            }
        return ended;
    }

    private async void Look()
    {
        if (_asking) return;
        (_asking, _once) = (true, false);
        (RunNews News, nint Window, nint Front, InFront Whose, bool Fills, bool Exited) seen;
        var (last, had) = (_window, Shown);
        try
        {
            seen = await Task.Run(() =>
            {
                var (front, whose) = Stand.Front(_how.Mine, _how.Programs);
                var news = _how.Look();
                if (Place is not null) return (news, (nint)0, front, whose, false, false);
                var window = Stand.WindowOf(_how.Mine);
                if (window == 0 && had && Stand.Minimized(last)) window = last;
                return (news, window, front, whose, Stand.Fills(window), window == 0 && had && !Processes.Runs(_how.Mine));
            });
        }
        catch (Exception e) { _host.Log($"can't see whether {Place ?? Game.Title} runs: {e.Message}"); seen = (new(false), 0, 0, InFront.Nobody, false, false); }
        _asking = false;
        if (!_tick.IsEnabled) return;
        var (news, window, front, whose, fills, exited) = seen;
        var (now, shown, called, between) = (Environment.TickCount64, Shown, Called, _steps.Between);
        // A window of the game means that it runs, whatever anybody else says.
        var alive = news.Alive || window != 0;
        if (alive && !_was) { _was = true; Note($"runs after {Since} ms"); }
        if (Phase == RunPhase.Ended && _host.Playing) _steps.Aside = true; // Somebody is at something else by now.
        var step = _steps.Next(now, new(alive, window, whose, news.Asks is not null, news.Loading, fills, exited));
        if (window != 0) _window = window;
        else if (Place is not null && whose is InFront.Client or InFront.Other) _window = front;

        if (Phase == RunPhase.Ended)
        {
            var same = news == News;
            News = news;
            if (_steps.Phase == RunPhase.Playing)
            {
                Phase = RunPhase.Playing;
                Note("has a window again");
                Follow(window);
                if (step == Step.Stay) Stay(window);
                else { Behind?.Invoke(); Tell(window); _stand.Behind(window, whose != InFront.Game); }
                _tick.Interval = TimeSpan.FromMilliseconds(StartingMs);
                Changed?.Invoke();
                return;
            }
            if (!Saving && !_steps.Watches(now)) _tick.Stop();
            if (!same || !Saving) Changed?.Invoke();
            return;
        }

        switch (step)
        {
            case Step.Cover: _stand.Cover(); break;
            case Step.HandOver when !shown: Note($"window after {Since} ms"); Follow(window); HandOver(window, whose != InFront.Game); break;
            case Step.HandOver: if (!_swapping) { Follow(window); Tell(window); _stand.Behind(window, whose != InFront.Game); } break;
            case Step.Stay: Follow(window); Stay(window); break;
            case Step.ShowClient when _steps.Aside: _host.Tell($"{Client} needs your input", $"Choose Play for {Game.Title} again to continue.", MenuIcons.Pad); break;
            case Step.ShowClient: ShowClient(); break;
            case Step.ShowOther: _stand.Behind(front, false); break;
            default: _stand.Keep(); break;
        }
        if (whose == InFront.Game && window != 0 && window != _told && !_swapping && Place is null && _steps.Phase == RunPhase.Playing && Shown) Tell(window);
        if (window != 0 && Shown) Follow(window); // The one after a launcher comes to the front by itself.
        // While the game has the screen, once a second is enough: its end is told at once, see Follow and OnFront.
        _tick.Interval = TimeSpan.FromMilliseconds(_steps.Stays(now) ? StartingMs : Called ? CalledMs : Shown && whose == InFront.Game ? PlayedMs : StartingMs);
        if (news.Waits) _waited = now;
        var slow = now - Math.Max(_begun, _waited) > 12_000;
        var differs = news != News || shown != Shown || called != Called || between != _steps.Between || slow != _slow || _steps.Phase != Phase;
        (News, _slow) = (news, slow);
        if (news.Failed is { } failed && !alive && Phase == RunPhase.Starting) { Fail(failed); return; }
        Phase = _steps.Phase;
        if (Phase == RunPhase.Failed) { Why = Place is null ? "It may be waiting for input in a separate window." : "Its window didn't open."; Failed(); }
        if (Over)
        {
            _savedBy = now + 25_000;
            _tick.Interval = TimeSpan.FromMilliseconds(EndedMs);
            if (!Saving && !_steps.Watches(now)) _tick.Stop();
            Untell();
            _stand.ComeBack();
            if (Phase == RunPhase.Ended)
            {
                if (Place is null) Ended();
                _how.Ended?.Invoke(TimeSpan.FromMilliseconds(Math.Max(0, _steps.LastAlive - _steps.PlayingSince)));
            }
        }
        if (differs) Changed?.Invoke();
        if (_once) Now();
    }

    /// <summary>Hears at once when the program of this window ends.</summary>
    private void Follow(nint window)
    {
        var id = Stand.ProgramOf(window);
        try
        {
            if (id == 0 || _program?.Id == id) return;
            Unfollow();
            var p = Process.GetProcessById(id);
            _program = p;
            p.Exited += (_, _) => _host.Later(Now);
            p.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException) { } // One with more rights than VibeCast. Then the looks have to do.
    }

    private void Unfollow() { _program?.Dispose(); _program = null; }

    /// <summary>Writes down how long the way back took.</summary>
    private async void Ended()
    {
        var noticed = Environment.TickCount64;
        string gone;
        try { gone = _program is { HasExited: true } p ? $"its program ended {(DateTime.Now - p.ExitTime).TotalMilliseconds:0} ms before" : "its program still runs"; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { gone = "its program can't be asked"; }
        while (!_host.InFront && Environment.TickCount64 - noticed < 5000) await Task.Delay(15);
        Note($"over, {gone}, last seen {noticed - _steps.LastAlive} ms before. VibeCast in front {(_host.InFront ? $"{Environment.TickCount64 - noticed} ms after" : "NOT YET")}");
    }

    /// <summary>The game is there, and VibeCast stays in front of it.</summary>
    private void Stay(nint window)
    {
        Tell(window);
        _stand.ComeBack();
        if (_noted != 0) return;
        _noted = window;
        Note($"window after {Since} ms, kept in the background");
        _host.Tell($"{Game.Title} is ready", "Choose Play or open the menu to go to it.", MenuIcons.Pad);
    }

    /// <summary>The game appears out of the dark, instead of all at once.</summary>
    private void HandOver(nint window, bool front)
    {
        _swapping = true;
        _host.Curtain(() =>
        {
            _swapping = false;
            if (!_tick.IsEnabled || Over) return;
            Tell(window); // Before it is in front, so that the controllers never stop being heard.
            _stand.Behind(window, front);
            Note($"has the screen after {Since} ms");
        });
    }

    /// <summary>From now on the logo button of a controller opens VibeCast's menu over the game.</summary>
    private void Tell(nint window)
    {
        if (window == 0 || window == _told) return;
        _told = window;
        var began = DateTime.Now;
        _host.UnderGame(new GameUnder(Game.Title, window, Return, Close) { Detail = $"Playing since {began:t}", Picture = Picture?.Invoke() });
    }

    private void Untell()
    {
        if (_told == 0) return;
        _told = 0;
        _host.UnderGame(null);
    }

    /// <summary>The same as <see cref="Return"/>, from a page of VibeCast: it gets dark for a moment in between.</summary>
    public void GoBack() { if (Place is null) _host.Curtain(Return); else Return(); }

    /// <summary>To the game, which has gone on running while VibeCast was in front.</summary>
    public void Return()
    {
        if (Over) return;
        Behind?.Invoke();
        _steps.Return();
        _stand.Behind(_window, true);
    }

    /// <summary>To whatever the client has open.</summary>
    public void ShowClient() { if (Stand.WindowOf(_how.Programs) is var w and not 0) _stand.Behind(w, true); else _stand.Uncover(); }

    /// <summary>Asks the game to close. It may ask back, so it is shown for that.</summary>
    public void Close() { if (Over) return; Stand.Close(_window); _steps.Settled = true; Note("asked to close"); Return(); }

    public void Dispose()
    {
        _end.Cancel();
        _host.Window.Activated -= OnFront;
        _tick.Stop();
        Unfollow();
        Untell();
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
        return Any(h => FileOf(h)?.StartsWith(start, StringComparison.OrdinalIgnoreCase) == true);
    }

    private static string? FileOf(nint process)
    {
        var name = new StringBuilder(1024);
        var size = name.Capacity;
        return QueryFullProcessImageNameW(process, 0, name, ref size) ? name.ToString() : null;
    }

    /// <summary>The program file of a process. Null when it is gone or keeps that to itself.</summary>
    public static string? FileOf(int id)
    {
        var h = id <= 4 ? 0 : OpenProcess(0x1000, false, id);
        if (h == 0) return null;
        try { return FileOf(h); }
        finally { CloseHandle(h); }
    }

    /// <summary>Whether any program of this package runs, such as Microsoft.Game_8wekyb3d8bbwe.</summary>
    public static bool Of(string packageFamily) => Any(h =>
    {
        var name = new StringBuilder(256);
        var size = name.Capacity;
        return GetPackageFamilyName(h, ref size, name) == 0 && string.Equals(name.ToString(), packageFamily, StringComparison.OrdinalIgnoreCase);
    });

    /// <summary>Whether any program is one of these.</summary>
    public static bool Runs(Func<int, bool> mine)
    {
        var all = Process.GetProcesses();
        try { return all.Any(p => p.Id > 4 && p.Id != Environment.ProcessId && mine(p.Id)); }
        finally { foreach (var p in all) p.Dispose(); }
    }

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
