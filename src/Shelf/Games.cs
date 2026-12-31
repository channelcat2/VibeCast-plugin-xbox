using System.Windows.Media;

namespace VibeCast.Shelf;

internal enum GameState { Away, Queued, Installing, Paused, Update, Ready }
internal enum PadUse { Unknown, None, Partly, Full }

/// <summary>One game as the pages show it. Every picture is a list of files or https addresses, of which the first one that is there counts.</summary>
internal sealed record ShelfGame(string Id, string Title)
{
    public GameState State { get; init; }
    /// <summary>How much of a download is here, from 0 to 1. Null while nobody knows.</summary>
    public double? Share { get; init; }
    /// <summary>More about the state, such as "3 of 12 GB, 80 MB/s".</summary>
    public string? Detail { get; init; }
    /// <summary>Two wide and three high.</summary>
    public IReadOnlyList<string> Cover { get; init; } = [];
    /// <summary>A wide picture without words, to lie behind the page.</summary>
    public IReadOnlyList<string> Hero { get; init; } = [];
    /// <summary>The name as a picture with nothing behind it.</summary>
    public IReadOnlyList<string> Logo { get; init; } = [];
    public int Minutes { get; init; }
    public DateTime? Played { get; init; }
    /// <summary>On the disk, or what it will need there. 0 when nobody knows.</summary>
    public long Size { get; init; }
    public PadUse Pad { get; init; }
    /// <summary>Small signs, such as the year, the maker or its rating.</summary>
    public IReadOnlyList<string> Facts { get; init; } = [];
    public string? Genre { get; init; }
    /// <summary>How well people like it, from 0 to 100. For the order of what is recommended.</summary>
    public int Liked { get; init; }
    public (int Done, int Total) Achievements { get; init; }
    /// <summary>It runs at this moment.</summary>
    public bool Running { get; init; }

    public bool Here => State is GameState.Ready or GameState.Update;
    public bool Coming => State is GameState.Queued or GameState.Installing or GameState.Paused;
    /// <summary>Something of it is being loaded, so there is a bar to show.</summary>
    public bool Loads => Coming || State == GameState.Update && Share is not null;
    public string SortTitle { get; } = Sorted(Title);
    public char Letter => SortTitle.Length > 0 && char.IsLetter(SortTitle[0]) ? char.ToUpperInvariant(SortTitle[0]) : '#';

    private static string Sorted(string title)
    {
        var t = title.TrimStart(' ', '"', '\'', '.', '“', '[', '(', '™');
        foreach (var a in new[] { "The ", "A ", "An " }) if (t.StartsWith(a, StringComparison.OrdinalIgnoreCase) && t.Length > a.Length) return t[a.Length..];
        return t;
    }
}

internal sealed record Trophy(string Name, string? Icon, DateTime? When);

/// <summary>What only the page of a game shows, fetched when it is opened.</summary>
internal sealed record GameAbout(string? Text, IReadOnlyList<string> Scenes, IReadOnlyList<Trophy> Trophies);

/// <summary>A button on the page of a game. Icon is one of <see cref="MenuIcons"/>.</summary>
internal sealed record GameAction(string Label, string Icon, Action Do);

/// <summary>A choice of games for the button at the top. The id is remembered.</summary>
internal sealed record ShelfFilter(string Id, string Name, string Icon, Func<ShelfGame, bool> Has)
{
    /// <summary>For stores that hold only what somebody owns. The first one is where the page starts, and the only one with rows above all games.</summary>
    public static readonly IReadOnlyList<ShelfFilter> Usual =
    [
        new("", "All games", MenuIcons.Rows, _ => true),
        new("here", "Installed", MenuIcons.Check, g => g.Here || g.Coming),
        new("pad", "Controller support", MenuIcons.Pad, g => g.Pad is PadUse.Full or PadUse.Partly),
        new("new", "Not played", MenuIcons.Play, g => g.Minutes == 0 && g.Played is null),
        new("away", "Not installed", MenuIcons.Update, g => !g.Here),
    ];
}

/// <summary>Where the games come from. Called on the interface thread.</summary>
internal interface IGameStore
{
    /// <summary>Such as "Steam".</summary>
    string Name { get; }
    /// <summary>All of them, by their titles. Replaced as a whole, never changed.</summary>
    IReadOnlyList<ShelfGame> Games { get; }
    /// <summary>It has looked at least once.</summary>
    bool Looked { get; }
    /// <summary>Why there is nothing to show, or null. May be shown with <see cref="Remedy"/>.</summary>
    (string Title, string Detail)? Problem { get; }
    GameAction? Remedy { get; }
    /// <summary>How it is with the program behind it, when that is worth a word at the top of the page, such as "Steam is starting".</summary>
    string? Notice => null;
    /// <summary>Something in Games is different. On any thread.</summary>
    event Action? Changed;
    /// <summary>A page with its games came or went, so that it need not follow downloads all the time.</summary>
    void Watch(bool on);
    /// <summary>What can be done with a game, the most likely first.</summary>
    IReadOnlyList<GameAction> Actions(ShelfGame game);
    /// <summary>What there is to say besides, or null. Any part of it may be missing.</summary>
    Task<GameAbout?> About(ShelfGame game, CancellationToken ct);
    IReadOnlyList<ShelfFilter> Filters => ShelfFilter.Usual;
    /// <summary>Rows of its own above all games, after those with downloads and what was played last. Up to 30 games of each are shown.</summary>
    IEnumerable<(string Name, IEnumerable<ShelfGame> Games)> Rows(IReadOnlyList<ShelfGame> games) => [];
    /// <summary>Games that are not in Games, such as in a shop, for the search. Null when there is no such place. They need the same Actions.</summary>
    Task<IReadOnlyList<ShelfGame>>? Find(string words, CancellationToken ct) => null;
}

