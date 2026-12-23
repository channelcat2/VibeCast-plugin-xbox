using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.ApplicationModel.Store.Preview.InstallControl;
using Windows.Management.Deployment;

namespace VibeCast.Xbox;

/// <summary>A game that is on this PC. Start is what Windows starts it by. Store is its number there, when it says one.</summary>
internal sealed record Installed(string Family, string Start, string Name, string? Store, string Folder, string? Icon, DateTime Since);

/// <summary>First puts it before everything else that waits.</summary>
internal enum Turn { Pause, GoOn, Stop, First }
internal enum Stage { Waiting, Downloading, Installing, Paused, Failed }

/// <summary>Something Windows is fetching: how far it is, from 0 to 1, and how much that is.</summary>
internal sealed record Fetching(string Store, string Family, Stage Stage, double Share, long Done, long All, bool Update);

/// <summary>The last time a game ran, as Gaming Services wrote it down.</summary>
internal sealed record LastRun(DateTime When, TimeSpan Long);

/// <summary>What the plugin needs of the PC. Made up in tests, so that no real game is touched.</summary>
internal interface IPc
{
    /// <summary>The Xbox app is here. Games can't be installed without it.</summary>
    bool HasApp { get; }
    List<Installed> Games();
    List<Fetching> Fetches();
    LastRun? Last(string family);
    /// <summary>Starts a game. Says what went wrong, or null.</summary>
    string? Start(Installed game);
    bool Runs(Installed game);
    /// <summary>Whether this process belongs to the game.</summary>
    bool Mine(Installed game, int process);
    /// <summary>Has Windows install a game that is free. Says what went wrong, or null once it is in the queue.</summary>
    /// <param name="free">It is had for nothing, and may first have to be added to the account. Otherwise the account has to have it already, by Game Pass or bought.</param>
    Task<string?> Install(string store, bool free);
    /// <summary>Looks for a newer version of a game and fetches it. True when there is one, false when not, and null when Windows does not say.</summary>
    Task<bool?> Update(string store);
    /// <summary>Changes something that is being fetched. Says what went wrong, or null.</summary>
    string? Change(string store, Turn turn);
    /// <summary>Takes a game off the PC. Says what went wrong, or null.</summary>
    Task<string?> Remove(Installed game);
    /// <summary>The page of a game in the Xbox app, where it is installed. False when it did not open.</summary>
    bool OpenPage(string store);
    bool OpenApp();
}

internal sealed partial class Pc(Action<string> log) : IPc
{
    private const string Services = @"SOFTWARE\Microsoft\GamingServices\", App = "Microsoft.GamingApp_8wekyb3d8bbwe";
    private readonly PackageManager _packages = new();
    private AppInstallManager? _queue;
    private bool _noQueue;

    public bool HasApp => _packages.FindPackagesForUser("", App).Any();

