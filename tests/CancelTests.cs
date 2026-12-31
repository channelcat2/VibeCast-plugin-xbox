using System.Diagnostics;
using System.IO;
using VibeCast.Shelf;
using Xunit;

namespace VibeCast.Xbox.Tests;

/// <summary>What Cancel ends, with real programs: copies of one that only waits.</summary>
public sealed class CancelTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("vibecast-cancel-").FullName;
    private readonly List<Process> _all = [];

    private Process Run(string file)
    {
        file = Path.Combine(_root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), file, true);
        var p = Process.Start(new ProcessStartInfo(file, "-n 600 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        _all.Add(p);
        return p;
    }

    public void Dispose()
    {
        foreach (var p in _all) { try { p.Kill(); p.WaitForExit(); } catch (InvalidOperationException) { } p.Dispose(); }
        for (var i = 0; ; i++) try { Directory.Delete(_root, true); return; } catch (Exception e) when (i < 100 && e is (IOException or UnauthorizedAccessException)) { Thread.Sleep(50); } // Windows holds on to a program for a moment.
    }

    [Fact]
    public void Cancel_ends_nothing_but_the_games_own_new_programs()
    {
        Process[] others = [Run(@"App\XboxPcApp.exe"), Run(@"App\GamingServices.exe"), Run(@"App\GamingServicesUI.exe"), Run(@"XboxGames\Game 2\game.exe")];
        var before = Run(@"XboxGames\Game\server.exe"); // Of the game too, but there before Play was pressed.
        Thread.Sleep(50);
        var pressed = DateTime.Now;
        var (game, helper, late) = (Run(@"XboxGames\Game\game.exe"), Run(@"XboxGames\Game\bin\helper.exe"), Run(@"Tools\GameBar.exe"));
        var here = new Installed("Fam.Game", "Fam.Game!Game", "Game", null, Path.Combine(_root, @"XboxGames\Game"), null, DateTime.UtcNow);
        var how = new XboxLaunch(new Pc(_ => { }), here, "").How();

        // As the store starts it, it belongs to a client, and nothing is ended at all.
        Assert.All(new[] { before, game, helper }, p => Assert.True(how.Mine(p.Id)));
        Assert.All([.. others, late], p => Assert.False(how.Mine(p.Id)));
        Assert.Empty(GameRun.EndOwn(how, pressed));
        Assert.All(_all, p => Assert.False(p.HasExited));

        // One that VibeCast has started itself: its own programs, from Play on.
        Assert.Equal(new[] { game.Id, helper.Id }.Order(), GameRun.EndOwn(how with { Client = "" }, pressed).Order());
        Assert.True(game.WaitForExit(30_000) && helper.WaitForExit(30_000));
        Assert.All([.. others, before, late], p => Assert.False(p.HasExited));
    }
}
