using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using VibeCast.Shelf;
using Xunit;

namespace VibeCast.Xbox.Tests;

public sealed class StoreTests : IDisposable
{
    private const string Mine = "9AAAAAAAAAA1", Pass = "9AAAAAAAAAA2", Coming = "9AAAAAAAAAA3", Tool = "9AAAAAAAAAA4";
    private readonly string _folder = Directory.CreateTempSubdirectory("vibecast-xbox-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    public class Host : DispatchProxy
    {
        public List<string> Said { get; } = [];
        protected override object? Invoke(MethodInfo? m, object?[]? a)
        {
            if (m!.Name == "Later") ((Action)a![0]!)();
            else if (m.Name == "Log") lock (Said) Said.Add((string)a![0]!);
            else if (m.Name != "Open") throw new NotSupportedException(m.Name);
            return null;
        }
    }

    private sealed class FakePc : IPc
    {
        public bool HasApp { get; set; } = true;
        public List<Installed> Here = [];
        public List<Fetching> Queue = [];
        public List<string> Did { get; } = [];
        public bool Refuses;
        public List<Installed> Games() => Here;
        public List<Fetching> Fetches() => Queue;
        public LastRun? Last(string family) => new(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(70));
        public string? Start(Installed game) { Did.Add("start " + game.Start); return null; }
        public bool Runs(Installed game) => false;
        public bool Mine(Installed game, int process) => false;
        public Task<bool?> Update(string store) { Did.Add("update " + store); return Task.FromResult<bool?>(true); }
        public string? Change(string store, Turn turn) { Did.Add($"{turn} {store}"); return null; }
        public Task<string?> Remove(Installed game) { Did.Add("remove " + game.Family); return Task.FromResult<string?>(null); }
        public Task<string?> Install(string store, bool free) { Did.Add((free ? "get " : "install ") + store); if (Refuses) Queue = [new(store, "x", Stage.Failed, 0, 0, 0, false)]; return Task.FromResult<string?>(null); }
        public bool OpenPage(string store) { Did.Add("page " + store); return true; }
        public bool OpenApp() => true;
    }

    private sealed class Net(bool on, bool free = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage m, CancellationToken ct)
        {
            var url = m.RequestUri!.AbsoluteUri;
            if (!on) throw new HttpRequestException("off");
            var body = url.Contains("/sigls/") ? $$"""[{"id":"{{Pass}}"}]""" : url.Contains("/autosuggest") ? $$"""{"Results":[{"Products":[{"ProductId":"{{Pass}}","Type":"Game"}]}]}""" : url.Contains("/lookup") ? """{"Products":[]}"""
                : "{\"Products\":[" + string.Join(',', new[] { (Mine, "The Anvil"), (Pass, "Cove"), (Coming, "Boat") }.Where(p => url.Contains(p.Item1)).Select(p => free ? PartsTests.Product(p.Item1, p.Item2).Replace("\"Sku\":{", PartsTests.Offers(0) + "\"Sku\":{\"SkuType\":\"full\",") : PartsTests.Product(p.Item1, p.Item2))) + "]}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private static Installed Game(string id) => new("Fam." + id, $"Fam.{id}!Game", "From the PC", id, @"C:\XboxGames\X", @"C:\icon.png", DateTime.UtcNow);

    private async Task<XboxStore> Seen(FakePc pc, bool net, Func<XboxStore, bool> until, bool free = false)
    {
        var store = new XboxStore(DispatchProxy.Create<IPluginHost, Host>(), pc, new Catalogue(_folder, _ => { }, new Net(net, free)), new Played(_folder, _ => { }));
        store.Refresh();
        for (var i = 0; i < 200 && !until(store); i++) await Task.Delay(20);
        Assert.True(until(store));
        return store;
    }

    [Fact]
    public async Task Games_come_together_from_all_sides()
    {
        var pc = new FakePc { Here = [Game(Mine)], Queue = [new(Coming, "x", Stage.Downloading, 0.25, 10L << 30, 40L << 30, false), new(Tool, "tool", Stage.Waiting, 0, 0, 1, true)] };
        using var store = await Seen(pc, true, s => s.Games.Count == 3);
        Assert.Equal(["The Anvil", "Boat", "Cove"], store.Games.Select(g => g.Title)); // Without the tool, and sorted without "The".
        var (anvil, boat, cove) = (store.Games[0], store.Games[1], store.Games[2]);
        Assert.Equal((GameState.Ready, 70), (anvil.State, anvil.Minutes));
        Assert.Equal((GameState.Installing, 0.25, "10 GB of 40 GB"), (boat.State, boat.Share!.Value, boat.Detail));
        Assert.Equal(GameState.Away, cove.State);
        Assert.Contains("Game Pass", cove.Facts);
        Assert.DoesNotContain("Game Pass", anvil.Facts);
        Assert.Equal("https://store-images.s-microsoft.com/image/tall?w=480&q=85", cove.Cover[0]);
        Assert.Equal("Play", store.Actions(anvil)[0].Label);
        Assert.Equal(["Install", "Show in the Xbox app"], store.Actions(cove).Select(a => a.Label));
        Assert.Equal(["Pause", "Stop the download", "Show in the Xbox app"], store.Actions(boat).Select(a => a.Label));
        store.Actions(boat)[0].Do();
        for (var i = 0; i < 100 && pc.Did.Count == 0; i++) await Task.Delay(20);
        Assert.Equal(["Pause " + Coming], pc.Did);
        Assert.Equal([cove], store.Games.Where(store.Filters.Single(f => f.Id == "pass").Has));
        Assert.Null(store.Problem);
        store.ShowPass = false;
        Assert.Equal(["The Anvil", "Boat"], store.Games.Select(g => g.Title));
        Assert.Equal("Cove", Assert.Single(await store.Find("anything", default)).Title);
    }

    [Fact]
    public async Task Games_are_installed_from_here_and_free_ones_are_added_to_the_account()
    {
        var pc = new FakePc();
        using var store = await Seen(pc, true, s => s.Games.Count == 1);
        // Windows takes it into the queue and refuses it there, so the Xbox app has to do it.
        pc.Refuses = true;
        store.Actions(store.Games[0])[0].Do();
        for (var i = 0; i < 100 && pc.Did.Count < 2; i++) await Task.Delay(20);
        Assert.Equal(["install " + Pass, "Stop " + Pass], pc.Did);
        (pc.Refuses, pc.Queue) = (false, []);
        pc.Did.Clear();
        Directory.Delete(_folder, true); // What was read before is remembered there.
        Directory.CreateDirectory(_folder);
        using var again = await Seen(pc, true, s => s.Games.Count == 1, free: true);
        Assert.Equal(["Install", "Show in the Xbox app"], again.Actions(again.Games[0]).Select(a => a.Label));
        again.Actions(again.Games[0])[0].Do();
        for (var i = 0; i < 100 && pc.Did.Count == 0; i++) await Task.Delay(20);
        Assert.Equal(["get " + Pass], pc.Did);
    }

    [Fact]
    public void A_start_waits_for_an_update_that_is_under_way()
    {
        var pc = new FakePc { Queue = [new(Mine, "x", Stage.Downloading, 0.5, 5L << 30, 10L << 30, true)] };
        var launch = new XboxLaunch(pc, Game(Mine), Mine);
        launch.Start();
        Assert.Empty(pc.Did);
        var news = launch.Look();
        Assert.Equal((0.5, true), (news.Share!.Value, news.Loading));
        Assert.Contains("5.0 GB of 10 GB", news.Words!.Replace(',', '.').Replace("update.", "update"));
        pc.Queue = [];
        launch.Look();
        Assert.Equal(["start Fam." + Mine + "!Game"], pc.Did);
    }

    [Fact]
    public async Task An_update_keeps_a_game_playable_until_it_is_under_way()
    {
        var pc = new FakePc { Here = [Game(Mine)], Queue = [new(Mine, "x", Stage.Waiting, 0, 0, 1, true)] };
        using var store = await Seen(pc, true, s => s.Games.Any(g => g.Id == Mine));
        Assert.Equal(GameState.Update, store.Games.Single(g => g.Id == Mine).State);
    }

    [Fact]
    public async Task Installed_games_are_there_without_the_internet()
    {
        using var store = await Seen(new FakePc { Here = [Game(Mine)] }, false, s => s.Games.Count == 1);
        Assert.Equal(("From the PC", GameState.Ready), (store.Games[0].Title, store.Games[0].State));
        Assert.Equal([@"C:\icon.png"], store.Games[0].Cover);
    }

    [Fact]
    public async Task What_is_missing_is_said()
    {
        using var store = await Seen(new FakePc { HasApp = false }, false, s => s.Looked);
        Assert.Equal("The Xbox app is missing", store.Problem?.Title);
        Assert.NotNull(store.Remedy);
        using var off = await Seen(new FakePc(), false, s => s.Looked);
        Assert.StartsWith("Can't reach", off.Problem?.Title);
    }

    [Theory]
    [InlineData(500, "0 KB")]
    [InlineData(5L << 20, "5 MB")]
    [InlineData(1610612736, "1.5 GB")]
    [InlineData(40L << 30, "40 GB")]
    public void Sizes_read_well(long bytes, string said) => Assert.Equal(said, XboxStore.Bytes(bytes).Replace(',', '.'));
}
