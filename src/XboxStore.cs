using System.Windows.Threading;
using VibeCast.Shelf;

namespace VibeCast.Xbox;

/// <summary>
/// Puts together what the PC, Microsoft's lists and the playtimes say about each game, for the pages. Everything slow happens on other
/// threads, and the list is only replaced when something in it is different.
/// </summary>
internal sealed class XboxStore : IGameStore, IDisposable
{
    private readonly IPluginHost _host;
    private readonly IPc _pc;
    private readonly Catalogue _catalogue;
    private readonly Played _played;
    private readonly DispatcherTimer _timer = new();
    private readonly CancellationTokenSource _stop = new();
    private Dictionary<string, Product> _products = [];
    private HashSet<string> _pass = [];
    private List<Installed> _here = [];
    private List<Fetching> _coming = [];
    private readonly Dictionary<string, string> _numbers = new(StringComparer.OrdinalIgnoreCase); // The store's number of a package that doesn't say it.
    private (DateTime When, long Done, string Id)? _speed;
    private double _perSecond;
    private bool _busy, _again, _hasApp = true, _passFailed;
    private int _watching;
    private readonly HashSet<string> _asked = []; // Installs that Windows has not answered yet.
    private DateTime _listed;

    private readonly Updates _updates;

    /// <summary>Whether a game gets its update before it starts.</summary>
    public bool UpdateFirst { get; set; } = true;
    private bool _showPass = true;
    /// <summary>Whether the games of PC Game Pass are listed too.</summary>
    public bool ShowPass { get => _showPass; set { if (_showPass == value) return; _showPass = value; _listed = default; Publish(always: true); } }

    public string Name => "Xbox";
    public IReadOnlyList<ShelfGame> Games { get; private set; } = [];
    public bool Looked { get; private set; }
    public event Action? Changed;
    /// <summary>Set once the pages exist, to start games with.</summary>
    public Shelf.Shelf? Shelf { get; set; }

    public XboxStore(IPluginHost host, IPc pc, Catalogue catalogue, Played played)
    {
        (_host, _pc, _catalogue, _played, _updates) = (host, pc, catalogue, played, new(pc));
        _timer.Tick += (_, _) => { if (Shelf?.Away != true) Refresh(); }; // A game that has the screen is left in peace.
        Filters =
        [
            new("", "All games", MenuIcons.Rows, _ => true),
            new("here", "On this PC", MenuIcons.Check, g => g.Here || g.Coming),
            new("pass", "Game Pass", MenuIcons.Film, g => _showPass && _pass.Contains(g.Id)),
            new("played", "Played", MenuIcons.Clock, g => g.Minutes > 0),
        ];
    }

    public (string Title, string Detail)? Problem =>
        !_hasApp ? ("The Xbox app is missing", "Games are installed and started with it. It is free in the Microsoft Store.")
        : Looked && Games.Count == 0 ? _passFailed ? ("Can't reach Microsoft's list of games", "Check the internet connection. Games that are installed show up without it.") : ("No games yet", "Install one in the Xbox app or find one with Search, and it shows up here.")
        : null;

    public GameAction? Remedy => !_hasApp ? new("Open the Microsoft Store", MenuIcons.Leave, () => OpenStore()) : Problem is null ? null
        : _passFailed ? new("Try again", MenuIcons.Reload, () => { _listed = default; Refresh(); }) : new("Open the Xbox app", MenuIcons.Leave, () => _pc.OpenApp());

