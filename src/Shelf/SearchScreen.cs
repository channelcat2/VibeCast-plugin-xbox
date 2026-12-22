using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace VibeCast.Shelf;

/// <summary>Finds games by a few letters: on keys at the left with a remote or controller, or typed on a keyboard. The games are beside them at once.</summary>
internal sealed class SearchScreen : Screen
{
    private const int Across = 5, KeysWide = 6;
    private const double Key = 74, KeyGap = 8, Left = 90, Beside = 90 + KeysWide * (Key + KeyGap) + 70, High = 1080;
    private static readonly string[] Keys = [.. "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789".Select(c => c.ToString()), "Space", "Delete"];

    private readonly Shelf _shelf;
    private readonly TextBlock _words = Pieces.OneLine("", 44, bold: true, maxWidth: 480), _count = Ui.Label("", 22, Ui.Dim);
    private readonly Border[] _keys;
    private readonly Canvas _results = new();
    private readonly TranslateTransform _move = new();
    private readonly DispatcherTimer _wait = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private List<ShelfGame> _found = [];
    private List<ShelfScreen.Card> _cards = [];
    private CancellationTokenSource _asking = new();
    private string _text = "";
    private int _key, _at;
    private bool _onResults, _busy;

    public SearchScreen(Shelf shelf)
    {
        _shelf = shelf;
        Background = Ui.Background;
        var board = new Canvas { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(Left, 240, 0, 0) };
        _keys = [.. Keys.Select((k, i) =>
        {
            var label = Ui.Label(k, k.Length > 1 ? 24 : 30, bold: true);
            (label.HorizontalAlignment, label.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
            var box = new Border { Width = k.Length > 1 ? 3 * Key + 2 * KeyGap : Key, Height = Key, CornerRadius = new CornerRadius(12), Background = Ui.Panel, Child = label, Cursor = Cursors.Hand };
            var (x, y) = PlaceOf(i);
            Canvas.SetLeft(box, x);
            Canvas.SetTop(box, y * (Key + KeyGap));
            box.MouseLeftButtonUp += (_, e) => { e.Handled = true; (_onResults, _key) = (false, i); Press(); Paint(); };
            board.Children.Add(box);
            return box;
        })];
        Children.Add(Ui.Stack(Ui.Label($"Search {shelf.Store.Name}", 24, Ui.Dim), _words.Margin(0, 8, 0, 0)).Margin(Left, 100, 0, 0));
        Children.Add(board);
        _results.RenderTransform = _move;
        Children.Add(new Canvas { Margin = new Thickness(Beside - 20, 0, 0, 0), ClipToBounds = true, Children = { _results } });
        _count.VerticalAlignment = VerticalAlignment.Top;
        Children.Add(_count.Margin(Left, 240 + 7 * (Key + KeyGap) + 24, 0, 0));
        _wait.Tick += (_, _) => { _wait.Stop(); Further(); };
        _shelf.Pictures.Ready += OnPicture;
        _shelf.Store.Changed += OnStore;
        Look();
    }

    private static (double X, int Row) PlaceOf(int i) => i < 36 ? (i % KeysWide * (Key + KeyGap), i / KeysWide) : ((i - 36) * 3 * (Key + KeyGap), 6);

    public override void Close()
    {
        _wait.Stop();
        _asking.Cancel();
        _shelf.Pictures.Ready -= OnPicture;
        _shelf.Store.Changed -= OnStore;
    }

    private void OnPicture(string id, BitmapSource p) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { foreach (var c in _cards) if (c.Game?.Id == id) c.Take(p); });
    private void OnStore() => _shelf.Host.Later(() =>
    {
        for (var i = 0; i < _cards.Count; i++)
            if (_shelf.Of(_found[i].Id) is { } now && !ReferenceEquals(now, _found[i])) _cards[i].Show(_found[i] = now, _shelf.Pictures.Cover(now), true);
    });

    /// <summary>Every word has to begin a word of the title, or the letters stand in it as they are. The ones that begin with it come first.</summary>
    internal static List<ShelfGame> Match(IEnumerable<ShelfGame> games, string text)
    {
        static string Bare(string s) => string.Concat(s.Normalize(System.Text.NormalizationForm.FormD).Where(c => char.IsLetterOrDigit(c) || c == ' ')).ToLowerInvariant();
        var (all, asked) = (Bare(text).Trim(), Bare(text).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (asked.Length == 0) return [];
        var close = all.Replace(" ", "");
        return [.. games.Select(g => (Game: g, Title: Bare(g.Title)))
            .Select(g => (g.Game, Rank: g.Title.StartsWith(all) || Bare(g.Game.SortTitle).StartsWith(all) ? 0 : asked.All(w => (" " + g.Title).Contains(" " + w)) ? 1
                : string.Concat(g.Title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w[0])).StartsWith(close) && close.Length > 1 ? 2 : g.Title.Replace(" ", "").Contains(close) ? 3 : 9))
            .Where(g => g.Rank < 9).OrderBy(g => g.Rank).ThenByDescending(g => g.Game.Here).ThenBy(g => g.Game.SortTitle, StringComparer.CurrentCultureIgnoreCase).Select(g => g.Game).Take(60)];
    }

    private void Look()
    {
        _asking.Cancel();
        _asking = new();
        _wait.Stop();
        Show(Match(_shelf.Store.Games, _text), 0);
        _busy = false;
        if (_text.Trim().Length >= 2) _wait.Start();
        Paint();
    }

