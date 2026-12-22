# Shelf

The pages and the launching that plugins for PC games have in common. The original is in `VibeCast-plugin-steam/src/Shelf`; other plugins carry a copy, made with `tools/shelf.ps1 <plugin folder>`. Change it there, and copy it again.

It needs `VibeCast.Sdk` version 4, WPF and `AllowUnsafeBlocks`, and nothing else. A plugin gives it an `IGameStore` and opens `new ShelfScreen(new Shelf(host, store))`.

- `ShelfGame` is a plain record. When something about a game changed, the store makes a new one, puts it in `Games` and calls `Changed` on any thread. The grid stays as it is and only the cards that are in view are painted again.
- `IGameStore.Actions` gives the buttons of a game's page and the lines of its menu. The first one is what Play on the remote does.
- `Shelf.Play` starts something and stays with it: VibeCast steps aside when the game's window is there, and comes back when `alive` has said no for a moment. `Processes.Under(folder)` and `Processes.Of(packageFamily)` are answers for `alive`, for games whose first process ends early.
- `Shelf.Visit` does the same for a window of another program, such as one that confirms an install.
- `Filters`, `Rows` and `Find` of a store have defaults. `Find` lets the search go on in a shop.
- With `VIBECAST_WINDOW` set, as in every test run, it never takes the keyboard.
