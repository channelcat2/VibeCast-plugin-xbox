using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using Xunit;

namespace VibeCast.Xbox.Tests;

public sealed class PartsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vibecast-xbox-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    private sealed class Net(Func<string, string?> answer) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage m, CancellationToken ct)
        {
            lock (Asked) Asked.Add(m.RequestUri!.AbsoluteUri);
            return Task.FromResult(answer(m.RequestUri!.AbsoluteUri) is { } a ? new HttpResponseMessage { Content = new StringContent(a, Encoding.UTF8) } : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }

    internal static string Product(string id, string title, string type = "Game") => """
        {"ProductId":"@id","ProductType":"@type","Properties":{"PackageFamilyName":"Maker.@id_8wekyb3d8bbwe","Category":"Strategy"},
         "MarketProperties":[{"OriginalReleaseDate":"2024-05-02T00:00:00.0000000Z","UsageData":[{"AggregateTimeSpan":"7Days","AverageRating":1.0},{"AggregateTimeSpan":"AllTime","AverageRating":4.5}]}],
         "LocalizedProperties":[{"ProductTitle":"@title","ShortDescription":"","ProductDescription":"One.\r\nTwo.","DeveloperName":"","PublisherName":"Maker",
           "Images":[{"ImagePurpose":"Poster","Uri":"//store-images.s-microsoft.com/image/tall"},{"ImagePurpose":"SuperHeroArt","Uri":"//store-images.s-microsoft.com/image/wide"},{"ImagePurpose":"BoxArt","Uri":"https://evil.example/box"}]}],
         "DisplaySkuAvailabilities":[{"Sku":{"Properties":{"Packages":[{"MaxDownloadSizeInBytes":900,"PlatformDependencies":[{"PlatformName":"Windows.Xbox"}]},{"MaxDownloadSizeInBytes":500,"PlatformDependencies":[{"PlatformName":"Windows.Desktop"}]}]}}}]}
        """.Replace("@id", id).Replace("@type", type).Replace("@title", title);

    /// <summary>What it costs, and beside that the licence of its owner, which always says 0.</summary>
    internal static string Offers(double price) => """
        "Availabilities":[{"Actions":["Details","Purchase"],"OrderManagementData":{"Price":{"ListPrice":@price}}},{"Actions":["License"],"OrderManagementData":{"Price":{"ListPrice":0.0}}}],
        """.Replace("@price", price.ToString(System.Globalization.CultureInfo.InvariantCulture));

    [Theory]
    [InlineData(0, "full", true)]
    [InlineData(1.49, "full", false)]
    [InlineData(0, "trial", false)]
    public void Free_is_only_what_is_sold_for_nothing(double price, string kind, bool free)
    {
        string With(string offers) => "{\"Products\":[" + Product("9AAAAAAAAAA1", "X").Replace("\"Sku\":{", offers + $"\"Sku\":{{\"SkuType\":\"{kind}\",") + "]}";
        Assert.Equal(free, Assert.Single(Catalogue.Read(Encoding.UTF8.GetBytes(With(Offers(price))))).Free);
        Assert.False(Assert.Single(Catalogue.Read(Encoding.UTF8.GetBytes(With("")))).Free);
    }

    [Fact]
    public void A_game_of_the_store_is_read()
    {
        var p = Assert.Single(Catalogue.Read(Encoding.UTF8.GetBytes("{\"Products\":[" + Product("9AAAAAAAAAA1", "Stone™ Age (PC)") + "," + Product("9AAAAAAAAAA2", "Extra", "Durable") + "]}")));
        Assert.Equal(("9AAAAAAAAAA1", "Stone Age", "One. Two.", "Maker", 4.5, 500L), (p.Id, p.Title, p.About, p.Maker, p.Rating, p.Size));
        Assert.Equal("https://store-images.s-microsoft.com/image/tall", p.Tall);
        Assert.Null(p.Square); // Not from the store.
        Assert.Equal(2024, p.Released!.Value.Year);
    }

    [Fact]
    public async Task Game_pass_is_asked_for_once_and_known_afterwards()
    {
        var ids = Enumerable.Range(0, 45).Select(i => $"9AAAAAAAA{i:000}").ToList();
        var net = new Net(url => url.Contains("/sigls/") ? "[{\"siglId\":\"x\"}," + string.Join(',', ids.Select(i => $"{{\"id\":\"{i}\"}}")) + "]"
            : "{\"Products\":[" + string.Join(',', ids.Where(url.Contains).Select(i => Product(i, "Game " + i))) + "]}");
        using (var c = new Catalogue(_folder, _ => { }, net))
        {
            var parts = 0;
            Assert.Equal(45, (await c.GamePass(_ => parts++)).Count);
            Assert.Equal(4, net.Asked.Count); // The list and three parts.
            Assert.True(parts > 0);
            await c.GamePass();
            Assert.Equal(4, net.Asked.Count);
        }
        var off = new Net(_ => null);
        using var again = new Catalogue(_folder, _ => { }, off);
        Assert.Equal(45, (await again.Known()).Count);
        Assert.Equal(45, (await again.GamePass()).Count);
        Assert.Empty(off.Asked);
        Assert.Empty(await again.Of(["9ZZZZZZZZZZ9"])); // The store is away.
    }

    [Fact]
    public async Task A_damaged_file_is_no_reason_to_stop()
    {
        File.WriteAllText(Path.Combine(_folder, "catalogue.json"), "{");
        File.WriteAllText(Path.Combine(_folder, "played.json"), "{");
        using var c = new Catalogue(_folder, _ => { }, new Net(_ => null));
        Assert.Empty(await c.Known());
        Assert.Equal(TimeSpan.Zero, new Played(_folder, _ => { }).Time("a"));
    }

    [Fact]
    public void A_run_counts_once()
    {
        var p = new Played(_folder, _ => { });
        var start = new DateTime(2026, 12, 1, 20, 0, 0, DateTimeKind.Utc);
        p.Add("game", start, start.AddMinutes(60));
        p.Note("game", new(start.AddSeconds(5), TimeSpan.FromMinutes(59))); // The same run, as Windows saw it.
        Assert.Equal(60, p.Time("game").TotalMinutes);
        var other = new LastRun(start.AddDays(1), TimeSpan.FromMinutes(30)); // Started elsewhere.
        p.Note("game", other);
        p.Note("game", other);
        p.Note("game", new(start.AddDays(2), TimeSpan.FromSeconds(3))); // Closed at once.
        var kept = new Played(_folder, _ => { });
        Assert.Equal(90, kept.Time("GAME").TotalMinutes);
        Assert.Equal(start.AddDays(1).AddMinutes(30), kept.Last("game"));
    }

    [Theory]
    [InlineData(@"C:\XboxGames\Halo\Content\halo.exe", @"C:\XboxGames\Halo", true)]
    [InlineData(@"C:\XboxGames\Halo 2\halo.exe", @"C:\XboxGames\Halo", false)]
    [InlineData(@"C:\Windows\x.exe", "", false)]
    public void A_program_belongs_to_the_folder_it_is_in(string file, string folder, bool inside) => Assert.Equal(inside, Pc.Inside(file, folder));

    /// <summary>Only reads. A PC without the Xbox app has no games and an empty queue.</summary>
    [Fact]
    public void This_pc_can_be_read()
    {
        var said = new List<string>();
        var pc = new Pc(said.Add);
        foreach (var g in pc.Games())
        {
            Assert.Contains("!", g.Start);
            Assert.NotEmpty(g.Name);
            pc.Runs(g);
            pc.Last(g.Family);
        }
        Assert.All(pc.Fetches(), f => Assert.InRange(f.Share, 0, 1));
        Assert.False(pc.OpenPage("9AAA&x=1"));
    }
}