    /// <summary>Asks the store for more, once nobody has typed for a moment.</summary>
    private async void Further()
    {
        var ct = _asking.Token;
        if (_shelf.Store.Find(_text.Trim(), ct) is not { } more) return;
        _busy = true;
        Paint();
        try
        {
            var have = _found.Select(g => g.Id).ToHashSet();
            var rest = (await more).Where(g => !have.Contains(g.Id)).ToList();
            if (ct.IsCancellationRequested) return;
            Show([.. _found, .. rest], _at);
        }
        catch (Exception e) { if (ct.IsCancellationRequested) return; _shelf.Host.Log($"the search failed: {e.Message}"); }
        _busy = false;
        Paint();
    }

    private void Show(List<ShelfGame> found, int at)
    {
        (_found, _at) = (found, found.Count == 0 ? 0 : Math.Min(at, found.Count - 1));
        if (found.Count == 0) _onResults = false;
        _results.Children.Clear();
        _cards = [.. found.Select((g, i) =>
        {
            var card = new ShelfScreen.Card();
            card.Show(g, _shelf.Pictures.Cover(g), false);
            Canvas.SetLeft(card, 20 + i % Across * (ShelfScreen.CardW + ShelfScreen.Gap));
            Canvas.SetTop(card, 100 + i / Across * ShelfScreen.LineH);
            card.MouseLeftButtonUp += (_, e) => { e.Handled = true; var there = _onResults && _at == i; (_onResults, _at) = (true, i); Paint(); if (there) Open(); };
            _results.Children.Add(card);
            return card;
        })];
        if (found.Count > 0) _shelf.Pictures.Want(found, (int)Math.Ceiling(ShelfScreen.CardW * _shelf.Host.UiScale * VisualTreeHelper.GetDpi(this).DpiScaleX));
    }

    private void Paint()
    {
        _words.Text = _text.Length == 0 ? "…" : _text.EndsWith(' ') ? _text.TrimEnd() + " _" : _text;
        _words.Foreground = _text.Length == 0 ? Ui.Dim : Ui.Text;
        _count.Text = _text.Length == 0 ? "" : _busy ? "Looking further…" : _found.Count switch { 0 => "Nothing found", 1 => "1 game", var n => $"{n} games" };
        for (var i = 0; i < _keys.Length; i++)
        {
            var on = !_onResults && i == _key;
            _keys[i].Background = on ? Ui.Accent : Ui.Panel;
            ((TextBlock)_keys[i].Child).Foreground = on ? Ui.OnAccent : Ui.Text;
        }
        for (var i = 0; i < _cards.Count; i++) _cards[i].Lit(_onResults && i == _at, true);
        var rows = (_found.Count + Across - 1) / Across;
        var to = Math.Clamp((_at / Across - 1) * ShelfScreen.LineH + 60, 0, Math.Max(0, 100 + rows * ShelfScreen.LineH + 20 - High));
        Ui.Animate(_move, TranslateTransform.YProperty, -to, 220);
    }

    private void Press()
    {
        _text = Keys[_key] switch { "Space" => _text.Length > 0 && !_text.EndsWith(' ') ? _text + " " : _text, "Delete" => _text.Length > 0 ? _text[..^1] : "", var k => _text + (_text.Length == 0 || _text.EndsWith(' ') ? k : k.ToLowerInvariant()) };
        Look();
    }

    private void Open() { if (_at < _found.Count) { Sounds.Play(Cue.Select); _shelf.Host.Open(new DetailScreen(_shelf, _found[_at])); } }

    public override void OnLetter(char c) => OnText(c.ToString());
    public override bool OnText(string text)
    {
        if (text.Any(char.IsControl)) return false;
        _onResults = false;
        _text += text;
        Look();
        return true;
    }

    public override bool OnKey(Key key, bool down, bool repeat)
    {
        if (key != System.Windows.Input.Key.Back || _text.Length == 0) return false;
        if (down) { _text = _text[..^1]; Look(); }
        return true;
    }

    public override bool OnNav(Nav key)
    {
        if (_onResults)
        {
            switch (key)
            {
                case Nav.Left when _at % Across == 0: _onResults = false; break;
                case Nav.Left: _at--; break;
                case Nav.Right when _at < _found.Count - 1 && _at % Across < Across - 1: _at++; break;
                case Nav.Up when _at >= Across: _at -= Across; break;
                case Nav.Down when _at / Across < (_found.Count - 1) / Across: _at = Math.Min(_found.Count - 1, _at + Across); break;
                case Nav.Select: Open(); return true;
                case Nav.Menu: ShelfScreen.ShowActions(_shelf, _found[_at]); return true;
                case Nav.Left or Nav.Right or Nav.Up or Nav.Down: return true;
                default: return false;
            }
        }
        else
        {
            var (row, column) = _key < 36 ? (_key / KeysWide, _key % KeysWide) : (6, (_key - 36) * 3);
            switch (key)
            {
                case Nav.Select: Press(); return true;
                case Nav.Rewind or Nav.Previous: _key = 37; Press(); return true; // Delete, wherever it is.
                case Nav.Right when (row < 6 ? column == KeysWide - 1 : _key == 37): if (_found.Count == 0) return true; (_onResults, _at) = (true, 0); break;
                case Nav.Right: _key++; break;
                case Nav.Left when row < 6 ? column > 0 : _key == 37: _key--; break;
                case Nav.Up when row == 6: _key = 30 + column; break;
                case Nav.Up when row > 0: _key -= KeysWide; break;
                case Nav.Down when row < 5: _key += KeysWide; break;
                case Nav.Down when row == 5: _key = column < 3 ? 36 : 37; break;
                case Nav.Left or Nav.Up or Nav.Down: return true;
                default: return false;
            }
        }
        Sounds.Play(Cue.Move);
        Paint();
        return true;
    }
}
