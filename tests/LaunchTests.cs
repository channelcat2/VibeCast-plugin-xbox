using VibeCast.Shelf;
using Xunit;

namespace VibeCast.Xbox.Tests;

/// <summary>What happens between Play and the start of a game.</summary>
public sealed class LaunchTests
{
    private const string Id = "9AAAAAAAAAA1";
    private static readonly Installed Game = new("Fam", "Fam!Game", "Hole", Id, @"C:\XboxGames\Old", null, DateTime.UtcNow);

    private sealed class FakePc : IPc
    {
        public Fetching? Item;
        public Installed Now = Game;
        public TaskCompletionSource<bool?> Answer = new();
        public List<string> Did { get; } = [];
        public int Refusals;
        public bool Running;
        public bool HasApp => true;
        public List<Installed> Games() => [Now];
        public List<Fetching> Fetches() => Item is { } i ? [i] : [];
        public LastRun? Last(string family) => null;
        public string? Start(Installed game) { Did.Add("start " + game.Folder[^3..]); return Refusals-- > 0 ? "not yet" : null; }
        public bool Runs(Installed game) => Running;
        public bool Mine(Installed game, int process) => false;
        public Task<bool?> Update(string store) { lock (Did) Did.Add("ask"); return Answer.Task; }
        public string? Change(string store, Turn turn) { lock (Did) Did.Add(turn.ToString()); return null; }
        public Task<string?> Remove(Installed game) => throw new NotSupportedException();
        public Task<string?> Install(string store, bool free) => throw new NotSupportedException();
        public bool OpenPage(string store) => throw new NotSupportedException();
        public bool OpenApp() => throw new NotSupportedException();
    }

    private readonly FakePc _pc = new();
    private long _now = 1000;
    private readonly Updates _updates;
    public LaunchTests() => _updates = new(_pc, () => _now);
    private XboxLaunch Launch() => new(_pc, Game, Id, _updates, null, () => _now);
    private static Fetching At(Stage stage, double share = 0) => new(Id, "Fam", stage, share, (long)(share * (4L << 30)), 4L << 30, true);

    private async Task Until(Func<bool> so) { for (var i = 0; i < 250 && !so(); i++) await Task.Delay(10); Assert.True(so()); }
    private async Task Says(bool? answer) { var a = _updates.Ask(Game, Id); _pc.Answer.SetResult(answer); await a; }
    private List<string> Did { get { lock (_pc.Did) return [.. _pc.Did]; } }

    [Fact]
    public async Task Starts_once_there_is_no_update()
    {
        var l = Launch();
        l.Start();
        var news = l.Look();
        Assert.True(news.Waits && news.Loading && news.Instead is null); // A button that is gone at once would only flicker.
        _now += 2000;
        Assert.Equal("Start now", l.Look().Instead?.Label);
        Assert.Same(l.Look().Instead, l.Look().Instead);
        await Says(false);
        Assert.False(l.Look().Waits);
        Assert.Equal(["ask", "start Old"], Did);
        var next = Launch(); // It was only just looked for.
        next.Start();
        Assert.Equal(["ask", "start Old", "start Old"], Did);
    }

    [Fact]
    public async Task Loads_the_update_and_then_starts_the_new_version()
    {
        var l = Launch();
        l.Start();
        await Says(true);
        Assert.Equal("There is an update", l.Look().Words);
        _pc.Item = At(Stage.Waiting);
        l.Look();
        l.Look();
        _pc.Item = At(Stage.Downloading, 0.25);
        l.Look();
        _now += 10_000;
        _pc.Item = At(Stage.Downloading, 0.5);
        var news = l.Look();
        Assert.Equal((0.5, "Start without the update"), (news.Share!.Value, news.Instead?.Label));
        Assert.Contains("less than a minute left", news.Words);
        _pc.Item = At(Stage.Installing, 1);
        Assert.Null(l.Look().Instead);
        (_pc.Item, _pc.Now, _pc.Refusals) = (null, Game with { Folder = @"C:\XboxGames\New" }, 1);
        Assert.Null(l.Look().Failed); // Windows isn't ready yet, so it tries again.
        _now += 1000;
        Assert.Null(l.Look().Failed);
        Assert.Equal(["ask", "First", "start New", "start New"], Did);
        Assert.EndsWith("New", l.Game.Folder);
        l.Ended();
        Assert.Equal(4, Did.Count);
    }

    [Fact]
    public async Task Starts_without_an_answer_and_a_late_update_waits_for_the_end()
    {
        var l = Launch();
        l.Start();
        l.Look();
        await Until(() => Did.Count == 1);
        _now += XboxLaunch.AnswerMs;
        l.Look();
        Assert.Equal(["ask", "start Old"], Did);
        await Says(true);
        await Until(() => Did.Contains("Pause"));
        l.Ended();
        Assert.Equal(["ask", "start Old", "Pause", "GoOn"], Did);
    }

    [Fact]
    public async Task Can_be_started_without_the_update()
    {
        await Says(true);
        _pc.Item = At(Stage.Downloading, 0.1);
        var l = Launch();
        l.Start();
        l.Look().Instead!.Do();
        l.Look();
        l.Ended();
        Assert.Equal(["ask", "Pause", "start Old", "GoOn"], Did);
    }

    [Fact]
    public async Task Leaving_gives_the_start_up_but_not_the_update()
    {
        await Says(true);
        _pc.Item = At(Stage.Downloading, 0.1);
        var l = Launch();
        l.Start();
        l.Look();
        Assert.True(l.GiveUp());
        _pc.Item = null;
        l.Look();
        Assert.Equal(["ask"], Did);
        var late = Launch();
        late.Start();
        Assert.False(late.GiveUp());
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public void An_update_that_is_stuck_is_picked_up_once_and_then_left(bool failed)
    {
        _pc.Item = At(failed ? Stage.Failed : Stage.Paused, 0.1);
        var l = Launch();
        l.Start();
        l.Look();
        _now += XboxLaunch.StuckMs - 1;
        l.Look();
        Assert.Equal(["GoOn"], Did);
        _now += 1;
        l.Look();
        Assert.Equal(["GoOn", "start Old"], Did);
    }

    [Fact]
    public async Task An_update_that_never_shows_up_holds_nobody_back()
    {
        var l = Launch();
        l.Start();
        await Says(true);
        l.Look();
        _now += XboxLaunch.ShowsUpMs;
        l.Look();
        Assert.Equal(["ask", "start Old"], Did);
    }

    [Fact]
    public async Task Not_knowing_starts_it_and_is_asked_again_the_next_time()
    {
        await Says(null);
        _pc.Answer = new();
        _pc.Answer.SetResult(false);
        Assert.False(await _updates.Ask(Game, Id));
        Assert.Equal(["ask", "ask"], Did);
        _pc.Running = true; // Nothing is looked for under a game that runs.
        _now += 31 * 60_000;
        Assert.Null(await _updates.Ask(Game, Id));
        Assert.Equal(2, Did.Count);
    }

    [Fact]
    public void Says_why_it_does_not_start()
    {
        _pc.Refusals = 99;
        var l = new XboxLaunch(_pc, Game, Id);
        Assert.Throws<InvalidOperationException>(l.Start);
        Assert.Equal("not yet", l.Look().Failed);
    }
}
