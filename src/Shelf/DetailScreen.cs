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
        _shelf.Store.Watch(false);
    }

    private void Paint(bool moving)
    {
        _history.Text = Pieces.History(_game);
        _state.Text = Pieces.State(_game) is { } s ? s + (_game.Detail is null ? "" : "  ·  " + _game.Detail) : "";
        _state.Foreground = _game.State == GameState.Away ? Ui.Dim : Ui.Accent;
        _state.Visibility = _state.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _bar.Visibility = _game.Coming ? Visibility.Visible : Visibility.Collapsed;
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

/// <summary>Stands behind a game: while it starts, while it runs, and for a moment after it.</summary>
internal sealed class RunScreen : Screen
{
    private readonly Shelf _shelf;
    private readonly GameRun _run;
    private readonly HeroBack _back = new(1080, 0.5);
    private readonly TextBlock _title, _detail = Ui.Label("", 25, Pieces.Words, maxWidth: 1100);
    private readonly ChipRow _chips = new() { Active = true, Margin = new Thickness(0, 40, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
    private bool _closed;

    public RunScreen(Shelf shelf, GameRun run)
    {
        (_shelf, _run) = (shelf, run);
        Background = Ui.Background;
        Children.Add(_back);
        _title = Ui.Label("", 52, bold: true, maxWidth: 1400);
        foreach (var t in new[] { _title, _detail }) (t.HorizontalAlignment, t.TextAlignment) = (HorizontalAlignment.Center, TextAlignment.Center);
        var words = Ui.Stack(_title, _detail.Margin(0, 16, 0, 0), _chips);
        (words.VerticalAlignment, words.Margin) = (VerticalAlignment.Bottom, new Thickness(0, 0, 0, 130));
        Children.Add(words);
        _back.Show(shelf.Pictures.Load(run.Game.Hero, ShelfScreen.HeroWidth(shelf, this)));
        _run.Changed += Paint;
        Paint();
    }

    /// <summary>Nothing is downloaded and no notice comes up.</summary>
    public override bool Busy => !_run.Over;

    private void Paint()
    {
        if (_closed) return;
        _chips.Clear();
        var place = _run.Place;
        switch (_run.Phase)
        {
            case RunPhase.Starting:
                (_title.Text, _detail.Text) = (place is null ? $"Starting {_run.Game.Title}" : $"Opening {place}", place is null && _run.Game.State == GameState.Update ? "Its update is loaded first, which can take a while." : "One moment.");
                break;
            case RunPhase.Playing:
                (_title.Text, _detail.Text) = (place is null ? $"{_run.Game.Title} is running" : $"{place} is open", place is null ? "It goes on while you are here." : $"Go on there with {_run.Game.Title}.");
                _chips.Add(place is null ? "Back to the game" : $"Back to {place}", _run.Return, 26);
                _chips.Add(place is null ? "Leave it running" : "Close this", _shelf.Host.CloseScreen, 26);
                break;
            case RunPhase.Failed:
                (_title.Text, _detail.Text) = (place is null ? $"{_run.Game.Title} did not start" : $"{place} did not open", _run.Why ?? "");
                _chips.Add("OK", _shelf.Host.CloseScreen, 26);
                break;
            default:
                // Later, for this may be in the middle of its start.
                _shelf.Host.Later(() => { if (!_closed && IsVisible) _shelf.Host.CloseScreen(); });
                break;
        }
    }

    /// <summary>The game may have ended while something else was in front.</summary>
    public override void OnShown() => Paint();

    public override void Close()
    {
        _closed = true;
        _run.Changed -= Paint;
    }

    public override bool OnNav(Nav key)
    {
        if (_chips.Children.Count > 0 && _chips.OnNav(key)) return true;
        if (key is Nav.Play or Nav.PlayPause && _run.Phase == RunPhase.Playing) { _run.Return(); return true; }
        return key is Nav.Up or Nav.Down or Nav.Left or Nav.Right or Nav.Select;
    }
}
