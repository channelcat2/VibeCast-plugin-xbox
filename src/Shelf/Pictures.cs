using System.IO;
using System.Net.Http;
using System.Windows.Media.Imaging;

namespace VibeCast.Shelf;

/// <summary>
/// The covers around the one in focus, in memory in the size they are shown in and ready before they come into view. The interface never waits:
/// it asks for what is there, and hears when more is.
/// </summary>
internal sealed class Pictures(IPluginHost host) : IDisposable
{
    private const long Most = 260L << 20;
    private readonly object _lock = new();
    private readonly Dictionary<string, (BitmapSource Picture, long Used)> _ready = [];
    private readonly HashSet<string> _none = [], _reading = [];
    private List<ShelfGame> _near = [];
    private long _bytes, _clock;
    private int _width = 300, _busy;
    private bool _over;

    /// <summary>The cover of this game can be shown now. On another thread.</summary>
    public event Action<string, BitmapSource>? Ready;

    private static string Key(ShelfGame g) => g.Id + "|" + (g.Cover.Count > 0 ? g.Cover[0] : "");

    public BitmapSource? Cover(ShelfGame g)
    {
        lock (_lock)
        {
            if (!_ready.TryGetValue(Key(g), out var r)) return null;
            _ready[Key(g)] = (r.Picture, ++_clock);
            return r.Picture;
        }
    }

    /// <summary>These are near, the nearest first. What was asked for before and is not among them can wait.</summary>
    /// <param name="width">How many pixels wide a cover is on this screen.</param>
    public void Want(List<ShelfGame> near, int width)
    {
        width = Math.Clamp((width + 7) / 8 * 8, 120, 600);
        lock (_lock)
        {
            if (width != _width) { (_width, _bytes) = (width, 0); _ready.Clear(); }
            _near = near;
        }
        for (var i = 0; i < 4; i++) Next();
    }

    private void Next()
    {
        ShelfGame? g;
        int width;
        lock (_lock)
        {
            if (_over || _busy >= 4) return;
            g = _near.FirstOrDefault(n => Key(n) is var k && !_ready.ContainsKey(k) && !_none.Contains(k) && !_reading.Contains(k));
            if (g is null) return;
            _reading.Add(Key(g));
            _busy++;
            width = _width;
        }
        _ = Task.Run(async () =>
        {
            var p = await Load(g.Cover, width);
            lock (_lock)
            {
                _busy--;
                _reading.Remove(Key(g));
                if (p is null) _none.Add(Key(g));
                else if (width == _width && _ready.TryAdd(Key(g), (p, ++_clock)))
                {
                    _bytes += Size(p);
                    if (_bytes > Most)
                    {
                        var near = _near.Select(Key).ToHashSet();
                        foreach (var old in _ready.Where(r => !near.Contains(r.Key)).OrderBy(r => r.Value.Used).Select(r => r.Key).ToList())
                        {
                            if (_bytes < Most * 3 / 4) break;
                            if (_ready.Remove(old, out var gone)) _bytes -= Size(gone.Picture);
                        }
                    }
                }
            }
            if (p is not null) Ready?.Invoke(g.Id, p);
            Next();
        });
    }

    private static long Size(BitmapSource b) => (long)b.PixelWidth * b.PixelHeight * 4;

    /// <summary>What could not be had is tried again, such as after the internet was away.</summary>
    public void Again() { lock (_lock) _none.Clear(); }

    /// <summary>The first of these files and addresses that is there, no wider than needed. A file that is too small to be sharp only counts when nothing better follows.</summary>
    public async Task<BitmapSource?> Load(IReadOnlyList<string> from, int width, CancellationToken ct = default)
    {
        BitmapSource? small = null;
        foreach (var f in from)
        {
            if (ct.IsCancellationRequested) return null;
            try
            {
                if (f.StartsWith("https://", StringComparison.Ordinal)) { if (await host.Picture(f, width, ct) is { } web && (small is null || web.PixelWidth > small.PixelWidth && web.PixelWidth > web.PixelHeight == small.PixelWidth > small.PixelHeight)) return web; }
                else if (await Task.Run(() => File.Exists(f) ? Open(f, width) : null, ct) is { } own)
                {
                    if (own.PixelWidth >= width * 0.72) return small ?? own;
                    small ??= own;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException or NotSupportedException or FileFormatException
                or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException) { }
        }
        return small;
    }

    private static BitmapSource Open(string file, int width)
    {
        using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var full = BitmapDecoder.Create(f, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0].PixelWidth;
        f.Position = 0;
        var b = new BitmapImage();
        b.BeginInit();
        (b.CacheOption, b.CreateOptions, b.StreamSource) = (BitmapCacheOption.OnLoad, BitmapCreateOptions.IgnoreColorProfile, f);
        if (full > width) b.DecodePixelWidth = width;
        b.EndInit();
        b.Freeze();
        return b;
    }

    public void Dispose() { lock (_lock) { _over = true; _ready.Clear(); } }
}
