using VibeCast.Shelf;

namespace VibeCast.Xbox;

/// <summary>Starts one game. When Windows is just updating it, the start waits for that. Look is called on another thread, one call at a time.</summary>
internal sealed class XboxLaunch(IPc pc, Installed game, string store)
{
    private bool _started;
    private volatile string? _failed;

    private Fetching? Coming => pc.Fetches().FirstOrDefault(f => f.Update && f.Store == store && f.Stage is Stage.Downloading or Stage.Installing);

    public void Start()
    {
        if (Coming is not null) return;
        _started = true;
        if (pc.Start(game) is { } why) throw new InvalidOperationException(why);
    }

    public RunNews Look()
    {
        if (!_started)
        {
            if (Coming is { } f) return new(false) { Words = f.Stage == Stage.Installing ? "Setting up its update" : "Loading its update" + (XboxStore.Say(f, 0) is { } s ? $", {s}" : ""), Share = f.Share, Loading = true };
            _started = true;
            _failed = pc.Start(game);
        }
        return new(pc.Runs(game)) { Words = "Here it comes", Failed = _failed };
    }
}
