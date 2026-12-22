using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace VibeCast.Xbox;

/// <summary>A PC game as Microsoft's store describes it. Pictures are https addresses without a size.</summary>
internal sealed record Product(string Id, string Title)
{
    public string? Package { get; init; }
    public string About { get; init; } = "";
    public string Maker { get; init; } = "";
    public string Kind { get; init; } = "";
    public DateTime? Released { get; init; }
    public double Rating { get; init; }
    public long Size { get; init; }
    /// <summary>Anybody can have it for nothing.</summary>
    public bool Free { get; init; }
    /// <summary>Two by three, with the title on it.</summary>
    public string? Tall { get; init; }
    /// <summary>16 by 9, without words.</summary>
    public string? Wide { get; init; }
    public string? Square { get; init; }
    /// <summary>Pictures from the game.</summary>
    public List<string> Scenes { get; init; } = [];
}

/// <summary>Microsoft's public lists: what PC Game Pass has, and what the store says about each game. No account is needed for them.</summary>
internal sealed class Catalogue(string folder, Action<string> log, HttpMessageHandler? net = null) : IDisposable
{
    private const string Store = "https://displaycatalog.mp.microsoft.com/v7.0/", PcGames = "fdd9e2a7-0fee-49f6-ad69-4354098401ff";
    private const int AtOnce = 20;
    private static readonly TimeSpan Fresh = TimeSpan.FromHours(20), Keep = TimeSpan.FromDays(14);

    private sealed record Kept(DateTime When, Product Product);
    private sealed record Saved(string Place, DateTime ListRead, List<string> List, Dictionary<string, Kept> Products);

