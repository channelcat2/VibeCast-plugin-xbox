# Shelf

The pages and the launching that plugins for PC games have in common. The original is in `VibeCast-plugin-steam/src/Shelf`; other plugins carry a copy, made with `tools/shelf.ps1 <plugin folder>`. Change it there, and copy it again.

It needs `VibeCast.Sdk` version 10, WPF and `AllowUnsafeBlocks`, and nothing else. A plugin gives it an `IGameStore` and opens `new ShelfScreen(new Shelf(host, store))`.

- `ShelfGame` is a plain record. When something about a game changed, the store makes a new one, puts it in `Games` and calls `Changed` on any thread. The grid stays as it is and only the cards that are in view are painted again.
- `IGameStore.Actions` gives the buttons of a game's page and the lines of its menu. The first one is what Play on the remote does.
- `Shelf.Play` starts something and stays with it, as a `Launch` says. Until a window of the game is there, VibeCast lies above all others and shows what `Look` says about the start. Then it lies right behind that window, without being minimized, and is in front again when the game has ended. `Mine` says which processes belong to the game. With `Waits` the game has not been asked for yet, and leaving the page gives the start up. When `Asks` says that the client waits for an answer, the client's window is shown.
- `RunSteps` decides all that and knows nothing of Windows, so it is easy to test. `Stand` does it.
- `Shelf.Visit` does the same for a window of another program, such as one that confirms an install.
- `Filters`, `Rows` and `Find` of a store have defaults. `Find` lets the search go on in a shop.
- With `VIBECAST_WINDOW` set, as in every test run, it never takes the keyboard or changes the order of windows, except on the desktop of `tools/unseen.ps1`.
