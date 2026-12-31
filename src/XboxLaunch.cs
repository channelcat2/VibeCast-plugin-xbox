using VibeCast.Shelf;

namespace VibeCast.Xbox;

/// <summary>
/// Asks Windows whether there is a newer version of a game, which also begins to load it. That takes seconds, so it is asked as soon as somebody
/// looks at the game, and the answer is kept for a while.
/// </summary>
internal sealed class Updates(IPc pc, Func<long>? clock = null)
{
    private const long KeepMs = 30 * 60_000, LostMs = 60_000;
    private readonly Func<long> _clock = clock ?? (() => Environment.TickCount64);
    private readonly Dictionary<string, (long When, Task<bool?> Answer)> _asked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when there is one, which is in the queue then, and null when nobody knows. A game that runs is left alone.</summary>
    public Task<bool?> Ask(Installed game, string store)
    {
        lock (_asked)
        {
            if (_asked.TryGetValue(store, out var a) && _clock() - a.When < (a.Answer.IsCompleted ? KeepMs : LostMs) && !(a.Answer.IsCompleted && a.Answer.Result is null)) return a.Answer;
            var answer = Task.Run(async () =>
            {
                try { return pc.Runs(game) ? null : await pc.Update(store); }
                catch (Exception) { return (bool?)null; } // Not knowing is never a reason to keep somebody from playing.
            });
            _asked[store] = (_clock(), answer);
            return answer;
        }
    }
}

/// <summary>
/// Starts one game, after its update when there is one. Nobody has to wait for that: it can be started without, and it starts by itself when the
/// answer or the update does not come. Look is called on another thread, one call at a time.
/// </summary>
/// <param name="updates">Null when updates are not looked for. One that is just being loaded is waited for all the same.</param>
internal sealed class XboxLaunch(IPc pc, Installed game, string store, Updates? updates = null, Action<string>? log = null, Func<long>? clock = null)
{
    /// <summary>So long Windows may think about whether there is an update. It takes about five seconds.</summary>
    public const int AnswerMs = 12_000;
    /// <summary>An update that has stopped is given so long to go on, and one that was found to show up in the queue.</summary>
    public const int StuckMs = 5000, ShowsUpMs = 3000;
    private const int AskedMs = 1500, AgainMs = 1000, Tries = 10;
    private const int Waiting = 0, Started = 1, GivenUp = 2;

    private readonly Func<long> _clock = clock ?? (() => Environment.TickCount64);
    private int _state;
    private Task<bool?>? _answer;
    private long _begun, _found = -1, _stuck = -1, _tried, _from = -1, _had;
    private int _tries;
    private bool _seen, _pushed;
    private volatile bool _without, _paused, _over;
    private volatile string? _failed;
    private volatile Installed _game = game;
    private GameAction? _now, _skip;

    /// <summary>The game as it is on the PC. After an update it may lie in another folder.</summary>
    public Installed Game => _game;

    private Fetching? Coming => pc.Fetches().FirstOrDefault(f => f.Update && f.Store.Equals(store, StringComparison.OrdinalIgnoreCase));

    public void Start()
    {
        _begun = _clock();
        _now = new("Start now", MenuIcons.Play, () => _without = true);
        _skip = new("Start without updating", MenuIcons.Play, () => _without = true);
        if (updates is null) { if (Coming is { Stage: Stage.Downloading or Stage.Installing }) return; }
        else
        {
            if (Coming is not null) return;
            _answer = updates.Ask(_game, store);
            if (!_answer.IsCompleted)
            {
                // An answer that comes after the start must not disturb the game.
                _answer.ContinueWith(a => { if (a.Result == true && _state == Started && !_over) Pause(); }, TaskScheduler.Default);
                return;
            }
        }
        Go();
        if (_failed is { } why) throw new InvalidOperationException(why);
    }

    public RunNews Look()
    {
        if (_state == GivenUp) return new(false);
        if (_state == Waiting && Wait() is { } news) return news;
        // Right after an update, Windows may need a moment until the game can be started.
        if (_failed is not null && _seen && _tries < Tries)
        {
            if (_clock() - _tried >= AgainMs) Try();
            if (_failed is not null && _tries < Tries) return new(false) { Words = "Finishing update", Loading = true };
        }
        if (_failed is not null) Resume();
        return new(pc.Runs(_game)) { Words = "Starting", Failed = _failed };
    }

