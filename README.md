# Xbox games for VibeCast

A plugin for [VibeCast](https://github.com/channelcat2/VibeCast) that brings the PC games of the Xbox app to the TV.

- Installed games start from VibeCast, which comes back when the game ends.
- Everything in PC Game Pass, with pictures, from Microsoft's public lists.
- Free games install right away. All others are installed in the Xbox app. VibeCast shows how far they are.
- Playtime on this PC is counted by VibeCast. It is not the playtime of the Xbox account.

It asks for no account and no password. So it can't see which games you own that are not installed; look for those in Game Pass or with the search.

## Building

`dotnet build src`, and `dotnet test tests`. `src/Shelf` is a copy of the pages in `VibeCast-plugin-steam`; change them there.

To try it without real games, run a Debug build with `VIBECAST_XBOX_MOCK` naming a file as described in `src/MockPc.cs`.
