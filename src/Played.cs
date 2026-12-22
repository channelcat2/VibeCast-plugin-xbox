using System.IO;
using System.Text.Json;

namespace VibeCast.Xbox;

/// <summary>
/// How long each game was played on this PC. Microsoft only tells that to programs it knows, so VibeCast counts itself: the games it starts,
/// and the last run of each game that Gaming Services wrote down, which covers games started elsewhere.
/// </summary>
internal sealed class Played
{
    internal sealed class Game
    {
        public double Minutes { get; set; }
        public DateTime? Last { get; set; }
        /// <summary>When the run began that was counted last, so that none counts twice.</summary>
        public DateTime? Counted { get; set; }
    }

    private readonly string _file;
    private readonly Action<string> _log;
    private readonly Dictionary<string, Game> _games = new(StringComparer.OrdinalIgnoreCase);

    public Played(string folder, Action<string> log)
    {
        (_file, _log) = (Path.Combine(folder, "played.json"), log);
        try
        {
            if (File.Exists(_file)) foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, Game>>(File.ReadAllText(_file)) ?? []) _games[k] = v;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            log($"the playtimes can't be read: {e.Message}");
            // Kept for a look, instead of being written over.
            try { File.Copy(_file, _file + ".damaged", true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        }
    }

    public TimeSpan Time(string family) => TimeSpan.FromMinutes(_games.GetValueOrDefault(family)?.Minutes ?? 0);
    public DateTime? Last(string family) => _games.GetValueOrDefault(family)?.Last;

    /// <summary>A run that VibeCast saw from its start to its end.</summary>
    public void Add(string family, DateTime start, DateTime end)
    {
        if (end <= start) return;
        var g = Of(family);
        g.Minutes += (end - start).TotalMinutes;
        (g.Last, g.Counted) = (end, end);
        Save();
    }

    public bool IsNew(string family, LastRun run) => run.Long >= TimeSpan.FromSeconds(20) && (_games.GetValueOrDefault(family)?.Counted is not { } c || run.When > c);

    /// <summary>What Gaming Services noted. One that began before the last counted run ended is the same run.</summary>
    public void Note(string family, LastRun run)
    {
        if (!IsNew(family, run)) return;
        var g = Of(family);
        g.Minutes += run.Long.TotalMinutes;
        var end = run.When + run.Long;
        (g.Last, g.Counted) = (g.Last > end ? g.Last : end, run.When);
        Save();
    }

    private Game Of(string family) => _games.TryGetValue(family, out var g) ? g : _games[family] = new();

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file + ".new", JsonSerializer.Serialize(_games));
            File.Move(_file + ".new", _file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log($"the playtimes can't be saved: {e.Message}"); }
    }
}