/// <summary>What the pages of one plugin share.</summary>
internal sealed class Shelf : IDisposable
{
    public IPluginHost Host { get; }
    public IGameStore Store { get; }
    public Pictures Pictures { get; }
    /// <summary>What somebody plays now, or played last.</summary>
    public GameRun? Run { get; private set; }
    /// <summary>What is shown in the grid: the id of one of the store's filters.</summary>
    public string Filter { get; set; } = "";
    /// <summary>The filter was changed, to remember it.</summary>
    public Action<string>? FilterChosen { get; init; }

    public Shelf(IPluginHost host, IGameStore store) => (Host, Store, Pictures) = (host, store, new Pictures(host));

    public double Wide => Math.Max(1000, Host.ViewSize.Width / Math.Max(0.1, Host.UiScale));
    public double High => Math.Max(700, Host.ViewSize.Height / Math.Max(0.1, Host.UiScale));
    /// <summary>The page that stands behind the game, the last one that was shown.</summary>
    public RunScreen? Standing { get; set; }
    public ShelfGame? Of(string id) => Store.Games.FirstOrDefault(g => g.Id == id);

    /// <summary>A game started from here has the screen, so nobody looks at the pages.</summary>
    public bool Away => Run is { Phase: RunPhase.Playing, Place: null, Shown: true } && !Host.Window.IsActive;

    /// <summary>Starts a game and stays with it until it ends. Start is called on another thread and may throw, with words for the screen.</summary>
    public void Play(ShelfGame game, Launch how)
    {
        if (Run is { Over: false, Shown: false, Place: null } coming && coming.Game.Id == game.Id) { Host.Open(new RunScreen(this, coming)); return; }
        if (Run is { Phase: RunPhase.Playing, Place: null } still)
        {
            if (still.Game.Id == game.Id) { still.GoBack(); return; }
            Host.Open(new MessageScreen($"{still.Game.Title} is still running", "Close it first, or return to it.", ($"Return to {still.Game.Title}", () => { Host.CloseScreen(); still.GoBack(); }), ("OK", Host.CloseScreen)));
            return;
        }
        Drop();
        GameRun? run = null;
        Run = run = new GameRun(Host, game, how)
        {
            Behind = () => { if (Standing is not { IsVisible: true }) Host.Open(new RunScreen(this, run!)); },
            Picture = () => Pictures.Load(game.Hero.Count > 0 ? game.Hero : game.Cover, 700),
        };
        Run.Changed += OnRun;
        Host.Open(new RunScreen(this, Run));
        Run.Cover();
        Run.Start();
    }

    /// <summary>What is known about <see cref="Run"/> is different.</summary>
    public event Action? RunChanged;
    private void OnRun() => RunChanged?.Invoke();
    private void Drop()
    {
        if (Run is null) return;
        Run.Changed -= OnRun;
        Run.Dispose();
    }

    /// <summary>Lets somebody do something in the window of another program, such as confirm an install, and comes back when it is done or the window was left.</summary>
    /// <param name="place">Such as "Steam".</param>
    /// <param name="done">Whether it has happened. Asked twice a second, on another thread.</param>
    /// <param name="after">On the interface thread, when VibeCast is back.</param>
    /// <param name="programs">The names of its processes.</param>
    public void Visit(string place, ShelfGame game, Action open, Func<bool> done, Action? after = null, string[]? programs = null)
    {
        if (Run is { Phase: RunPhase.Playing, Place: null }) { Host.Open(new MessageScreen($"{Run.Game.Title} is still running", "Close it first.", ("OK", Host.CloseScreen))); return; }
        Drop();
        Run = new GameRun(Host, game, new Launch(open, () => new(!done()), _ => false) { Client = place, Programs = programs ?? [], Ended = after is null ? null : _ => after() }, place);
        Host.Open(new RunScreen(this, Run));
        try { open(); }
        catch (Exception e) { Host.Log($"{place} was not opened: {e}"); Run.Fail(e.Message); return; }
        Run.Begin();
    }

    public void Dispose()
    {
        Drop();
        Pictures.Dispose();
    }
}
