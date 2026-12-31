using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace VibeCast.Shelf;

/// <summary>Everything about one game, and what can be done with it.</summary>
internal sealed class DetailScreen : Screen
{
    private readonly Shelf _shelf;
    private ShelfGame _game;
    private readonly HeroBack _back = new(820, 0.9);
    private readonly ChipRow _chips = new() { Active = true };
    private readonly TextBlock _history = Ui.Label("", 23, Pieces.Words), _state = Ui.Label("", 24, Ui.Accent, true), _about = Ui.Label("", 25, Pieces.Words);
    private readonly Pieces.Bar _bar = new(8) { Width = 620, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) };
    private readonly Border _name = new() { HorizontalAlignment = HorizontalAlignment.Left };
    private readonly StackPanel _trophies = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 26, 0, 0), Height = 64 };
    private readonly Grid _scene = new() { Width = 640, Height = 360, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly CancellationTokenSource _end = new();
    private readonly Border _signs = new();
    private string _buttons = "";

    public DetailScreen(Shelf shelf, ShelfGame game)
    {
        (_shelf, _game) = (shelf, shelf.Of(game.Id) ?? game);
        Background = Ui.Background;
        Children.Add(_back);
        _name.Child = Ui.Label(_game.Title, _game.Title.Length > 34 ? 50 : 68, bold: true);
        _about.LineHeight = 37;
        _about.MaxHeight = 37 * 6;
        var words = Ui.Stack(_name, _signs.Margin(0, 24, 0, 12), _history, _state.Margin(0, 16, 0, 0), _bar, _about.Margin(0, 22, 0, 0), _chips.Margin(0, 36, 0, 0), _trophies);
        words.VerticalAlignment = VerticalAlignment.Center;
        var columns = new Grid { Margin = new Thickness(90, 40, 90, 40), ColumnDefinitions = { new(), new() { Width = new GridLength(_shelf.Wide > 1500 ? 700 : 0) } } };
        columns.Children.Add(words);
        SetColumn(_scene, 1);
        columns.Children.Add(_scene);
        Children.Add(columns);
        for (var i = 0; i < words.Children.Count; i++)
        {
            var up = new TranslateTransform();
            words.Children[i].RenderTransform = up;
            Ui.Move(up, TranslateTransform.YProperty, 0, 460, 40 + i * 45, 40);
            Ui.Animate(words.Children[i], OpacityProperty, 1, 340, 0, 40 + i * 45);
        }
        _chips.Clicked += () => _chips.Active = true;
        _shelf.Store.Changed += OnStore;
        _shelf.RunChanged += OnRun;
        _shelf.Store.Watch(true);
        _signs.Child = Pieces.Signs(_game, 21);
        Paint(false);
        Pictures();
        Load();
    }

    private void OnStore() => _shelf.Host.Later(() =>
    {
        if (_end.IsCancellationRequested || _shelf.Of(_game.Id) is not { } now || ReferenceEquals(now, _game)) return;
        var same = Pieces.LooksSame(_game, now);
        _game = now;
        Paint(true);
        if (same) return;
        _signs.Child = Pieces.Signs(now, 21);
        Pictures();
    });

    private void OnRun() { if (_shelf.Run?.Game.Id == _game.Id) Paint(true); }

    private async void Pictures()
    {
        var ct = _end.Token;
        _back.Show(_shelf.Pictures.Load(_game.Hero, ShelfScreen.HeroWidth(_shelf, this), ct));
        if (await _shelf.Pictures.Load(_game.Logo, 900, ct) is not { } l || ct.IsCancellationRequested) return;
        var picture = new Image { Source = l, MaxHeight = 210, MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        // Some of them are dark, and need a little light behind them here.
        picture.Effect = new DropShadowEffect { Color = Colors.White, BlurRadius = 30, ShadowDepth = 0, Opacity = 0.3 };
        _name.Child = picture;
        Ui.Animate(picture, OpacityProperty, 1, 300, 0);
    }

    private async void Load()
    {
        var ct = _end.Token;
        GameAbout? a;
        try { a = await _shelf.Store.About(_game, ct); }
        catch (Exception e) { if (e is not OperationCanceledException) _shelf.Host.Log($"nothing about {_game.Title}: {e.Message}"); return; }
        if (a is null || ct.IsCancellationRequested) return;
        if (a.Text is not null) { _about.Text = a.Text; Ui.Animate(_about, OpacityProperty, 1, 300, 0); }
        foreach (var t in a.Trophies.Where(t => t.Icon is not null).Take(9)) _ = Trophy(t, ct);
        await Scenes(a.Scenes, ct);
    }

    private async Task Trophy(Trophy t, CancellationToken ct)
    {
        var box = new Border { Width = 64, Height = 64, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 12, 0), Visibility = Visibility.Collapsed };
        _trophies.Children.Add(box);
        if (t.Icon is null || await _shelf.Pictures.Load([t.Icon], 128, ct) is not { } p) return;
        box.Background = new ImageBrush(p) { Stretch = Stretch.UniformToFill };
        box.Visibility = Visibility.Visible;
    }

    /// <summary>Pictures of the game take turns, for as long as the page is open.</summary>
    private async Task Scenes(IReadOnlyList<string> all, CancellationToken ct)
    {
        if (_shelf.Wide <= 1500) return;
        Border? shows = null;
        var width = (int)(640 * _shelf.Host.UiScale * VisualTreeHelper.GetDpi(this).DpiScaleX);
        for (var i = 0; !ct.IsCancellationRequested && all.Count > 0; i = (i + 1) % all.Count)
        {
            if ((IsVisible || shows is null) && await _shelf.Pictures.Load([all[i]], width, ct) is { } p && !ct.IsCancellationRequested)
            {
                var brush = new ImageBrush(p) { Stretch = Stretch.UniformToFill };
                var next = new Border { CornerRadius = new CornerRadius(18), Background = brush, BorderBrush = Pieces.Solid(Colors.White, 0.16), BorderThickness = new Thickness(1.5) };
                _scene.Children.Add(next);
                Ui.Animate(next, OpacityProperty, 1, 600, 0);
                if (shows is { } before) _ = Gone(before);
                shows = next;
            }
            if (all.Count < 2) return;
            try { await Task.Delay(5200, ct); } catch (OperationCanceledException) { return; }
        }
    }
    private async Task Gone(Border b) { await Task.Delay(650); _scene.Children.Remove(b); }

    public override void OnShown() { if (_shelf.Of(_game.Id) is { } now) _game = now; Paint(false); }

    public override void Close()
    {
        _end.Cancel();
        _shelf.Store.Changed -= OnStore;
        _shelf.RunChanged -= OnRun;
        _shelf.Store.Watch(false);
    }

    private void Paint(bool moving)
    {
        _history.Text = Pieces.History(_game);
        _state.Text = Pieces.State(_game) is { } s ? s + (_game.Detail is null ? "" : "  ·  " + _game.Detail) : "";
        // After a game nobody has to wait for that, but it is good to know before the PC is turned off.
        if (_shelf.Run is { Saving: true } run && run.Game.Id == _game.Id) _state.Text = run.News.Words ?? "Your progress is being saved.";
        _state.Foreground = _game.State == GameState.Away ? Ui.Dim : Ui.Accent;
        _state.Visibility = _state.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _bar.Visibility = _game.Loads ? Visibility.Visible : Visibility.Collapsed;
        _bar.Show(_game.Share ?? 0, moving);
        var can = _shelf.Store.Actions(_game);
        var buttons = string.Join('|', can.Select(a => a.Label));
        if (buttons == _buttons) return; // They do the same as before, also when the numbers move on.
        var at = _buttons == "" ? 0 : _chips.Index;
        _buttons = buttons;
        _chips.Clear();
        for (var i = 0; i < can.Count; i++)
        {
            var n = i;
            _chips.Add(can[i].Label, () => { if (_shelf.Store.Actions(_game) is var now && n < now.Count) now[n].Do(); }, 26);
        }
        _chips.Focus(at);
    }

    public override bool OnNav(Nav key)
    {
        if (_chips.OnNav(key)) return true;
        if (key is Nav.Play or Nav.PlayPause && _game.Here && _shelf.Store.Actions(_game) is { Count: > 0 } can) { can[0].Do(); return true; }
        if (key == Nav.Menu) { ShelfScreen.ShowActions(_shelf, _game); return true; }
        return key is Nav.Up or Nav.Down or Nav.Left or Nav.Right;
    }
}

