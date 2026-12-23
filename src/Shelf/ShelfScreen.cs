using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace VibeCast.Shelf;

/// <summary>
/// All games, as their covers. The game in focus tells about itself above, in front of its own picture. Only the covers in view exist, so a
/// thousand games move as lightly as ten.
/// </summary>
internal sealed class ShelfScreen : Screen
{
    internal const double Edge = 90, CardW = 199, CardH = 298, Gap = 21, LineH = CardH + 30, HeadH = 50, Top = 520;

    internal sealed class Line(string? heading, List<ShelfGame> games)
    {
        public string? Heading => heading;
        public List<ShelfGame> Games => games;
        public double Y;
        public double High => LineH + (heading is null ? 0 : HeadH);
        public int At;
        /// <summary>Where the cover in focus had it moved to, once it was shown.</summary>
        public double Scrolled;
        public bool Placed;
        public readonly Follow Slide = new();
        public Canvas? Box, Strip;
        public readonly TranslateTransform Move = new(Edge, 0);
        public readonly Dictionary<int, Card> Cards = [];
    }

    private readonly Shelf _shelf;
    private readonly HeroBack _back = new(660);
    private readonly Grid _content = new(), _hero = new() { Margin = new Thickness(Edge, 118, Edge, 0), VerticalAlignment = VerticalAlignment.Top, Height = 358 };
    private readonly Canvas _view = new() { Margin = new Thickness(0, Top - 40, 0, 0) }, _lines = new();
    private readonly TranslateTransform _scroll = new();
    private readonly ChipRow _chips = new() { Margin = new Thickness(40, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _message = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Chip _filter;
    private readonly TextBlock _notice = Pieces.OneLine("", 21, Ui.Dim).Margin(28, 0, 0, 0);
    private ChipRow? _messageChips;
    private List<ShelfGame> _games = [];
    private List<Line> _all = [];
    private int _line, _turn;
    private bool _onChips, _arrived, _moves, _closed;
    private readonly Follow _down = new();
    private readonly Stack<Card> _spare = [];
    private readonly Dictionary<string, List<Card>> _cards = []; // By game. One can be in several lines.
    private Card? _lit;
    private TimeSpan _drawn;
    private long _pressed;
    private string _filled = "";
    private string? _shown;
    private ShelfGame? _told;
    private TextBlock? _history;
    private TextBlock? _state;
    private Pieces.Bar? _bar;
    private DispatcherOperation? _due;

    public ShelfScreen(Shelf shelf)
    {
        _shelf = shelf;
        Background = Ui.Background;
        Children.Add(_back);
        var name = Ui.Label(shelf.Store.Name, 34, bold: true);
        name.VerticalAlignment = VerticalAlignment.Center;
        _filter = _chips.Add("", ChooseFilter, 21);
        _chips.Add("Search", () => _shelf.Host.Open(new SearchScreen(_shelf)), 21);
        _chips.Add("Go to a letter", Letters, 21);
        _chips.Add("Settings", () => _shelf.Host.ShowSettings(_shelf.Host.Manifest.Name), 21);
        _content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Height = 60, Margin = new Thickness(Edge, 38, Edge, 0), VerticalAlignment = VerticalAlignment.Top, Children = { name, _chips, _notice } });
        _notice.VerticalAlignment = VerticalAlignment.Center;
        _content.Children.Add(_hero);
        _lines.RenderTransform = _scroll;
        _view.Children.Add(_lines);
        _content.Children.Add(_view);
        _content.Children.Add(_message);
        Children.Add(_content);
        _chips.Clicked += () => ToChips(true);
        SizeChanged += (_, e) => { if (e.WidthChanged) _view.Clip = new RectangleGeometry(new Rect(0, 16, e.NewSize.Width, 20000)); Fill(); };
        MouseWheel += (_, e) => OnNav(e.Delta > 0 ? Nav.Up : Nav.Down);
        _shelf.Store.Changed += OnStore;
        _shelf.Pictures.Ready += OnPicture;
        _shelf.Pictures.Again();
        IsVisibleChanged += (_, _) => { if (!IsVisible) Rest(); };
        _shelf.Store.Watch(true);
        Fill();
    }

