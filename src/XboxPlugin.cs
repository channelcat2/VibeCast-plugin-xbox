using System.IO;
using System.Text.Json;

namespace VibeCast.Xbox;

internal sealed class XboxSettings
{
    public bool GamePass { get; set; } = true;
    public bool UpdateFirst { get; set; } = true;
    public string Filter { get; set; } = "";

    public static XboxSettings Load(string folder)
    {
        try { return JsonSerializer.Deserialize<XboxSettings>(File.ReadAllText(Path.Combine(folder, "settings.json"))) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save(string folder, Action<string> log)
    {
        try { Directory.CreateDirectory(folder); File.WriteAllText(Path.Combine(folder, "settings.json"), JsonSerializer.Serialize(this)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"the settings can't be saved: {e.Message}"); }
    }
}

/// <summary>The PC games of the Xbox app as an app of VibeCast.</summary>
public sealed class XboxPlugin : IPlugin
{
    private XboxStore? _store;
    private Shelf.Shelf? _shelf;

    public void Start(IPluginHost host)
    {
        IPc pc = new Pc(host.Log);
        System.Net.Http.HttpMessageHandler? net = null;
#if DEBUG
        // Invented games, so that a test run never touches a real one.
        if (Environment.GetEnvironmentVariable("VIBECAST_XBOX_MOCK") is { Length: > 0 } mock) { var made = new MockPc(mock, host.Log); (pc, net) = (made, made.Net); }
#endif
        var settings = XboxSettings.Load(host.Data);
        var store = _store = new XboxStore(host, pc, new Catalogue(host.Data, host.Log, net), new Played(host.Data, host.Log)) { ShowPass = settings.GamePass, UpdateFirst = settings.UpdateFirst };
        store.Shelf = _shelf = new Shelf.Shelf(host, store) { Filter = settings.Filter, FilterChosen = f => { settings.Filter = f; settings.Save(host.Data, host.Log); } };
        host.AddSettings(() =>
        [
            new("Games", MenuIcons.Rows, "Show PC Game Pass", () => "All games that are in PC Game Pass, to look through and to install. Turn it off without a membership. Games on this PC are always shown, and the search finds every PC game in the Microsoft Store.")
                { On = () => settings.GamePass, Do = () => { store.ShowPass = settings.GamePass = !settings.GamePass; settings.Save(host.Data, host.Log); } },
            new("Games", MenuIcons.Update, "Update games before they start", () => "Looks for a newer version when you open the page of a game or start it, and loads it first. You can always start without it. Turn it off to leave updates to the Xbox app.")
                { On = () => settings.UpdateFirst, Do = () => { store.UpdateFirst = settings.UpdateFirst = !settings.UpdateFirst; settings.Save(host.Data, host.Log); } },
            new("Games", MenuIcons.Clock, "Playtime", () => "VibeCast counts the games it starts, and adds the last run of games that were started elsewhere on this PC. The time of your Xbox account is not known to it.") { Value = () => "On this PC", Do = () => { } },
            new("Games", MenuIcons.Leave, "Open the Xbox app", () => "For your account, your membership and where games are installed.") { Do = () => pc.OpenApp() },
        ]);
        host.AddApp(new PluginApp("xbox", new Look("Xbox games", "PC games and Game Pass", Look.Rgb(0x0B3D0B), Look.Rgb(0x2E9E2E), Look.Rgb(0x9BE09B),
            [("M12 2A10 10 0 0 0 5.6 4.3C7.6 4 10 5.4 12 7 14 5.4 16.4 4 18.4 4.3A10 10 0 0 0 12 2M4.3 5.6A10 10 0 0 0 4.9 19C5.4 15.6 7.6 12 10 9.2 7.8 7 5.7 5.6 4.3 5.6M19.7 5.6C18.3 5.6 16.2 7 14 9.2 16.4 12 18.6 15.6 19.1 19A10 10 0 0 0 19.7 5.6M12 11.2C9.4 13.6 6.8 17.4 6.6 20.4A10 10 0 0 0 17.4 20.4C17.2 17.4 14.6 13.6 12 11.2", 1)]),
            () => new Shelf.ShelfScreen(_shelf)));
    }

    public void Stop()
    {
        _shelf?.Dispose();
        _store?.Dispose();
        (_shelf, _store) = (null, null);
    }
}
