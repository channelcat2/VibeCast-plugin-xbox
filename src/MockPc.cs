#if DEBUG
using System.Diagnostics;
using System.IO;

namespace VibeCast.Xbox;

/// <summary>
/// Debug builds only. A PC with invented games: a file with lines such as "here|9NR1R1XWLCNB|Name", "coming|9P8LR42PTRGJ" and
/// "stand-in|C:\folder\game.exe", which is the program that Play starts instead of a game. Nothing real is started or opened.
/// </summary>
internal sealed class MockPc : IPc
{
    private readonly List<Installed> _games = [];
    private readonly Dictionary<string, DateTime> _coming = [];
    private readonly Action<string> _log;
    private readonly string? _standIn;
    private Process? _runs;

    public MockPc(string file, Action<string> log)
    {
        _log = log;
        foreach (var l in File.ReadLines(file).Select(l => l.Split('|')).Where(l => l.Length > 1))
            if (l[0] == "here") _games.Add(new("Mock." + l[1], "Mock!" + l[1], l.ElementAtOrDefault(2) ?? l[1], l[1], @"C:\Nowhere\" + l[1], null, DateTime.UtcNow.AddDays(-3)));
            else if (l[0] == "coming") _coming[l[1]] = DateTime.UtcNow;
            else if (l[0] == "stand-in") _standIn = l[1];
    }

    public bool HasApp => true;
    public List<Installed> Games() { lock (_games) return [.. _games]; }

    /// <summary>40 GB in a minute and a half. Then the game is here.</summary>
    public List<Fetching> Fetches()
    {
        lock (_games)
        {
            var all = new List<Fetching>();
            foreach (var (id, since) in _coming.ToList())
            {
                const long size = 40L << 30;
                var share = (DateTime.UtcNow - since).TotalSeconds / 90;
                if (share >= 1.1) { _coming.Remove(id); _games.Add(new("Mock." + id, "Mock!" + id, id, id, @"C:\Nowhere\" + id, null, DateTime.UtcNow)); }
                else all.Add(new(id, "Mock." + id, share < 0.03 ? Stage.Waiting : share < 1 ? Stage.Downloading : Stage.Installing, Math.Min(1, share), (long)(size * Math.Min(1, share)), size, false));
            }
            return all;
        }
    }

    public LastRun? Last(string family) => new(new DateTime(2026, 12, 20, 19, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(95));
    public string? Start(Installed game)
    {
        _log($"mock: start {game.Start}");
        if (_standIn is null) return "This is only a test, without a program to start.";
        _runs = Process.Start(new ProcessStartInfo(_standIn) { UseShellExecute = false });
        return null;
    }
    public bool Runs(Installed game) => _runs is { HasExited: false };
    public bool OpenPage(string store) { _log($"mock: page of {store}"); lock (_games) _coming.TryAdd(store, DateTime.UtcNow); return true; }
    public bool OpenApp() { _log("mock: app"); return true; }
}
#endif