    public override void Close()
    {
        _closed = true;
        _shelf.Store.Changed -= OnStore;
        _shelf.Pictures.Ready -= OnPicture;
        _shelf.Store.Watch(false);
        _turn++;
        Rest();
    }

    /// <summary>Several changes that come at once are one.</summary>
    private void OnStore() => _shelf.Host.Later(() =>
    {
        if (_closed || _due is { Status: DispatcherOperationStatus.Pending }) return;
        _due = Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { if (!_closed) Fill(); });
    });

    public override void OnShown() => Fill();

    // ---- What there is ----

    private void Fill()
    {
        var store = _shelf.Store;
        var filter = store.Filters.FirstOrDefault(f => f.Id == _shelf.Filter) ?? store.Filters[0];
        _filter.Label = filter.Name;
        _notice.Text = store.Notice ?? "";
        var games = _games = [.. store.Games.Where(filter.Has)];
        if (games.Count == 0)
        {
            (_hero.Visibility, _view.Visibility) = (Visibility.Hidden, Visibility.Hidden);
            (_shown, _filled) = (null, "");
            Empty();
            _back.Show(Task.FromResult<BitmapSource?>(null));
            _all = [];
            if (!store.Looked) Say("Looking for your games…", null, null);
            else if (store.Problem is { } p) Say(p.Title, p.Detail, store.Remedy);
            else if (store.Games.Count > 0) Say("Nothing here", $"None of your {store.Games.Count} games fits “{filter.Name}”.", new("Show all games", MenuIcons.Rows, () => Turn(store.Filters[0].Id)));
            else Say("No games yet", $"There are no games in {store.Name} for this account.", store.Remedy);
            return;
        }
        _message.Child = null;
        _messageChips = null;
        (_hero.Visibility, _view.Visibility) = (Visibility.Visible, Visibility.Visible);
        var was = Current;
        var heading = _line < _all.Count ? Section(_line) : null;

        var wide = ActualWidth > 0 ? ActualWidth : _shelf.Wide;
        var columns = Math.Max(2, (int)((wide - 2 * Edge + Gap) / (CardW + Gap)));
        var lines = new List<Line>();
        void Shelve(string name, IEnumerable<ShelfGame> of) { if (of.Take(30).ToList() is { Count: > 0 } l) lines.Add(new(name, l)); }
        if (filter == store.Filters[0])
        {
            Shelve("Downloading", games.Where(g => g.Coming).OrderBy(g => g.State == GameState.Installing ? 0 : 1));
            Shelve("Continue", games.Where(g => g.Here && g.Played is not null).OrderByDescending(g => g.Played));
            if (games.Count > columns * 3)
            {
                Shelve("Installed, not played yet", games.Where(g => g.Here && g.Played is null && g.Minutes == 0));
                Shelve("Played the most", games.Where(g => g.Minutes >= 120).OrderByDescending(g => g.Minutes));
                foreach (var (name, of) in store.Rows(games)) Shelve(name, of);
            }
        }
        for (var i = 0; i < games.Count; i += columns) lines.Add(new(i == 0 ? $"{filter.Name}, {games.Count} in all" : null, games.GetRange(i, Math.Min(columns, games.Count - i))));
        // Mostly the same games are in the same places, and then only what is said about them changes.
        var filled = $"{ActualWidth}x{ActualHeight}|" + string.Join('|', lines.Select(l => $"{l.Heading}:{string.Join(',', l.Games.Select(g => g.Id))}"));
        if (filled == _filled) { Again(lines); return; }
        _filled = filled;
        var y = 40.0;
        foreach (var l in lines) { l.Y = y; y += l.High; }
        Empty();
        (_all, _line) = (lines, 0);
        // The same game stays in focus, in the same part of the page when it is still there.
        if (was is not null)
        {
            var at = Enumerable.Range(0, lines.Count).Where(i => lines[i].Games.Any(g => g.Id == was.Id)).ToList();
            if (at.Count > 0)
            {
                _line = at.FirstOrDefault(i => Section(i) == heading, at[0]);
                _all[_line].At = _all[_line].Games.FindIndex(g => g.Id == was.Id);
            }
        }
        Focus(false);
        TellState(false);
        if (_arrived) return;
        _arrived = true;
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, Prepare);
        // The lines come up one after the other.
        for (var i = 0; i < Math.Min(3, _all.Count); i++)
            if (_all[i].Box is { } box)
            {
                var up = new TranslateTransform();
                box.RenderTransform = up;
                Ui.Move(up, TranslateTransform.YProperty, 0, 620, 80 + i * 90, 130, new QuinticEase { EasingMode = EasingMode.EaseOut });
                Ui.Animate(box, OpacityProperty, 1, 420, 0, 80 + i * 90);
            }
    }

    /// <summary>The same games, with news about some of them, such as how far a download is.</summary>
    private void Again(List<Line> lines)
    {
        var covers = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var (l, fresh) = (_all[i], lines[i].Games);
            for (var c = 0; c < fresh.Count; c++)
            {
                if (ReferenceEquals(l.Games[c], fresh[c])) continue;
                covers |= !ReferenceEquals(l.Games[c].Cover, fresh[c].Cover) && !l.Games[c].Cover.SequenceEqual(fresh[c].Cover);
                l.Games[c] = fresh[c];
                if (l.Cards.TryGetValue(c, out var card)) card.Show(fresh[c], _shelf.Pictures.Cover(fresh[c]), true);
            }
        }
        if (covers) Ahead();
        TellState(true);
    }

    private string? Section(int line) { while (line > 0 && _all[line].Heading is null) line--; return _all[line].Heading?.Split(", ")[0]; }

    private void Say(string title, string? detail, GameAction? remedy)
    {
        var icon = MenuIcons.Draw(MenuIcons.Pad, 150, Ui.PanelHigh, 1.1);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        var t = Ui.Label(title, 42, bold: true).Margin(0, 22, 0, 0);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        var all = Ui.Stack(icon, t);
        if (detail is not null)
        {
            var d = Ui.Label(detail, 24, Ui.Dim, maxWidth: 940).Margin(0, 14, 0, 0);
            (d.HorizontalAlignment, d.TextAlignment) = (HorizontalAlignment.Center, TextAlignment.Center);
            all.Children.Add(d);
        }
        _messageChips = null;
        if (remedy is not null)
        {
            _messageChips = new ChipRow { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 34, 0, 0), Active = !_onChips };
            _messageChips.Add(remedy.Label, remedy.Do);
            _messageChips.Clicked += () => ToChips(false);
            all.Children.Add(_messageChips);
        }
        _message.Child = all;
    }

    private ShelfGame? Current => _line < _all.Count && _all[_line] is { } l && l.At < l.Games.Count ? l.Games[l.At] : null;

    // ---- Moving ----

    public override bool OnNav(Nav key)
    {
        if (_onChips)
        {
            if (_chips.OnNav(key)) return true;
            if (key == Nav.Down) { ToChips(false); return true; }
            return key is Nav.Up or Nav.Left or Nav.Right;
        }
        if (_all.Count == 0)
        {
            if (_messageChips?.OnNav(key) == true) return true;
            if (key == Nav.Up) { ToChips(true); return true; }
            return key is Nav.Down or Nav.Left or Nav.Right;
        }
        var l = _all[_line];
        switch (key)
        {
            case Nav.Left when l.At > 0: l.At--; break;
            case Nav.Right when l.At < l.Games.Count - 1: l.At++; break;
            case Nav.Up when _line == 0: ToChips(true); return true;
            case Nav.Up: Go(_line - 1); break;
            case Nav.Down when _line < _all.Count - 1: Go(_line + 1); break;
            case Nav.PageDown or Nav.PageUp: Leap(key == Nav.PageDown ? 1 : -1); break;
            case Nav.Select: Open(); return true;
            case Nav.Menu when Current is { } g: ShowActions(_shelf, g); return true;
            case Nav.PlayPause or Nav.Play when Current is { Here: true } g && _shelf.Store.Actions(g) is { Count: > 0 } can: can[0].Do(); return true;
            case Nav.Left or Nav.Right or Nav.Down: return true;
            default: return false;
        }
        Sounds.Play(Cue.Move);
        Focus(true);
        return true;
    }

    internal static void ShowActions(Shelf shelf, ShelfGame g) => shelf.Host.ShowMenu(() => shelf.Store.Actions(shelf.Of(g.Id) ?? g).Select(a => new MenuItem(a.Label, a.Do) { Icon = a.Icon }), g.Title,
        new MenuCard(g.Title, Pieces.State(g) ?? Pieces.History(g), shelf.Pictures.Load(g.Cover, 300), g.Loads ? g.Share ?? 0 : 0));

    /// <summary>To another line, to the cover that is nearest to the one in focus.</summary>
    private void Go(int line)
    {
        var x = _all[_line].At * (CardW + Gap) - _all[_line].Scrolled;
        var next = _all[_line = line];
        next.At = Math.Clamp((int)Math.Round((x + next.Scrolled) / (CardW + Gap)), 0, next.Games.Count - 1);
    }

    private int FirstOfAll => _all.FindIndex(l => l.Heading?.EndsWith(" in all") == true);

    /// <summary>To the next part of the page, and among all games to the next letter.</summary>
    private void Leap(int way)
    {
        var first = FirstOfAll;
        if (_line < first || (way < 0 && _line == first && _all[_line].At == 0)) { Go(Math.Clamp(_line + way, 0, _all.Count - 1)); return; }
        if (Current is not { } now) return;
        var at = _games.FindIndex(g => g.Id == now.Id);
        var letter = _games[at].Letter;
        if (way > 0) { while (at < _games.Count - 1 && _games[at].Letter == letter) at++; }
        else
        {
            if (at > 0 && _games[at - 1].Letter != letter) letter = _games[--at].Letter;
            while (at > 0 && _games[at - 1].Letter == letter) at--;
        }
        ToGame(at);
    }

    private void ToGame(int at)
    {
        var first = FirstOfAll;
        var columns = _all[first].Games.Count;
        _line = Math.Min(_all.Count - 1, first + at / columns);
        _all[_line].At = at % columns;
    }

    private void ToLetter(char letter)
    {
        var at = _games.FindIndex(g => g.Letter == letter);
        if (at < 0) return;
        ToChips(false);
        ToGame(at);
        Focus(true);
    }

    public override void OnLetter(char c) => ToLetter(char.ToUpperInvariant(c));

    private void Letters()
    {
        if (_games.Count > 0) _shelf.Host.ShowMenu(() => _games.GroupBy(g => g.Letter).Select(l => new MenuItem(l.Key.ToString(), () => ToLetter(l.Key), Current: Current?.Letter == l.Key) { Value = () => l.Count().ToString() }), "Go to a letter");
    }

    private void ChooseFilter() => _shelf.Host.ShowMenu(() => _shelf.Store.Filters.Select((f, i) => (Filter: f, Count: _shelf.Store.Games.Count(f.Has), First: i == 0)).Where(f => f.Count > 0 || f.First)
        .Select(f => new MenuItem(f.Filter.Name, () => Turn(f.Filter.Id), Current: _filter.Label == f.Filter.Name) { Icon = f.Filter.Icon, Value = () => f.Count.ToString() }), "Which games");

    private void Turn(string filter)
    {
        _shelf.Filter = filter;
        _shelf.FilterChosen?.Invoke(filter);
        Fill();
        ToChips(false);
    }

    private void ToChips(bool on)
    {
        if (_onChips == on) return;
        _onChips = on;
        _chips.Active = on;
        if (_messageChips is not null) _messageChips.Active = !on;
        Focus(true);
    }

    private void Open()
    {
        if (Current is { } g) _shelf.Host.Open(new DetailScreen(_shelf, g));
    }

    // ---- Showing ----

    private double Room => (ActualHeight > 0 ? ActualHeight : _shelf.High) - Top + 40;
    private double Across => (ActualWidth > 0 ? ActualWidth : _shelf.Wide) - 2 * Edge;

    /// <summary>Goes to the game in focus: at once, or in the next frames.</summary>
    private void Focus(bool moving)
    {
        if (_all.Count == 0) return;
        var line = _all[_line];
        var room = Room;
        // The line in focus is the first one in view, unless the end of the page comes before that.
        _down.To = Math.Clamp(line.Y - 40, 0, Math.Max(0, _all[^1].Y + _all[^1].High + 20 - room));
        Place(line);
        if (!moving) { _down.Jump(_down.To); line.Slide.Jump(line.Scrolled); }
        // A long way is not travelled: only its end is seen.
        else if (Math.Abs(_down.To - _down.Now) > room * 3) _down.From(_down.To - Math.Sign(_down.To - _down.Now) * room * 1.5);
        Show();
        var card = _onChips ? null : line.Cards.GetValueOrDefault(line.At);
        if (card != _lit) { _lit?.Lit(false, moving); card?.Lit(true, moving); _lit = card; }
        Ahead();
        if (moving) Move();
        if (Current is { } g && g.Id != _shown) _ = Tell(g, moving);
    }

    /// <summary>Moves a line so far that its cover in focus is in view, with the next one beside it.</summary>
    private void Place(Line l)
    {
        var (x, wide) = (l.At * (CardW + Gap), Across);
        var full = l.Games.Count * (CardW + Gap) - Gap;
        l.Scrolled = Math.Clamp(l.Scrolled, x - Math.Max(0, wide - CardW - (CardW + Gap)), Math.Max(0, x - (l.At > 0 ? CardW + Gap : 0)));
        l.Scrolled = l.Slide.To = Math.Clamp(l.Scrolled, 0, Math.Max(0, full - wide));
        if (l.Placed) return;
        l.Placed = true;
        l.Slide.Jump(l.Scrolled);
    }

    private void Move()
    {
        if (_moves || !IsVisible) return;
        _moves = true;
        _drawn = default;
        CompositionTarget.Rendering += Frame;
    }

    /// <summary>Stands still at the end of the way.</summary>
    private void Rest()
    {
        if (_moves) CompositionTarget.Rendering -= Frame;
        _moves = false;
        _down.Jump(_down.To);
        foreach (var l in _all) l.Slide.Jump(l.Slide.To);
    }

    private void Frame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _drawn) return; // Asked twice for the same picture.
        var passed = _drawn == default ? 1 / 120.0 : Math.Min((now - _drawn).TotalSeconds, 0.05);
        _drawn = now;
        _down.Step(passed);
        var rests = _down.Rests;
        foreach (var l in _all) if (!l.Slide.Rests) { l.Slide.Step(passed); rests &= l.Slide.Rests; }
        Show();
        if (rests) Rest();
    }

    /// <summary>Puts everything where it is now. Lines and covers that come near are made, and those that left are used again.</summary>
    private void Show()
    {
        _scroll.Y = -_down.Now;
        var (top, low, wide) = (_down.Now - LineH, _down.Now + Room + LineH / 2, Across);
        for (var i = 0; i < _all.Count; i++)
        {
            var l = _all[i];
            if (l.Y + l.High <= top || l.Y >= low) { if (l.Box is not null) PutAway(l); continue; }
            if (l.Box is null)
            {
                Place(l);
                l.Box = new Canvas();
                Canvas.SetTop(l.Box, l.Y);
                if (l.Heading is not null)
                {
                    var h = Pieces.OneLine(l.Heading, 25, bold: true);
                    Canvas.SetLeft(h, Edge);
                    l.Box.Children.Add(h);
                }
                l.Strip = new Canvas { RenderTransform = l.Move };
                Canvas.SetTop(l.Strip, l.Heading is null ? 0 : HeadH);
                l.Box.Children.Add(l.Strip);
                _lines.Children.Add(l.Box);
            }
            l.Move.X = Edge - l.Slide.Now;
            var left = Math.Clamp((l.Y + l.High - _down.Now - 40) / (LineH * 0.7), 0, 1); // How much of it is still in view.
            if (_arrived && l.Box.Opacity != left) l.Box.Opacity = left;
            var (from, to) = (Math.Max(0, (int)((l.Slide.Now - Edge) / (CardW + Gap)) - 1), Math.Min(l.Games.Count - 1, (int)((l.Slide.Now + wide + Edge) / (CardW + Gap)) + 1));
            if (l.Cards.Count > to - from + 1 || l.Cards.Count > 0 && (!l.Cards.ContainsKey(from) || !l.Cards.ContainsKey(to)))
                foreach (var gone in l.Cards.Keys.Where(k => k < from || k > to).ToList()) PutAway(l, gone);
            for (var c = from; c <= to; c++)
            {
                if (l.Cards.ContainsKey(c)) continue;
                if (!_spare.TryPop(out var card)) card = Fresh();
                var g = l.Games[c];
                card.Show(g, _shelf.Pictures.Cover(g), false);
                (card.Line, card.Index) = (l, c);
                Canvas.SetLeft(card, c * (CardW + Gap));
                l.Cards[c] = card;
                if (!_cards.TryGetValue(g.Id, out var same)) _cards[g.Id] = same = [];
                same.Add(card);
                l.Strip!.Children.Add(card);
                if (i == _line && c == l.At && !_onChips && _lit is null) { card.Lit(true, false); _lit = card; }
            }
        }
    }

    private Card Fresh()
    {
        var card = new Card();
        card.MouseLeftButtonUp += (s, e) => { e.Handled = true; Click((Card)s); };
        return card;
    }

    /// <summary>Makes some cards while nothing else happens, for the first time somebody runs down the list.</summary>
    private void Prepare()
    {
        if (_spare.Count >= 30 || !IsLoaded) return;
        _spare.Push(Fresh());
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, Prepare);
    }

    private void PutAway(Line l, int index)
    {
        if (!l.Cards.Remove(index, out var card)) return;
        l.Strip!.Children.Remove(card);
        if (_cards.TryGetValue(card.Game!.Id, out var same)) { same.Remove(card); if (same.Count == 0) _cards.Remove(card.Game.Id); }
        card.Lit(false, false);
        if (card == _lit) _lit = null;
        if (_spare.Count < 60) _spare.Push(card);
    }

    private void PutAway(Line l)
    {
        foreach (var c in l.Cards.Keys.ToList()) PutAway(l, c);
        _lines.Children.Remove(l.Box);
        (l.Box, l.Strip) = (null, null);
    }

    private void Empty() { foreach (var l in _all) if (l.Box is not null) PutAway(l); }

    private void Click(Card card)
    {
        var line = _all.IndexOf(card.Line!);
        if (line < 0) return;
        var there = !_onChips && line == _line && card.Line!.At == card.Index;
        ToChips(false);
        (_line, card.Line!.At) = (line, card.Index);
        if (there) { Sounds.Play(Cue.Select); Open(); }
        else Focus(true);
    }

    /// <summary>Asks for the covers in view and for those far around them, the nearest first, so that they are there before anybody gets to them.</summary>
    private void Ahead()
    {
        var near = new List<ShelfGame>();
        var seen = new HashSet<string>();
        var (columns, focus) = ((int)(Across / (CardW + Gap)) + 2, _all[_line]);
        void Take(Line l, int from, int to) { for (var c = Math.Max(0, from); c < Math.Min(l.Games.Count, to); c++) if (seen.Add(l.Games[c].Id)) near.Add(l.Games[c]); }
        Take(focus, focus.At - columns, focus.At + columns * 2);
        for (var d = 1; d <= 12; d++)
            foreach (var i in new[] { _line + d, _line - d })
                if (i >= 0 && i < _all.Count)
                {
                    var at = (int)(_all[i].Scrolled / (CardW + Gap));
                    Take(_all[i], at - 1, at + columns);
                }
        _shelf.Pictures.Want(near, (int)Math.Ceiling(CardW * _shelf.Host.UiScale * VisualTreeHelper.GetDpi(this).DpiScaleX));
    }

    private void OnPicture(string id, BitmapSource picture) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { if (_cards.TryGetValue(id, out var cards)) foreach (var c in cards) c.Take(picture); });

    // ---- What is said about the game in focus ----

    /// <summary>Tells about the game above the covers. While somebody runs through them, nothing here changes.</summary>
    private async Task Tell(ShelfGame g, bool moving)
    {
        (_shown, _told) = (g.Id, g);
        var turn = ++_turn;
        var quick = moving && Environment.TickCount64 - _pressed < 170;
        _pressed = Environment.TickCount64;
        if (quick)
        {
            foreach (var old in _hero.Children.OfType<Grid>()) if (old.Tag is null) { old.Tag = this; Ui.Animate(old, OpacityProperty, 0.25, 160); }
            await Task.Delay(150);
            if (turn != _turn) return;
        }
        var words = new StackPanel { MaxWidth = Math.Min(1120, Across - 200), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
        var title = Ui.Label(g.Title, g.Title.Length > 42 ? 42 : 56, bold: true);
        title.MaxHeight = 140;
        words.Children.Add(title);
        words.Children.Add(Pieces.Signs(g).Margin(0, 14, 0, 8));
        words.Children.Add(_history = Pieces.OneLine(Pieces.History(g), 23, Pieces.Words));
        _state = Pieces.OneLine("", 23, Ui.Accent, true).Margin(0, 14, 0, 0);
        _bar = new Pieces.Bar(6) { Width = 460, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 4) };
        words.Children.Add(_state);
        words.Children.Add(_bar);
        TellState(false);
        foreach (var old in _hero.Children.OfType<Grid>().ToList()) { Ui.Animate(old, OpacityProperty, 0, 160); _ = Later(180, () => _hero.Children.Remove(old)); }
        var page = new Grid { Children = { words } };
        _hero.Children.Add(page);
        if (moving)
        {
            var slide = new TranslateTransform();
            words.RenderTransform = slide;
            Ui.Animate(slide, TranslateTransform.XProperty, 0, 420, 34);
            Ui.Animate(page, OpacityProperty, 1, 260, 0);
            await Task.Delay(200);
            if (turn != _turn) return;
        }
        _back.Show(_shelf.Pictures.Load(g.Hero, HeroWidth(_shelf, this)));
    }

    internal static int HeroWidth(Shelf shelf, Visual on) => Math.Clamp((int)(shelf.Wide * shelf.Host.UiScale * VisualTreeHelper.GetDpi(on).DpiScaleX), 640, 2560);

    private void TellState(bool moving)
    {
        if (_state is null || _bar is null || Current is not { } g || g.Id != _shown) return;
        // Its pictures or signs came after it was shown.
        if (_told is { } told && !Pieces.LooksSame(told, g)) { _ = Tell(g, false); return; }
        if (_history is not null) _history.Text = Pieces.History(g);
        _state.Text = Pieces.State(g) is { } s ? s + (g.Detail is null ? "" : "  ·  " + g.Detail) : "";
        _state.Foreground = g.State == GameState.Away ? Ui.Dim : Ui.Accent;
        _state.Visibility = _state.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _bar.Visibility = g.Loads ? Visibility.Visible : Visibility.Collapsed;
        _bar.Show(g.Share ?? 0, moving);
    }

    private static async Task Later(int ms, Action act) { await Task.Delay(ms); act(); }

    /// <summary>One cover. In focus it comes forward and shines. Shows one game after the other, for making a new one takes longer.</summary>
    internal sealed class Card : Grid
    {
        private readonly ScaleTransform _size = new(1, 1);
        private readonly Border _box, _ring, _wide, _veil;
        private readonly TextBlock _title, _word;
        private readonly Pieces.Bar _bar = new(6) { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(14, 0, 14, 14) };
        private bool _lit, _filled;
        private string? _from; // What its picture was made from.

        public ShelfGame? Game { get; private set; }
        public Line? Line;
        public int Index;

        public Card()
        {
            (Width, Height, Cursor) = (CardW, CardH, Cursors.Hand);
            _title = Ui.Label("", 25, bold: true);
            (_title.Margin, _title.VerticalAlignment, _title.MaxHeight) = (new Thickness(16), VerticalAlignment.Top, 170);
            _box = new Border { CornerRadius = new CornerRadius(12) };
            _wide = new Border { Width = CardW, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 34) };
            _ring = new Border { Margin = new Thickness(-6), CornerRadius = new CornerRadius(17), BorderThickness = new Thickness(4), BorderBrush = Ui.Accent, Visibility = Visibility.Hidden };
            _word = Pieces.OneLine("", 17, bold: true);
            (_word.HorizontalAlignment, _word.VerticalAlignment, _word.Margin) = (HorizontalAlignment.Center, VerticalAlignment.Bottom, new Thickness(8, 0, 8, 26));
            _veil = new Border { CornerRadius = new CornerRadius(12), Background = Pieces.Slope(90, (0, Pieces.Dark(0.42)), (0.6, Pieces.Dark(0.5)), (1, Pieces.Dark(0.92))), Child = new Grid { Children = { _word, _bar } } };
            Children.Add(new Grid { RenderTransform = _size, RenderTransformOrigin = new Point(0.5, 0.5), Children = { _box, _wide, _title, _veil, _ring } });
        }

        /// <param name="moving">It is the same game, with news about it.</param>
        public void Show(ShelfGame g, BitmapSource? picture, bool moving)
        {
            var same = moving && Game?.Id == g.Id && _filled;
            Game = g;
            _veil.Visibility = g.Coming ? Visibility.Visible : Visibility.Collapsed;
            if (g.Coming)
            {
                _word.Text = g.State switch { GameState.Paused => "Paused", GameState.Queued => "Waiting", _ => g.Share is { } s ? $"{Math.Floor(s * 100):0} %" : "Downloading" };
                _bar.Show(g.Share ?? 0, moving);
            }
            Dim();
            if (same)
            {
                // A better picture may have come, or be on its way. Until then the old one stays.
                if (_from == g.Cover.FirstOrDefault()) return;
                if (picture is null) _filled = false;
                else Fill(picture);
                return;
            }
            _filled = false;
            _title.Text = g.Title;
            _title.Visibility = Visibility.Visible;
            _wide.Visibility = Visibility.Collapsed;
            _box.Background = Pieces.Plain(g.Title);
            if (picture is not null) Fill(picture);
        }

        /// <summary>Its picture came after it was shown.</summary>
        public void Take(BitmapSource picture)
        {
            if (_filled) return;
            Fill(picture);
            Ui.Animate(_wide.Visibility == Visibility.Visible ? _wide : _box, OpacityProperty, 1, 200, 0.4);
        }

        private void Fill(BitmapSource picture)
        {
            (_filled, _from) = (true, Game?.Cover.FirstOrDefault());
            var b = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(b, BitmapScalingMode.Linear);
            b.Freeze();
            if (picture.PixelWidth > picture.PixelHeight)
            {
                // Old games have only a wide picture. It keeps its shape, under the title.
                _wide.Height = CardW * picture.PixelHeight / picture.PixelWidth;
                _wide.Background = b;
                _wide.Visibility = Visibility.Visible;
                return;
            }
            _wide.Visibility = Visibility.Collapsed;
            _title.Visibility = Visibility.Collapsed;
            _box.Background = b;
        }

        /// <summary>What isn't installed stands back a little.</summary>
        private void Dim() { _box.Opacity = _wide.Opacity = 1; Opacity = Game is { Here: false, Coming: false } && !_lit ? 0.62 : 1; }

        public void Lit(bool on, bool moving)
        {
            if (on == _lit) return;
            _lit = on;
            Panel.SetZIndex(this, on ? 1 : 0);
            Dim();
            _ring.Visibility = on ? Visibility.Visible : Visibility.Hidden;
            foreach (var p in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
                if (moving) Ui.Move(_size, p, on ? 1.07 : 1, 240, ease: on ? Forward : null);
                else { _size.BeginAnimation(p, null); _size.SetValue(p, on ? 1.07 : 1.0); }
        }
        private static readonly IEasingFunction Forward = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut };
    }
}