    private readonly HttpClient _http = new(net ?? new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(8), AutomaticDecompression = System.Net.DecompressionMethods.All })
        { Timeout = TimeSpan.FromSeconds(40), DefaultRequestHeaders = { { "User-Agent", "VibeCast" } } };
    private readonly string _file = Path.Combine(folder, "catalogue.json");
    private readonly SemaphoreSlim _one = new(1, 1);
    private Saved? _saved;

    /// <summary>The country and language of Windows, since both prices and what Game Pass has differ.</summary>
    internal static (string Market, string Language) Place()
    {
        var language = CultureInfo.CurrentUICulture.Name is { Length: >= 5 } n ? n : "en-US";
        try { return (RegionInfo.CurrentRegion.TwoLetterISORegionName is { Length: 2 } r && !char.IsDigit(r[0]) ? r : "US", language); }
        catch (ArgumentException) { return ("US", language); }
    }

    private static string Where => Place() is var (m, l) ? $"market={m}&languages={l},en-us,neutral" : "";

    /// <summary>What was known the last time, at once. Empty at the first start.</summary>
    public async Task<List<Product>> Known()
    {
        await _one.WaitAsync();
        try { return Listed(await Load()); }
        finally { _one.Release(); }
    }

    private static List<Product> Listed(Saved s) => s.List.Select(id => s.Products.GetValueOrDefault(id)?.Product).OfType<Product>().ToList();

    /// <summary>All of PC Game Pass. Asks only for what is new or old, and tells after each part so that a page can fill as it comes.</summary>
    public async Task<List<Product>> GamePass(Action<List<Product>>? part = null, CancellationToken ct = default)
    {
        await _one.WaitAsync(ct);
        try
        {
            var s = await Load();
            if (s.List.Count == 0 || DateTime.UtcNow - s.ListRead > Fresh)
            {
                var (market, language) = Place();
                var ids = ReadList(await _http.GetByteArrayAsync($"https://catalog.gamepass.com/sigls/v2?id={PcGames}&language={language}&market={market}", ct));
                // An answer without games is a fault over there, or a country without Game Pass. The old list is better than none.
                if (ids.Count > 0) _saved = s = s with { List = ids, ListRead = DateTime.UtcNow };
            }
            if (await Fill(s, s.List, part, ct)) Save(s);
            return Listed(s);
        }
        finally { _one.Release(); }
    }

    /// <summary>Certain games, such as those that are installed. The ones nobody knows are left out.</summary>
    public async Task<List<Product>> Of(IEnumerable<string> ids, CancellationToken ct = default)
    {
        var want = ids.Distinct().ToList();
        await _one.WaitAsync(ct);
        try
        {
            var s = await Load();
            try { if (await Fill(s, want, null, ct)) Save(s); }
            catch (HttpRequestException e) { log($"the store does not answer: {e.Message}"); }
            return want.Select(id => s.Products.GetValueOrDefault(id)?.Product).OfType<Product>().ToList();
        }
        finally { _one.Release(); }
    }

    /// <summary>The game a package belongs to. Older games don't say their number themselves.</summary>
    public async Task<Product?> OfPackage(string family, CancellationToken ct = default)
    {
        await _one.WaitAsync(ct);
        try
        {
            var s = await Load();
            if (s.Products.Values.FirstOrDefault(k => string.Equals(k.Product.Package, family, StringComparison.OrdinalIgnoreCase)) is { } kept) return kept.Product;
            var found = Read(await _http.GetByteArrayAsync($"{Store}products/lookup?alternateId=PackageFamilyName&value={Uri.EscapeDataString(family)}&{Where}&fieldsTemplate=Details", ct), anyKind: true).FirstOrDefault();
            if (found is null) return null;
            s.Products[found.Id] = new(DateTime.UtcNow, found);
            Save(s);
            return found;
        }
        finally { _one.Release(); }
    }

    /// <summary>PC games by name, from the whole store.</summary>
    public async Task<List<Product>> Search(string words, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(words)) return [];
        var ids = ReadSuggestions(await _http.GetByteArrayAsync(
            $"{Store}productFamilies/autosuggest?{Where}&query={Uri.EscapeDataString(words.Trim())}&productFamilyNames=Games&platformDependencyName=Windows.Desktop&topProducts=20", ct));
        return ids.Count == 0 ? [] : await Of(ids, ct);
    }

    private async Task<bool> Fill(Saved s, List<string> ids, Action<List<Product>>? part, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var missing = ids.Where(id => !s.Products.TryGetValue(id, out var k) || now - k.When > Keep).Chunk(AtOnce).ToList();
        // A few at a time: 500 games are there in seconds, and the store is not flooded.
        foreach (var wave in missing.Chunk(4))
        {
            var answers = await Task.WhenAll(wave.Select(ids => _http.GetByteArrayAsync($"{Store}products?bigIds={string.Join(',', ids)}&{Where}&fieldsTemplate=Details", ct)));
            var products = await Task.Run(() => answers.SelectMany(a => Read(a)).ToList(), ct);
            foreach (var p in products) s.Products[p.Id] = new(now, p);
            part?.Invoke(Listed(s));
        }
        return missing.Count > 0;
    }

    private async Task<Saved> Load()
    {
        var place = Where;
        if (_saved is { } s && s.Place == place) return s;
        try
        {
            if (File.Exists(_file) && await Task.Run(() => JsonSerializer.Deserialize<Saved>(File.ReadAllBytes(_file))) is { List: not null, Products: not null } read && read.Place == place) return _saved = read;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { log($"what was known about games can't be read: {e.Message}"); }
        return _saved = new(place, default, [], []);
    }

    private void Save(Saved s)
    {
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(_file + ".new", JsonSerializer.SerializeToUtf8Bytes(s));
            File.Move(_file + ".new", _file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"what is known about games can't be saved: {e.Message}"); }
    }

    // ---- Reading the answers ----

    internal static List<string> ReadList(byte[] json)
    {
        using var d = JsonDocument.Parse(json);
        return d.RootElement.EnumerateArray().Select(e => Text(e, "id")).Where(id => id.Length > 0).Distinct().ToList();
    }

    internal static List<string> ReadSuggestions(byte[] json)
    {
        using var d = JsonDocument.Parse(json);
        return Items(d.RootElement, "Results").SelectMany(r => Items(r, "Products")).Where(p => Text(p, "Type") is "Game" or "").Select(p => Text(p, "ProductId")).Where(id => id.Length > 0).Distinct().ToList();
    }

    internal static List<Product> Read(byte[] json, bool anyKind = false)
    {
        using var d = JsonDocument.Parse(json);
        return Items(d.RootElement, "Products").Where(p => anyKind || Text(p, "ProductType") is "Game" or "").Select(One).OfType<Product>().ToList();
    }

    private static Product? One(JsonElement p)
    {
        var (id, words) = (Text(p, "ProductId"), Items(p, "LocalizedProperties").FirstOrDefault());
        if (id.Length == 0 || words.ValueKind != JsonValueKind.Object || Text(words, "ProductTitle") is not { Length: > 0 } title) return null;
        var pictures = Items(words, "Images").Select(i => (Purpose: Text(i, "ImagePurpose"), Uri: Address(Text(i, "Uri")))).Where(i => i.Uri is not null).ToList();
        string? Of(params string[] purposes) => purposes.Select(w => pictures.FirstOrDefault(i => i.Purpose == w).Uri).FirstOrDefault(u => u is not null);
        var market = Items(p, "MarketProperties").FirstOrDefault();
        var more = p.TryGetProperty("Properties", out var props) && props.ValueKind == JsonValueKind.Object ? props : default;
        var size = Items(p, "DisplaySkuAvailabilities").Where(s => s.TryGetProperty("Sku", out _))
            .SelectMany(s => s.GetProperty("Sku").TryGetProperty("Properties", out var sp) ? Items(sp, "Packages") : [])
            .Where(k => Items(k, "PlatformDependencies").Any(d => Text(d, "PlatformName") is "Windows.Desktop" or "Windows.Universal"))
            .Select(k => k.TryGetProperty("MaxDownloadSizeInBytes", out var b) && b.TryGetInt64(out var n) ? n : 0).DefaultIfEmpty().Max();
        return new(id, Clean(title))
        {
            Package = Text(more, "PackageFamilyName") is { Length: > 0 } f ? f : null,
            About = Text(words, "ShortDescription") is { Length: > 0 } a ? a : FirstLines(Text(words, "ProductDescription")),
            Maker = Text(words, "DeveloperName") is { Length: > 0 } m ? m : Text(words, "PublisherName"),
            Kind = Text(more, "Category"),
            Released = DateTime.TryParse(Text(market, "OriginalReleaseDate"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var r) && r.Year is > 1980 and < 2100 ? r : null,
            Rating = Items(market, "UsageData").Where(u => Text(u, "AggregateTimeSpan") == "AllTime").Select(u => u.TryGetProperty("AverageRating", out var a) && a.TryGetDouble(out var v) ? v : 0).FirstOrDefault(),
            Size = size,
            Free = IsFree(p),
            Tall = Of("Poster", "BrandedKeyArt", "BoxArt"),
            Wide = Of("SuperHeroArt", "Hero", "TitledHeroArt", "Screenshot"),
            Square = Of("BoxArt", "FeaturePromotionalSquareArt", "Logo", "Tile"),
            Scenes = [.. pictures.Where(i => i.Purpose == "Screenshot").Select(i => i.Uri!).Distinct().Take(6)],
        };
    }

    /// <summary>
    /// Only what the store sells for 0. A price of 0 stands also beside offers that are not for sale, such as a trial or the licence of somebody
    /// who owns it, so every price that can be bought at has to be 0.
    /// </summary>
    private static bool IsFree(JsonElement p)
    {
        var prices = Items(p, "DisplaySkuAvailabilities")
            .Where(s => s.TryGetProperty("Sku", out var sku) && Text(sku, "SkuType") == "full" && !(sku.TryGetProperty("Properties", out var sp) && sp.ValueKind == JsonValueKind.Object && sp.TryGetProperty("IsTrial", out var t) && t.ValueKind == JsonValueKind.True))
            .SelectMany(s => Items(s, "Availabilities")).Where(a => Items(a, "Actions").Any(x => x.ValueKind == JsonValueKind.String && x.GetString() == "Purchase"))
            .Select(a => a.TryGetProperty("OrderManagementData", out var o) && o.ValueKind == JsonValueKind.Object && o.TryGetProperty("Price", out var m) && m.ValueKind == JsonValueKind.Object && m.TryGetProperty("ListPrice", out var l) && l.TryGetDecimal(out var v) ? v : -1).ToList();
        return prices.Count > 0 && prices.All(v => v == 0);
    }

    /// <summary>A picture in the size it is shown. The store makes it.</summary>
    public static string Sized(string address, int width) => $"{address}?w={width}&q=85";

    /// <summary>Without the signs of trademarks, and without what only tells one edition for Windows from another.</summary>
    internal static string Clean(string title)
    {
        title = title.Replace("™", "").Replace("®", "").Replace("©", "");
        foreach (var tail in new[] { "(PC)", "(Windows)", "for Windows 10", "for Windows", "- Windows 10", "- Windows Edition", "Windows Edition", "(Game Preview)" }) title = title.Replace(tail, "", StringComparison.OrdinalIgnoreCase);
        return string.Join(' ', title.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Replace(" :", ":").Trim(' ', '-');
    }

    private static string FirstLines(string text)
    {
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length <= 320) return text;
        var end = text.LastIndexOf(". ", 320, StringComparison.Ordinal);
        return end > 80 ? text[..(end + 1)] : text[..text.LastIndexOf(' ', 300)] + "…";
    }

    /// <summary>Only pictures of the store itself.</summary>
    private static string? Address(string uri) =>
        Uri.TryCreate(uri.StartsWith("//", StringComparison.Ordinal) ? "https:" + uri : uri, UriKind.Absolute, out var u) && u.Scheme == "https" && (u.Host.EndsWith(".s-microsoft.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".microsoft.com", StringComparison.OrdinalIgnoreCase)) ? u.GetLeftPart(UriPartial.Path) : null;

    private static string Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static IEnumerable<JsonElement> Items(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

    public void Dispose() => _http.Dispose();
}
