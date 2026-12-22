using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace VibeCast.Shelf;

/// <summary>Follows a place softly, at the same pace at every frame rate.</summary>
internal sealed class Follow(double soft = 0.085)
{
    private double _speed;
    public double Now { get; private set; }
    public double To { get; set; }
    public bool Rests => Now == To && _speed == 0;
    public void Jump(double to) => (Now, To, _speed) = (to, to, 0);
    /// <summary>Puts it somewhere on its way, for a way that is too long to be seen.</summary>
    public void From(double now) => Now = now;

    public void Step(double seconds)
    {
        // The exact answer for a spring that just doesn't swing.
        var (w, off) = (1 / soft, Now - To);
        var (k, fall) = (_speed + w * off, Math.Exp(-w * seconds));
        Now = To + (off + k * seconds) * fall;
        _speed = (_speed - w * k * seconds) * fall;
        if (Math.Abs(Now - To) < 0.05 && Math.Abs(_speed) < 2) Jump(To);
    }
}

internal static class Pieces
{
    public static readonly Brush Words = Solid(Color.FromRgb(0xD2, 0xD6, 0xDD));

    public static Brush Solid(Color c, double opacity = 1)
    {
        var b = new SolidColorBrush(c) { Opacity = opacity };
        b.Freeze();
        return b;
    }

    public static Brush Slope(double angle, params (double At, Color Colour)[] stops)
    {
        var b = new LinearGradientBrush(new GradientStopCollection(stops.Select(s => new GradientStop(s.Colour, s.At))), angle);
        b.Freeze();
        return b;
    }

    /// <summary>The colour of the page, more or less of it.</summary>
    public static Color Dark(double much) => Color.FromArgb((byte)(much * 255), 0x0E, 0x10, 0x13);

    /// <summary>A line of words that is cut off with dots, and not wrapped.</summary>
    public static TextBlock OneLine(string text, double size, Brush? colour = null, bool bold = false, double maxWidth = double.PositiveInfinity)
    {
        var t = Ui.Label(text, size, colour, bold, maxWidth);
        t.TextWrapping = TextWrapping.NoWrap;
        return t;
    }

    /// <summary>What stands in for the cover of a game that has none: colours of its own.</summary>
    public static Brush Plain(string title)
    {
        var sum = 17u;
        foreach (var c in title) sum = sum * 31 + c;
        var hue = sum % 360 / 360.0;
        return Slope(60, (0, Hue(hue, 0.42, 0.44)), (1, Hue(hue + 0.09, 0.55, 0.17)));
    }