    /// <summary>What it waits for, or null once the game was started.</summary>
    private RunNews? Wait()
    {
        var now = _clock();
        var coming = Coming;
        if (_without && coming?.Stage != Stage.Installing)
        {
            if (coming is { Stage: Stage.Waiting or Stage.Downloading }) Pause();
            return Go();
        }
        if (coming is null)
        {
            if (_seen) return Go();
            if (_answer is null) return Go();
            if (!_answer.IsCompleted)
            {
                if (now - _begun < AnswerMs) return new(false) { Words = "Checking for updates", Loading = true, Waits = true, Instead = now - _begun < AskedMs ? null : _now };
                log?.Invoke($"no answer about an update of {_game.Name}, so it starts as it is");
                return Go();
            }
            if (_answer.Result != true) return Go();
            if (_found < 0) _found = now;
            return now - _found >= ShowsUpMs ? Go() : new(false) { Words = "Update available", Loading = true, Waits = true, Instead = _skip };
        }

        _seen = true;
        if (coming.Stage is Stage.Paused or Stage.Failed)
        {
            if (_stuck < 0)
            {
                _stuck = now;
                pc.Change(store, Turn.GoOn);
            }
            else if (now - _stuck >= StuckMs)
            {
                log?.Invoke($"the update of {_game.Name} is {(coming.Stage == Stage.Failed ? "refused" : "paused")}, so it starts as it is");
                return Go();
            }
            return new(false) { Words = "Resuming update", Loading = true, Waits = true, Instead = _skip };
        }
        _stuck = -1;
        if (coming.Stage == Stage.Installing) return new(false) { Words = "Installing update", Share = coming.Share, Loading = true, Waits = true };
        if (coming.Stage == Stage.Waiting)
        {
            if (!_pushed) { _pushed = true; pc.Change(store, Turn.First); }
            return new(false) { Words = "Preparing update", Loading = true, Waits = true, Instead = _skip };
        }
        if (_from < 0 || coming.Done < _had) (_from, _had) = (now, coming.Done);
        var speed = now - _from >= 3000 ? (coming.Done - _had) * 1000.0 / (now - _from) : 0;
        return new(false) { Words = "Downloading update" + (XboxStore.Say(coming, speed) is { } s ? $", {s}" : "") + Left(coming, speed), Share = coming.Share, Loading = true, Waits = true, Instead = _skip };
    }

    /// <summary>What helps to decide whether to wait.</summary>
    private static string Left(Fetching f, double perSecond)
    {
        if (perSecond < 50_000 || f.All <= f.Done) return "";
        var minutes = (f.All - f.Done) / perSecond / 60;
        return minutes < 1 ? ", less than a minute left" : minutes < 90 ? $", about {Math.Ceiling(minutes):0} min left" : $", about {minutes / 60:0.#} hours left";
    }

    private RunNews? Go()
    {
        if (Interlocked.CompareExchange(ref _state, Started, Waiting) != Waiting) return new(false);
        if (_seen && pc.Games().FirstOrDefault(g => g.Family == _game.Family) is { } fresh) _game = fresh;
        Try();
        return null;
    }

    private void Try()
    {
        (_tried, _tries) = (_clock(), _tries + 1);
        _failed = pc.Start(_game);
    }

    /// <summary>While the game runs, its update neither takes the line nor gets in its way.</summary>
    private void Pause()
    {
        if (pc.Change(store, Turn.Pause) is null) _paused = true;
    }

    private void Resume()
    {
        if (!_paused) return;
        _paused = false;
        pc.Change(store, Turn.GoOn);
    }

    /// <summary>Somebody left before it started. The update goes on. False when the game was already asked for.</summary>
    public bool GiveUp() => Interlocked.CompareExchange(ref _state, GivenUp, Waiting) == Waiting;

    /// <summary>For the pages. Windows starts the game for the Xbox app, so Cancel never ends a program.</summary>
    public Launch How(Action<TimeSpan>? ended = null) => new(Start, Look, id => pc.Mine(_game, id)) { Client = "the Xbox app", Programs = XboxStore.Programs, GiveUp = GiveUp, Ended = ended };

    /// <summary>The game is over, so an update that was put off can go on.</summary>
    public void Ended()
    {
        _over = true;
        Resume();
    }
}
