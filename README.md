# Xbox games for VibeCast

A plugin for [VibeCast](https://github.com/channelcat2/VibeCast) that brings the PC games of the Xbox app to the TV.

- Installed games start from VibeCast, which lies right behind the game and is back when it ends.
- Everything in PC Game Pass, with pictures, from Microsoft's public lists.
- Free games, and those of Game Pass or that the account owns, install right away, and can be paused, updated and removed. Where Windows refuses, the Xbox app opens. VibeCast shows how far they are and never buys anything.
- A game gets its update before it starts. VibeCast shows how long that takes, and it can be started without. When Windows gives no answer, or there is no internet, it starts as it is.
- Playtime on this PC is counted by VibeCast. It is not the playtime of the Xbox account.

It asks for no account and no password. So it can't see which games you own that are not installed; look for those in Game Pass or with the search.

## Building

`dotnet build src`, and `dotnet test tests`. `src/Shelf` is a copy of the pages in `VibeCast-plugin-steam`; change them there.

To try it without real games, run a Debug build with `VIBECAST_XBOX_MOCK` naming a file as described in `src/MockPc.cs`.