    private static Color Hue(double h, double s, double v)
    {
        byte C(double n) { var k = (n + h * 6) % 6; return (byte)((v - v * s * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1))) * 255); }
        return Color.FromRgb(C(5), C(3), C(1));
    }

    public static string Ago(DateTime when, DateTime? now = null)
    {
        var days = ((now ?? DateTime.Now).Date - when.Date).Days;
        return days <= 0 ? "today" : days == 1 ? "yesterday" : days < 7 ? $"on {when:dddd}" : when.ToString("MMMM yyyy") is var m && days < 365 ? $"on {when:MMMM d}" : $"in {m}";
    }

    public static string Hours(int minutes) => minutes < 60 ? $"{minutes} min" : minutes < 600 ? $"{minutes / 60.0:0.#} hours" : $"{minutes / 60:N0} hours";

    public static string Bytes(double bytes) => bytes >= 1L << 30 ? $"{bytes / (1L << 30):0.#} GB" : $"{Math.Max(1, bytes / (1 << 20)):0} MB";

    /// <summary>The state in a few words, such as "Downloading, 43 %". Null for a game that is simply there.</summary>
    public static string? State(ShelfGame g)
    {
        if (g.Running) return "Running now";
        var share = g.Share is { } s ? $", {Math.Floor(s * 100):0} %" : "";
        return g.State switch
        {
            GameState.Queued => "Waiting to download" + share, GameState.Installing => "Downloading" + share, GameState.Paused => "Paused" + share,
            GameState.Update => g.Share is null ? "Update waiting" : "Loading its update" + share, GameState.Away => "Not installed", _ => null,
        };
    }

    /// <summary>The pictures and signs are the same, and at most the numbers moved on.</summary>
    public static bool LooksSame(ShelfGame a, ShelfGame b)
    {
        static bool Alike(IReadOnlyList<string> x, IReadOnlyList<string> y) => ReferenceEquals(x, y) || x.SequenceEqual(y);
        return ReferenceEquals(a, b) || a.Title == b.Title && a.Pad == b.Pad && Alike(a.Facts, b.Facts) && Alike(a.Cover, b.Cover) && Alike(a.Hero, b.Hero) && Alike(a.Logo, b.Logo);
    }

    /// <summary>What there is to know at a glance, as a line of small signs.</summary>
    public static WrapPanel Signs(ShelfGame g, double size = 19)
    {
        var line = new WrapPanel();
        void Add(string t) { var b = Ui.Badge(t, size); b.Margin = new Thickness(0, 0, 10, 8); line.Children.Add(b); }
        if (g.Pad is PadUse.Full or PadUse.Partly)
        {
            var icon = MenuIcons.Draw(MenuIcons.Pad, size + 6, Ui.Text, 1.8);
            icon.Margin = new Thickness(0, 1, 9, 0);
            line.Children.Add(new Border
            {
                BorderBrush = Ui.Dim, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(6), Padding = new Thickness(11, 3, 11, 5), Margin = new Thickness(0, 0, 10, 8),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, OneLine(g.Pad == PadUse.Full ? "Controller" : "Some controller use", size, bold: true) } },
            });
        }
        foreach (var f in g.Facts) Add(f);
        return line;
    }

    /// <summary>How long it was played, when, and what is still to be won.</summary>
    public static string History(ShelfGame g)
    {
        var said = new List<string>();
        if (g.Minutes > 0) said.Add($"Played for {Hours(g.Minutes)}" + (g.Played is { } p ? $", last time {Ago(p)}" : ""));
        else if (g.Played is { } only) said.Add($"Last played {Ago(only)}");
        else said.Add("Not played yet");
        if (g.Achievements.Total > 0) said.Add($"{g.Achievements.Done} of {g.Achievements.Total} achievements");
        if (g.Size > 0) said.Add(g.Here ? $"{Bytes(g.Size)} on the disk" : $"needs about {Bytes(g.Size)}");
        return string.Join("  ·  ", said);
    }

    /// <summary>A thin bar for a download.</summary>
    public sealed class Bar : Grid
    {
        private readonly ScaleTransform _size = new(0, 1);
        public Bar(double height)
        {
            Height = height;
            IsHitTestVisible = false;
            Children.Add(new Rectangle { RadiusX = height / 2, RadiusY = height / 2, Fill = Solid(Colors.White, 0.28) });
            Children.Add(new Rectangle { RadiusX = height / 2, RadiusY = height / 2, Fill = Ui.Accent, RenderTransform = _size });
        }
        public void Show(double share, bool moving)
        {
            share = Math.Clamp(share, 0, 1);
            if (moving) Ui.Animate(_size, ScaleTransform.ScaleXProperty, share, 600);
            else { _size.BeginAnimation(ScaleTransform.ScaleXProperty, null); _size.ScaleX = share; }
        }
    }
}

/// <summary>The wide picture of a game at the top of a page, which ends softly in the colour of the page on all sides.</summary>
internal sealed class HeroBack : Grid
{
    private readonly Grid _pictures = new();
    private Image? _now;
    private int _turn;

    /// <param name="high">How high the picture is, on a page 1080 high.</param>
    /// <param name="strong">How much the left side is darkened, where the words are.</param>
    public HeroBack(double high, double strong = 0.94)
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        Background = Ui.Background;
        var all = new Grid { Height = high, VerticalAlignment = VerticalAlignment.Top, ClipToBounds = true };
        all.Children.Add(_pictures);
        all.Children.Add(new Rectangle { Fill = Pieces.Slope(0, (0, Pieces.Dark(1)), (0.1, Pieces.Dark(strong)), (0.42, Pieces.Dark(strong * 0.72)), (0.75, Pieces.Dark(0.12)), (1, Pieces.Dark(0.1))) });
        all.Children.Add(new Rectangle { Fill = Pieces.Slope(90, (0, Pieces.Dark(0.62)), (0.22, Pieces.Dark(0.16)), (0.6, Pieces.Dark(0.3)), (1, Pieces.Dark(1))) });
        Children.Add(all);
    }

    public async void Show(Task<BitmapSource?> picture)
    {
        var turn = ++_turn;
        var p = await picture;
        if (turn != _turn) return;
        Image? next = null;
        if (p is not null)
        {
            next = new Image { Source = p, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0 };
            RenderOptions.SetBitmapScalingMode(next, BitmapScalingMode.Linear);
            _pictures.Children.Add(next);
            Ui.Animate(next, OpacityProperty, 1, 450);
        }
        if (_now is { } old)
        {
            Ui.Animate(old, OpacityProperty, 0, 500, delay: next is null ? 0 : 200);
            _ = Gone(old);
        }
        _now = next;
    }

    private async Task Gone(Image old) { await Task.Delay(800); _pictures.Children.Remove(old); }
}