    private static void OpenStore()
    {
        try { using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-windows-store://pdp/?ProductId=9MV0B5HZVK9Z") { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    /// <summary>Games are followed only while a page shows them.</summary>
    public void Watch(bool on)
    {
        _watching = Math.Max(0, _watching + (on ? 1 : -1));
        if (_watching == 0) { _timer.Stop(); return; }
        _timer.Interval = TimeSpan.FromSeconds(4);
        _timer.Start();
        Refresh();
    }

    // ---- Looking ----

    public async void Refresh()
    {
        if (_busy) { _again = true; return; }
        _busy = true;
        try
        {
            do
            {
                _again = false;
                var (here, coming, has) = await Task.Run(() => (_pc.Games(), _pc.Fetches(), _pc.HasApp));
                // Only once it has ended: before that, the length may still be that of the run before.
                foreach (var g in here) if (!Follows(g) && _pc.Last(g.Family) is { } run && _played.IsNew(g.Family, run) && !await Task.Run(() => _pc.Runs(g)) && !Follows(g)) _played.Note(g.Family, run);
                (_here, _coming, _hasApp) = (here, coming, has);
                Measure();
                if (_products.Count == 0) Take(await _catalogue.Known(), pass: true);
                // The very first time, wait a moment for names and pictures, so that the page does not build itself up twice.
                var describe = Describe();
                if (!Looked) await Task.WhenAny(describe, Task.Delay(2500, _stop.Token));
                Publish();
                await describe;
                if (!_showPass) Looked = true;
                else if (DateTime.UtcNow - _listed > TimeSpan.FromHours(6))
                {
                    _listed = DateTime.UtcNow;
                    _ = ReadPass();
                }
            }
            while (_again && !_stop.IsCancellationRequested);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { _host.Log($"looking for games failed: {e}"); }
        finally
        {
            _busy = false;
            // Quicker while something is on its way, so that the bar moves.
            if (_watching > 0) _timer.Interval = TimeSpan.FromSeconds(_coming.Any(c => c.Stage is Stage.Downloading or Stage.Installing && !IsOther(c)) ? 1 : 4);
        }
    }

    /// <summary>A run that VibeCast itself follows. It is counted when it ends, and what Gaming Services notes about it is the same run.</summary>
    private bool Follows(Installed g) => Shelf?.Run is { Over: false, Place: null } run && run.Game.Id == (NumberOf(g) ?? g.Family);

    private bool IsOther(Fetching f) => !_products.ContainsKey(f.Store);

    private async Task ReadPass()
    {
        try
        {
            var all = await _catalogue.GamePass(part => _host.Later(() => { Take(part, pass: true); Publish(); }), _stop.Token);
            _passFailed = false;
            _pass = [.. all.Select(p => p.Id)];
            Take(all, pass: true);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
        catch (Exception e) when (e is System.Net.Http.HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            _passFailed = _pass.Count == 0;
            _host.Log($"the list of PC Game Pass did not come: {e.Message}");
            _listed = DateTime.UtcNow - TimeSpan.FromHours(6) + TimeSpan.FromMinutes(5);
        }
        Looked = true;
        Publish(always: true);
    }

    private void Take(IEnumerable<Product> products, bool pass)
    {
        foreach (var p in products)
        {
            _products[p.Id] = p;
            if (pass) _pass.Add(p.Id);
        }
    }

    /// <summary>Pictures and words for games that are here or on their way, but not in Game Pass.</summary>
    private async Task Describe()
    {
        var unknown = _here.Select(NumberOf).Concat(_coming.Where(c => !c.Update).Select(c => c.Store)).OfType<string>().Where(id => id.Length == 12 && !_products.ContainsKey(id)).ToList();
        var found = false;
        if (unknown.Count > 0) { var of = await _catalogue.Of(unknown, _stop.Token); Take(of, pass: false); found = of.Count > 0; }
        foreach (var g in _here.Where(g => g.Store is null && !_numbers.ContainsKey(g.Family)))
        {
            _numbers[g.Family] = "";
            try { if (await _catalogue.OfPackage(g.Family, _stop.Token) is { } p) { _numbers[g.Family] = p.Id; Take([p], pass: false); found = true; } }
            catch (System.Net.Http.HttpRequestException) { _numbers.Remove(g.Family); break; }
        }
        if (found) Publish();
    }

    private string? NumberOf(Installed g) => g.Store ?? (_numbers.GetValueOrDefault(g.Family) is { Length: > 0 } n ? n : null);

    /// <summary>How fast the one in front of the queue comes, evened out.</summary>
    private void Measure()
    {
        if (_coming.FirstOrDefault(c => c.Stage == Stage.Downloading && c.All > 1) is not { } now) { (_speed, _perSecond) = (null, 0); return; }
        var at = DateTime.UtcNow;
        if (_speed is { } before && before.Id == now.Store && (at - before.When).TotalSeconds is > 0.5 and < 30 and var s && now.Done >= before.Done)
            _perSecond = _perSecond == 0 ? (now.Done - before.Done) / s : _perSecond * 0.7 + (now.Done - before.Done) / s * 0.3;
        else _perSecond = 0;
        _speed = (at, now.Done, now.Store);
    }

    // ---- What the pages get ----

    private void Publish(bool always = false)
    {
        var games = Build();
        if (_here.Count > 0 || games.Count > 0) Looked = true;
        if (!always && games.Count == Games.Count && games.Zip(Games).All(p => Same(p.First, p.Second))) return;
        Games = games;
        Changed?.Invoke();
    }

    /// <summary>Records compare lists by which list it is, so those are left to their first line.</summary>
    private static bool Same(ShelfGame a, ShelfGame b) =>
        a.Id == b.Id && a.Title == b.Title && a.State == b.State && a.Share == b.Share && a.Detail == b.Detail && a.Minutes == b.Minutes && a.Played == b.Played && a.Size == b.Size
        && a.Cover.FirstOrDefault() == b.Cover.FirstOrDefault() && a.Hero.FirstOrDefault() == b.Hero.FirstOrDefault() && a.Facts.SequenceEqual(b.Facts);

    internal List<ShelfGame> Build()
    {
        var games = new Dictionary<string, ShelfGame>(StringComparer.OrdinalIgnoreCase);
        if (_showPass) foreach (var id in _pass) if (_products.TryGetValue(id, out var p)) games[id] = Of(p);
        foreach (var g in _here)
        {
            var id = NumberOf(g) ?? g.Family;
            var game = _products.TryGetValue(id, out var p) ? Of(p) : new ShelfGame(id, g.Name) { Cover = g.Icon is null ? [] : [g.Icon] };
            games[id] = game with { State = GameState.Ready, Minutes = (int)_played.Time(g.Family).TotalMinutes, Played = _played.Last(g.Family) };
        }
        foreach (var c in _coming)
        {
            if (!games.TryGetValue(c.Store, out var game))
            {
                // Windows updates its own apps in the same queue. Only games belong here.
                if (c.Update || !_products.TryGetValue(c.Store, out var p)) continue;
                game = Of(p);
            }
            games[c.Store] = game with { State = StateOf(c, game.State), Share = c.Stage != Stage.Waiting && (c.All > 1 || c.Share > 0) ? c.Share : null, Detail = Say(c, _speed?.Id == c.Store ? _perSecond : 0) };
        }
        return [.. games.Values.OrderBy(g => g.SortTitle, StringComparer.CurrentCultureIgnoreCase)];
    }

    private static GameState StateOf(Fetching c, GameState now) => c.Update && now == GameState.Ready && c.Stage is (Stage.Waiting or Stage.Paused or Stage.Failed) ? GameState.Update : c.Stage switch
    {
        Stage.Waiting => GameState.Queued,
        Stage.Paused or Stage.Failed => GameState.Paused,
        _ => GameState.Installing,
    };

    /// <summary>What there is to add to the state, which the page says itself.</summary>
    internal static string? Say(Fetching c, double perSecond) => c.Stage switch
    {
        Stage.Failed => "Stopped over an error. The Xbox app says why",
        Stage.Paused => c.All > 1 ? $"{Bytes(c.Done)} of {Bytes(c.All)}" : null,
        Stage.Waiting or Stage.Installing => null,
        _ => c.All <= 1 ? null : $"{Bytes(c.Done)} of {Bytes(c.All)}" + (perSecond >= 50_000 ? $", {Bytes((long)perSecond)}/s" : ""),
    };

    internal static string Bytes(long n) => n >= 10L << 30 ? $"{n / (double)(1L << 30):0} GB" : n >= 1L << 30 ? $"{n / (double)(1L << 30):0.0} GB" : n >= 1 << 20 ? $"{n / (double)(1 << 20):0} MB" : $"{n / 1024.0:0} KB";

    private ShelfGame Of(Product p) => new(p.Id, p.Title)
    {
        Cover = p.Tall is { } t ? [Catalogue.Sized(t, 480)] : p.Square is { } q ? [Catalogue.Sized(q, 480)] : [],
        Hero = p.Wide is { } w ? [Catalogue.Sized(w, 1920)] : [],
        Size = p.Size,
        Genre = p.Kind.Length > 0 ? p.Kind : null,
        Liked = (int)Math.Round(p.Rating * 20),
        Facts = [.. new[] { p.Released?.Year.ToString(), p.Maker, _pass.Contains(p.Id) ? "Game Pass" : null }.OfType<string>().Where(f => f.Length > 0)],
    };

    // ---- What can be done ----

    private Installed? HereOf(string id) => _here.FirstOrDefault(g => string.Equals(NumberOf(g) ?? g.Family, id, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<GameAction> Actions(ShelfGame game)
    {
        var can = new List<GameAction>();
        if (HereOf(game.Id) is { } here) can.Add(new("Play", MenuIcons.Play, () => Play(game, here)));
        var numbered = game.Id.Length == 12;
        if (_coming.FirstOrDefault(c => c.Store == game.Id) is { } coming)
        {
            if (coming.Stage is Stage.Paused or Stage.Failed) can.Add(new("Go on with the download", MenuIcons.Update, () => Change(game, Turn.GoOn)));
            else if (coming.Stage is Stage.Waiting or Stage.Downloading) can.Add(new("Pause", MenuIcons.Clock, () => Change(game, Turn.Pause)));
            can.Add(new("Stop the download", MenuIcons.Trash, () => AskStop(game)));
        }
        else if (HereOf(game.Id) is { } there)
        {
            if (numbered) can.Add(new("Look for an update", MenuIcons.Update, () => Update(game)));
            can.Add(new("Uninstall", MenuIcons.Trash, () => AskRemove(game, there)));
        }
        else if (numbered && !game.Coming)
            can.Add(new(_pass.Contains(game.Id) || _products.GetValueOrDefault(game.Id) is { Free: true } ? "Install" : "Install, if you own it", MenuIcons.Update, () => Install(game)));
        if (numbered) can.Add(new("Show in the Xbox app", MenuIcons.Leave, () => Page(game)));
        return can;
    }

    private void Tell(string title, string detail) => _host.Open(new MessageScreen(title, detail, ("OK", _host.CloseScreen)));

    private async void Change(ShelfGame game, Turn turn)
    {
        if (await Task.Run(() => _pc.Change(game.Id, turn)) is { } why)
        {
            _host.Log($"{turn} did not work for {game.Title}: {why}");
            Tell("Windows did not do that", "The Xbox app may still be able to.");
        }
        Refresh();
    }

    private void AskStop(ShelfGame game) => _host.Open(new MessageScreen($"Stop loading {game.Title}?", "What has been loaded so far is thrown away. To go on later, pause it instead.",
        ("Go on loading", _host.CloseScreen), ("Stop it", () => { _host.CloseScreen(); Change(game, Turn.Stop); })));

    private async void Update(ShelfGame game)
    {
        if (!_asked.Add(game.Id)) return;
        var found = await Task.Run(() => _pc.Update(game.Id));
        _asked.Remove(game.Id);
        if (_stop.IsCancellationRequested) return;
        Refresh();
        if (found == true) return; // The page shows it now.
        Tell(found == false ? $"{game.Title} is up to date" : "Windows did not say", found == false ? "There is no newer version of it." : "The Xbox app may know more.");
    }

    private void AskRemove(ShelfGame game, Installed here) => _host.Open(new MessageScreen($"Uninstall {game.Title}?", "You can install it again at any time. Saved games of a few games are only on this PC, and can be lost.",
        ("Keep it", _host.CloseScreen), ("Uninstall", () => { _host.CloseScreen(); Remove(game, here); })));

    private async void Remove(ShelfGame game, Installed here)
    {
        if (await Task.Run(() => _pc.Remove(here)) is { } why)
        {
            _host.Log($"{game.Title} was not removed: {why}");
            if (!_stop.IsCancellationRequested) Tell($"{game.Title} is still there", "Windows could not remove it. The Xbox app may still be able to.");
        }
        Refresh();
    }

    /// <summary>
    /// Games that are free, in Game Pass or bought need nobody's consent to a price, so they are fetched right away. Where Windows refuses, for want
    /// of a membership or because it has to be bought first, the Xbox app is the way.
    /// </summary>
    private async void Install(ShelfGame game)
    {
        if (!_asked.Add(game.Id)) return;
        try
        {
            var free = _products.GetValueOrDefault(game.Id) is { Free: true };
            var why = await Task.Run(() => _pc.Install(game.Id, free));
            // It can also come into the queue and be refused there a moment later.
            for (var i = 0; why is null && !free && i < 12 && !_stop.IsCancellationRequested; i++)
            {
                await Task.Delay(500);
                var item = await Task.Run(() => _pc.Fetches().FirstOrDefault(f => f.Store == game.Id));
                if (item is { Stage: Stage.Failed }) { why = "it failed in the queue"; await Task.Run(() => _pc.Change(game.Id, Turn.Stop)); }
                else if (item is { Stage: Stage.Downloading or Stage.Installing }) break;
                if (i == 0) Refresh();
            }
            Refresh();
            if (why is null) return;
            _host.Log($"{game.Title} was not installed from here: {why}");
            if (!_stop.IsCancellationRequested) Page(game);
        }
        catch (Exception e) { _host.Log($"installing {game.Title} failed: {e}"); }
        finally { _asked.Remove(game.Id); }
    }

    private void Play(ShelfGame game, Installed here)
    {
        var launch = new XboxLaunch(_pc, here, game.Id, UpdateFirst && game.Id.Length == 12 ? _updates : null, _host.Log);
        Shelf?.Play(game, new(launch.Start, launch.Look, id => _pc.Mine(launch.Game, id))
        {
            Client = "the Xbox app", Programs = Programs,
            GiveUp = launch.GiveUp,
            Ended = time => { Task.Run(launch.Ended); _played.Add(here.Family, DateTime.UtcNow - time, DateTime.UtcNow); Refresh(); },
        });
    }

    /// <summary>The processes of the Xbox app and of what it opens.</summary>
    internal static readonly string[] Programs = ["XboxPcApp", "XboxAppServices", "XboxPcTray", "WinStore.App", "GamingServicesUI"];

    /// <summary>The page of the game in the Xbox app. VibeCast is back as soon as an install has begun there, or when the app was left.</summary>
    private void Page(ShelfGame game)
    {
        var wants = game is { Here: false, Coming: false };
        Shelf?.Visit("the Xbox app", game, () => { if (!_pc.OpenPage(game.Id)) throw new InvalidOperationException("The Xbox app did not open. Check that it is installed and up to date."); },
            () => wants && _pc.Fetches().Any(f => f.Store == game.Id && f.Stage != Stage.Failed), Refresh, Programs);
    }

    public IReadOnlyList<ShelfFilter> Filters { get; }

    /// <summary>What to look at in Game Pass, since nobody goes through 500 games.</summary>
    public IEnumerable<(string Name, IEnumerable<ShelfGame> Games)> Rows(IReadOnlyList<ShelfGame> games)
    {
        var away = games.Where(g => !g.Here && !g.Coming && _pass.Contains(g.Id)).ToList();
        DateTime Out(ShelfGame g) => _products.GetValueOrDefault(g.Id)?.Released ?? default;
        yield return ("New games in Game Pass", away.Where(g => Out(g) <= DateTime.UtcNow && Out(g) > DateTime.UtcNow.AddMonths(-6)).OrderByDescending(Out));
        yield return ("Liked the most in Game Pass", away.Where(g => g.Liked >= 88).OrderByDescending(g => g.Liked).ThenByDescending(Out));
    }

    /// <summary>Any PC game of the store.</summary>
    public async Task<IReadOnlyList<ShelfGame>> Find(string words, CancellationToken ct)
    {
        var found = await _catalogue.Search(words, ct);
        foreach (var p in found) _products.TryAdd(p.Id, p);
        return [.. found.Select(p => Games.FirstOrDefault(g => g.Id == p.Id) ?? Of(p))];
    }

    /// <summary>Somebody looks at this game and may start it soon, so Windows is asked for an update already.</summary>
    private async void LookAhead(ShelfGame game)
    {
        if (!UpdateFirst || game.Id.Length != 12 || HereOf(game.Id) is not { } here || _coming.Any(c => c.Store == game.Id)) return;
        if (await _updates.Ask(here, game.Id) == true && !_stop.IsCancellationRequested) Refresh();
    }

    public Task<GameAbout?> About(ShelfGame game, CancellationToken ct)
    {
        LookAhead(game);
        return Task.FromResult(_products.TryGetValue(game.Id, out var p) ? new GameAbout(p.About, [.. p.Scenes.Select(s => Catalogue.Sized(s, 960))], []) : null);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _timer.Stop();
        _catalogue.Dispose();
    }
}