    /// <summary>Gaming Services keeps the MicrosoftGame.config of every game in the registry, which says how it starts and its number in the store.</summary>
    public List<Installed> Games()
    {
        var games = new List<Installed>();
        using var root = Registry.LocalMachine.OpenSubKey(Services + "GameConfig");
        foreach (var full in root?.GetSubKeyNames() ?? [])
        {
            try
            {
                using var config = root!.OpenSubKey(full);
                // Of another Windows user, or already gone.
                if (config is null || _packages.FindPackageForUser("", full) is not { } package) continue;
                using var programs = config.OpenSubKey("Executable");
                var ids = (programs?.GetSubKeyNames() ?? []).Order().Select(n => { using var p = programs!.OpenSubKey(n); return (Id: p?.GetValue("Id") as string, For: p?.GetValue("TargetDeviceFamily") as string, Dev: p?.GetValue("IsDevOnly") is 1); })
                    .Where(p => !string.IsNullOrEmpty(p.Id) && !p.Dev && p.For is null or "" or "PC").Select(p => p.Id!).ToList();
                var entries = package.GetAppListEntries().Select(e => e.AppUserModelId).ToList();
                // The entry of the start menu is what a person would click, so it goes first.
                var start = entries.FirstOrDefault(e => ids.Any(i => e.EndsWith("!" + i, StringComparison.OrdinalIgnoreCase))) ?? entries.FirstOrDefault() ?? (ids.Count > 0 ? $"{package.Id.FamilyName}!{ids[0]}" : null);
                if (start is null) continue; // An add-on.
                using var look = config.OpenSubKey("ShellVisuals");
                var name = look?.GetValue("DefaultDisplayName") as string;
                if (string.IsNullOrWhiteSpace(name) || name.StartsWith("ms-resource", StringComparison.OrdinalIgnoreCase)) name = package.DisplayName;
                games.Add(new(package.Id.FamilyName, start, Catalogue.Clean(name), config.GetValue("StoreId") as string is { Length: 12 } s ? s : null, package.InstalledPath, package.Logo?.IsFile == true ? package.Logo.LocalPath : null, package.InstalledDate.UtcDateTime));
            }
            catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or System.Security.SecurityException) { log($"{full} is left out: {e.Message}"); }
        }
        return games;
    }

    /// <summary>The queue that the Xbox app and the store share. It is only read here. Windows may refuse, and then installs show no progress.</summary>
    public List<Fetching> Fetches()
    {
        if (_noQueue) return [];
        try
        {
            _queue ??= new AppInstallManager();
            var found = new List<Fetching>();
            foreach (var item in _queue.AppInstallItems)
            {
                var s = item.GetCurrentStatus();
                Stage? stage = s.InstallState switch
                {
                    AppInstallState.Completed or AppInstallState.Canceled => null,
                    AppInstallState.Error => Stage.Failed,
                    AppInstallState.Paused or AppInstallState.PausedLowBattery or AppInstallState.PausedWiFiRecommended or AppInstallState.PausedWiFiRequired => Stage.Paused,
                    AppInstallState.Downloading => Stage.Downloading,
                    AppInstallState.Installing or AppInstallState.RestoringData => Stage.Installing,
                    _ => Stage.Waiting,
                };
                if (stage is { } at) found.Add(new(item.ProductId, item.PackageFamilyName, at, Math.Clamp(s.PercentComplete / 100, 0, 1), (long)s.BytesDownloaded, (long)s.DownloadSizeInBytes, item.InstallType == AppInstallType.Update));
            }
            return found;
        }
        catch (UnauthorizedAccessException e) { _noQueue = true; log($"Windows does not tell about installs: {e.Message}"); return []; }
        catch (COMException e) { log($"installs can't be read now: {e.Message}"); return []; }
    }

    /// <summary>
    /// The way the store app goes: a free game is added to the account that the store is signed in with, and then fetched. Nothing is ever bought here:
    /// without a right to the game Windows refuses.
    /// </summary>
    public async Task<string?> Install(string store, bool free)
    {
        try
        {
            _queue ??= new AppInstallManager();
            if (free)
            {
                var got = await _queue.GetFreeUserEntitlementAsync(store, "", "");
                if (got.Status != GetEntitlementStatus.Succeeded) return $"the store did not give it: {got.Status}";
            }
            var items = await _queue.StartProductInstallAsync(store, "", "", "VibeCast", false, false, "", null);
            return items.Count > 0 ? null : "nothing came into the queue";
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { return $"0x{e.HResult:X8} {e.Message}"; }
    }

    public async Task<bool?> Update(string store)
    {
        // Without a network Windows would try for a long time.
        if (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable()) return null;
        try { return await (_queue ??= new AppInstallManager()).SearchForUpdatesAsync(store, "") is not null; }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { log($"no word about an update of {store}: 0x{e.HResult:X8} {e.Message}"); return null; }
    }

    public string? Change(string store, Turn turn)
    {
        try
        {
            _queue ??= new AppInstallManager();
            if (turn == Turn.Pause) _queue.Pause(store);
            else if (turn == Turn.GoOn) _queue.Restart(store);
            else if (turn == Turn.First) _queue.MoveToFrontOfDownloadQueue(store, "");
            else _queue.Cancel(store);
            return null;
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { return $"0x{e.HResult:X8} {e.Message}"; }
    }

    /// <summary>As the settings of Windows do it.</summary>
    public async Task<string?> Remove(Installed game)
    {
        try
        {
            foreach (var package in _packages.FindPackagesForUser("", game.Family).ToList())
                if ((await _packages.RemovePackageAsync(package.Id.FullName)).ExtendedErrorCode is { } e) return $"0x{e.HResult:X8} {e.Message}";
            return null;
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { return $"0x{e.HResult:X8} {e.Message}"; }
    }

    public LastRun? Last(string family)
    {
        using var ids = Registry.LocalMachine.OpenSubKey(Services + @"Store\ContentId");
        using var notes = Registry.LocalMachine.OpenSubKey(Services + @"PackageRepository\Metadata");
        if (notes is null) return null;
        var content = ids?.GetValue(family) as string;
        foreach (var name in notes.GetSubKeyNames().Where(n => n.EndsWith("#" + family, StringComparison.OrdinalIgnoreCase) || content is not null && n.EndsWith("#" + content, StringComparison.OrdinalIgnoreCase)))
        {
            using var note = notes.OpenSubKey(name);
            if (note?.GetValue("LastActivationTime") is long when && when > 0 && note.GetValue("LastSessionTimeMs") is long ms && ms >= 0)
                return new(DateTime.FromFileTimeUtc(when), TimeSpan.FromMilliseconds(ms));
        }
        return null;
    }

    public string? Start(Installed game)
    {
        var manager = (IApplicationActivationManager)new ApplicationActivationManager();
        try
        {
            // The game may take the front from VibeCast, which has it now.
            AllowSetForegroundWindow(-1);
            var result = manager.ActivateApplication(game.Start, null, 0, out _);
            if (result >= 0) return null;
            log($"{game.Start} did not start: 0x{result:X8}");
            return $"Windows could not start it (0x{result:X8}). Try it once in the Xbox app, which says what is missing.";
        }
        finally { Marshal.ReleaseComObject(manager); }
    }

    /// <summary>
    /// Whether anything of the game runs. The program Windows starts is often only a helper that ends soon, so every process counts that
    /// belongs to the package or lies in its folder.
    /// </summary>
    public bool Runs(Installed game)
    {
        var all = Process.GetProcesses();
        try { return all.Any(p => Mine(game, p.Id)); }
        finally { foreach (var p in all) p.Dispose(); }
    }

    public bool Mine(Installed game, int process)
    {
        if (process <= 4) return false;
        var handle = OpenProcess(0x1000, false, process); // Only asks what it is.
        if (handle == 0) return false;
        try
        {
            var length = 0;
            if (GetPackageFamilyName(handle, ref length, null) == 122 && length is > 1 and < 300)
            {
                var family = new char[length];
                return GetPackageFamilyName(handle, ref length, family) == 0 && new string(family, 0, length - 1).Equals(game.Family, StringComparison.OrdinalIgnoreCase);
            }
            var path = new char[1024];
            var size = path.Length;
            return QueryFullProcessImageNameW(handle, 0, path, ref size) && Inside(new string(path, 0, size), game.Folder);
        }
        finally { CloseHandle(handle); }
    }

    internal static bool Inside(string file, string folder) => folder.Length > 3 && file.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    public bool OpenPage(string store) => store.Length == 12 && store.All(char.IsAsciiLetterOrDigit) && Open($"msxbox://game/?productId={store}");
    public bool OpenApp() => Open("msxbox://");

    private bool Open(string address)
    {
        try { AllowSetForegroundWindow(-1); using var _ = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); return true; }
        catch (Win32Exception e) { log($"the Xbox app did not open: {e.Message}"); return false; }
    }

    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")] private class ApplicationActivationManager;
    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string app, [MarshalAs(UnmanagedType.LPWStr)] string? arguments, int options, out int process);
    }
    [DllImport("user32")] private static extern bool AllowSetForegroundWindow(int process);
    [DllImport("kernel32")] private static extern nint OpenProcess(int access, bool inherit, int id);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern int GetPackageFamilyName(nint process, ref int length, [Out] char[]? name);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageNameW(nint process, int flags, [Out] char[] name, ref int size);
}
