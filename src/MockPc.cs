#if DEBUG
using System.IO;
using System.Net.Http;

namespace VibeCast.Xbox;

/// <summary>
/// Debug builds only. A PC with invented games: a file with lines such as "here|9NR1R1XWLCNB|Name", "coming|9P8LR42PTRGJ" and
/// "stand-in|8", the seconds that a made-up game runs without a window, and
/// "update|9NR1R1XWLCNB|40|fail", a game with an update that takes 40 seconds and, if so, is refused at half, "ask|5000", how many milliseconds
/// Windows takes to say whether there is one, and "slow|4000", how many milliseconds later every answer from the internet comes. Nothing real is started or opened.
/// </summary>
internal sealed class MockPc : IPc
{
    private readonly List<Installed> _games = [];
    private readonly Dictionary<string, DateTime> _coming = [];
    private readonly Action<string> _log;
    private readonly int _seconds, _ask;
    private readonly Dictionary<string, (double Seconds, bool Fails)> _newer = [];
    private readonly Dictionary<string, (DateTime Since, double Had, Stage? Held)> _updating = [];
    private DateTime _until;

    public MockPc(string file, Action<string> log)
    {
        _log = log;
        foreach (var l in File.ReadLines(file).Select(l => l.Split('|')).Where(l => l.Length > 1))
            if (l[0] == "here") _games.Add(new("Mock." + l[1], "Mock!" + l[1], l.ElementAtOrDefault(2) ?? l[1], l[1], @"C:\Nowhere\" + l[1], null, DateTime.UtcNow.AddDays(-3)));
            else if (l[0] == "coming") _coming[l[1]] = DateTime.UtcNow;
            else if (l[0] == "stand-in") _seconds = int.Parse(l[1]);
            else if (l[0] == "update") _newer[l[1]] = (double.Parse(l[2]), l.ElementAtOrDefault(3) == "fail");
            else if (l[0] == "ask") _ask = int.Parse(l[1]);
            else if (l[0] == "slow") Net = new Slow(int.Parse(l[1]));
    }

    public HttpMessageHandler? Net { get; }
    private sealed class Slow(int ms) : DelegatingHandler(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All })
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage m, CancellationToken ct) { await Task.Delay(ms, ct); return await base.SendAsync(m, ct); }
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
            foreach (var (id, was) in _updating.ToList())
            {
                var u = was;
                const long size = 3L << 30;
                var share = u.Held is null ? u.Had + (DateTime.UtcNow - u.Since).TotalSeconds / _newer[id].Seconds : u.Had;
                if (share >= 1.15) { _updating.Remove(id); _newer.Remove(id); continue; }
                if (_newer[id].Fails && share > 0.5) _updating[id] = u = (u.Since, share = 0.5, Stage.Failed);
                all.Add(new(id, "Mock." + id, u.Held ?? (share < 0.04 ? Stage.Waiting : share < 1 ? Stage.Downloading : Stage.Installing), Math.Min(1, share), (long)(size * Math.Min(1, share)), size, true));
            }
            return all;
        }
    }

    public LastRun? Last(string family) => new(new DateTime(2026, 12, 20, 19, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(95));
    public string? Start(Installed game)
    {
        _log($"mock: start {game.Start}");
        if (_seconds == 0) return "This is only a test, without a program to start.";
        _until = DateTime.UtcNow.AddSeconds(_seconds);
        return null;
    }
    public bool Runs(Installed game) => DateTime.UtcNow < _until;
    public bool Mine(Installed game, int process) => false;
    public async Task<bool?> Update(string store)
    {
        _log($"mock: update {store}");
        await Task.Delay(_ask);
        lock (_games) return _newer.ContainsKey(store) && (_updating.TryAdd(store, (DateTime.UtcNow, 0, null)) || true);
    }
    public string? Change(string store, Turn turn) 
    {
        _log($"mock: {turn} {store}");
        lock (_games)
        {
            if (turn == Turn.Stop) { _coming.Remove(store); _updating.Remove(store); }
            else if (turn != Turn.First && _updating.TryGetValue(store, out var u))
                _updating[store] = (DateTime.UtcNow, u.Held is null ? u.Had + (DateTime.UtcNow - u.Since).TotalSeconds / _newer[store].Seconds : u.Had, turn == Turn.Pause ? Stage.Paused : null);
        }
        return null;
    }
    public Task<string?> Remove(Installed game) { _log($"mock: remove {game.Family}"); lock (_games) _games.Remove(game); return Task.FromResult<string?>(null); }
    public Task<string?> Install(string store, bool free) { _log($"mock: install {store}"); lock (_games) _coming.TryAdd(store, DateTime.UtcNow); return Task.FromResult<string?>(null); }
    public bool OpenPage(string store) { _log($"mock: page of {store}"); lock (_games) _coming.TryAdd(store, DateTime.UtcNow); return true; }
    public bool OpenApp() { _log("mock: app"); return true; }
}
#endif