/// <summary>Stands behind a game: while it starts, while it runs, and for a moment after it. Says what is going on until its window is there.</summary>
internal sealed class RunScreen : Screen
{
    private readonly Shelf _shelf;
    private readonly GameRun _run;
    private readonly HeroBack _back = new(1080, 0.5);
    private readonly TextBlock _title, _detail = Ui.Label("", 25, Pieces.Words, maxWidth: 1100);
    private readonly Pieces.Bar _bar = new(8) { Width = 620, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 26, 0, 0) };
    private readonly ChipRow _chips = new() { Active = true, Margin = new Thickness(0, 40, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Height = 60 };
    private readonly TextBlock _hint = Ui.Label("", 21, Ui.Dim, maxWidth: 1100);
    private string _buttons = "";
    private bool _closed;
    private readonly long _since = Environment.TickCount64;

    public RunScreen(Shelf shelf, GameRun run)
    {
        (_shelf, _run) = (shelf, run);
        Background = Ui.Background;
        Children.Add(_back);
        _title = Ui.Label("", 52, bold: true, maxWidth: 1400);
        foreach (var t in new[] { _title, _detail, _hint }) (t.HorizontalAlignment, t.TextAlignment) = (HorizontalAlignment.Center, TextAlignment.Center);
        var words = Ui.Stack(_title, _detail.Margin(0, 16, 0, 0), _hint.Margin(0, 10, 0, 0), _bar, _chips);
        (words.VerticalAlignment, words.Margin) = (VerticalAlignment.Bottom, new Thickness(0, 0, 0, 110));
        Children.Add(words);
        _back.Show(shelf.Pictures.Load(run.Game.Hero, ShelfScreen.HeroWidth(shelf, this)));
        _run.Attend();
        _run.Changed += Paint;
        Paint();
    }

    /// <summary>Nothing is downloaded and no notice comes up.</summary>
    public override bool Busy => !_run.Over;
    public override bool Behind => !_run.Over;

    private void Paint()
    {
        if (_closed) return;
        var (place, title, news) = (_run.Place, _run.Game.Title, _run.News);
        double? share = null;
        _hint.Text = "";
        var can = new List<(string Label, Action Do)>();
        switch (_run.Phase)
        {
            case RunPhase.Failed:
                (_title.Text, _detail.Text) = (place is null ? $"Couldn't start {title}" : $"Couldn't open {place}", _run.Why ?? "");
                can.Add(("OK", _shelf.Host.CloseScreen));
                if (news.Remedy is { } r) can.Add((r.Label, () => { _shelf.Host.CloseScreen(); r.Do(); }));
                if (place is null && _run.Client.Length > 0) can.Add(($"Open {_run.Client}", _run.ShowClient));
                break;
            case RunPhase.Ended:
                // Later, for this may be in the middle of its start.
                _shelf.Host.Later(() => { if (!_closed && IsVisible) _shelf.Host.CloseScreen(); });
                return;
            case RunPhase.Playing when place is not null:
                (_title.Text, _detail.Text) = ($"{place} is open", $"Continue there with {title}.");
                can.Add(($"Return to {place}", _run.Return));
                can.Add(("Close", _shelf.Host.CloseScreen));
                break;
            case RunPhase.Playing when _run.Shown && !_run.Called && !_run.Coming:
                (_title.Text, _detail.Text) = (title, ""); // Seen for a moment when the game goes. There is nothing to choose then.
                break;
            case RunPhase.Playing when _run.Shown && !_run.Coming:
                (_title.Text, _detail.Text) = ($"{title} is running", "The game keeps running in the background.");
                can.Add(("Return to game", _run.GoBack));
                can.Add(("Keep running", _shelf.Host.CloseScreen));
                can.Add(("Close game", AskClose));
                break;
            default:
                if (place is not null) { (_title.Text, _detail.Text) = ($"Opening {place}", "Please wait…"); break; }
                if (news.Asks is { } asks)
                {
                    (_title.Text, _detail.Text) = ($"{_run.Client} needs your input", asks);
                    can.Add(($"Open {_run.Client}", _run.ShowClient));
                    break;
                }
                (_title.Text, _detail.Text, share) = ($"Starting {title}", news.Words ?? "Please wait…", news.Share);
                if (place is null && !news.Waits) _hint.Text = _run.Stops ? "" : "If you leave, the game keeps starting and waits in the background.";
                if (news.Instead is { } instead) can.Add((instead.Label, instead.Do));
                if (news.Waits) { can.Add(("Play later", _shelf.Host.CloseScreen)); break; }
                if (_run.Stops) can.Add(("Cancel", _shelf.Host.CloseScreen));
                else can.Add(("Browse while waiting", _shelf.Host.CloseScreen));
                if (_run.Slow && _run.Client.Length > 0) can.Add(($"Open {_run.Client}", _run.ShowClient));
                break;
        }
        _bar.Visibility = share is null ? Visibility.Collapsed : Visibility.Visible;
        _bar.Show(share ?? 0, true);
        var buttons = string.Join('|', can.Select(c => c.Label));
        if (buttons == _buttons) return;
        _buttons = buttons;
        _chips.Clear();
        foreach (var (label, act) in can) _chips.Add(label, act, 26);
        _chips.Focus(0);
    }

    private void AskClose() => _shelf.Host.Open(new MessageScreen($"Close {_run.Game.Title}?", "Unsaved progress will be lost.",
        ("Cancel", () => { _shelf.Host.CloseScreen(); _run.GoBack(); }), ("Close game", () => { _shelf.Host.CloseScreen(); _run.Close(); })));

    /// <summary>The game may have ended while something else was in front.</summary>
    public override void OnShown() { _shelf.Standing = this; Paint(); }

    public override void Close()
    {
        _closed = true;
        if (_shelf.Standing == this) _shelf.Standing = null;
        _run.Changed -= Paint;
        _run.Leave();
    }

    public override bool OnNav(Nav key)
    {
        // Somebody who pressed Play twice does not mean the button that has just come up under it.
        if (key == Nav.Select && _run.Coming && Environment.TickCount64 - _since < 1200) return true;
        if (_chips.Children.Count > 0 && _chips.OnNav(key)) return true;
        if (key is Nav.Play or Nav.PlayPause && _run.Phase == RunPhase.Playing) { _run.GoBack(); return true; }
        return key is Nav.Up or Nav.Down or Nav.Left or Nav.Right or Nav.Select;
    }
}
