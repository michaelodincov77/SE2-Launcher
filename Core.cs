using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace SE2Launcher;

/// <summary>Settings stored next to the launcher in settings.json.</summary>
internal sealed class Settings
{
    public string Server { get; set; } = "";
    /// <summary>Saved servers, picked by name. A cluster (several sector servers) is saved once: any of its addresses works.</summary>
    public List<SavedServer> Servers { get; set; } = new();
    /// <summary>Hide the server address on screen (for streaming and screenshots).</summary>
    public bool HideAddress { get; set; }
    /// <summary>Port of the last server picked in the Join list (0 = none yet).</summary>
    public int JoinPort { get; set; }
    public bool AutoCheckUpdates { get; set; } = true;
    public bool DesktopShortcut { get; set; } = true;
    public bool ShowNames { get; set; } = true;
    public bool BroadcastName { get; set; } = true;
    /// <summary>"ask", "always" or "never": whether crash logs are queued for sending to the server.</summary>
    public string CrashReports { get; set; } = "ask";
    public DateTime LastCrashScanUtc { get; set; } = DateTime.MinValue;

    private static string PathOf => Path.Combine(AppContext.BaseDirectory, "settings.json");

    public static Settings Load()
    {
        try { if (File.Exists(PathOf)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(PathOf)) ?? new Settings(); }
        catch { }
        return new Settings();
    }

    public void Save() => File.WriteAllText(PathOf, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
}

internal sealed class SavedServer { public string Name { get; set; } = ""; public string Address { get; set; } = ""; public override string ToString() => Name; }

/// <summary>Checks GitHub releases and installs launcher + hook updates.</summary>
internal static class Updater
{
    public const string Repo = "michaelodincov77/SE2-Launcher";
    private const string HookAsset = "hook.zip";
    private const string ExeAsset = "SE2Launcher.exe";

    public static string Root => AppContext.BaseDirectory;
    public static string HookDir => Path.Combine(Root, "hook");
    private static string HookVersionFile => Path.Combine(HookDir, "version.txt");

    public static Version LauncherVersion => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

    public static string InstalledHookVersion
    {
        get { try { return File.Exists(HookVersionFile) ? File.ReadAllText(HookVersionFile).Trim() : ""; } catch { return ""; } }
    }

    public sealed record Release(string Tag, Version Version, string Notes, string HookUrl, string ExeUrl);

    private static HttpClient NewClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SE2Launcher", LauncherVersion.ToString(3)));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    public static async Task<Release> GetLatestAsync()
    {
        using HttpClient c = NewClient();
        string json = await c.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest");
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement r = doc.RootElement;
        string tag = r.GetProperty("tag_name").GetString() ?? "";
        string notes = r.TryGetProperty("body", out JsonElement b) ? b.GetString() ?? "" : "";
        string hookUrl = null, exeUrl = null;
        foreach (JsonElement a in r.GetProperty("assets").EnumerateArray())
        {
            string name = a.GetProperty("name").GetString();
            string url = a.GetProperty("browser_download_url").GetString();
            if (string.Equals(name, HookAsset, StringComparison.OrdinalIgnoreCase)) hookUrl = url;
            if (string.Equals(name, ExeAsset, StringComparison.OrdinalIgnoreCase)) exeUrl = url;
        }
        return new Release(tag, ParseVersion(tag), notes, hookUrl, exeUrl);
    }

    public static Version ParseVersion(string tag)
    {
        string t = (tag ?? "").TrimStart('v', 'V');
        return Version.TryParse(t, out Version v) ? v : new Version(0, 0, 0);
    }

    public static bool HookNeedsUpdate(Release r) =>
        r.HookUrl != null && (!File.Exists(Path.Combine(HookDir, "SE2Hook.dll")) || ParseVersion(InstalledHookVersion) < r.Version);

    public static bool LauncherNeedsUpdate(Release r) => r.ExeUrl != null && r.Version > LauncherVersion;

    public static async Task InstallHookAsync(Release r, Action<string> status)
    {
        if (GameLauncher.IsGameRunning()) throw new InvalidOperationException("Close Space Engineers 2 before updating the patch.");
        status("Downloading patch " + r.Tag + " ...");
        using HttpClient c = NewClient();
        byte[] zip = await c.GetByteArrayAsync(r.HookUrl);
        string tmp = Path.Combine(Root, "hook.new");
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        using (var ms = new MemoryStream(zip)) ZipFile.ExtractToDirectory(ms, tmp);
        if (!File.Exists(Path.Combine(tmp, "SE2Hook.dll"))) throw new InvalidDataException("Downloaded patch is missing SE2Hook.dll.");
        Directory.CreateDirectory(HookDir);
        foreach (string f in Directory.GetFiles(tmp))
            File.Copy(f, Path.Combine(HookDir, Path.GetFileName(f)), true);
        Directory.Delete(tmp, true);
        File.WriteAllText(HookVersionFile, r.Tag);
        status("Patch updated to " + r.Tag + ".");
    }

    /// <summary>Downloads the new launcher, then swaps it in with a tiny script once this process exits.</summary>
    public static async Task InstallLauncherAndRestartAsync(Release r, Action<string> status)
    {
        status("Downloading launcher " + r.Tag + " ...");
        using HttpClient c = NewClient();
        byte[] exe = await c.GetByteArrayAsync(r.ExeUrl);
        string self = Environment.ProcessPath ?? Path.Combine(Root, ExeAsset);
        string next = self + ".new";
        File.WriteAllBytes(next, exe);
        string cmd = Path.Combine(Root, "update-launcher.cmd");
        File.WriteAllText(cmd,
            "@echo off\r\n" +
            $"set /a n=0\r\n:wait\r\ntasklist /FI \"PID eq {Environment.ProcessId}\" | find \"{Environment.ProcessId}\" >nul && (set /a n+=1 & if %n% lss 30 (timeout /t 1 >nul & goto wait))\r\n" +
            $"move /y \"{next}\" \"{self}\" >nul\r\n" +
            $"start \"\" \"{self}\"\r\n" +
            "del \"%~f0\"\r\n");
        Process.Start(new ProcessStartInfo("cmd.exe", "/c \"" + cmd + "\"") { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Root });
        status("Restarting launcher ...");
        Application.Exit();
    }
}

/// <summary>Finds and starts Space Engineers 2 with the join patch.</summary>
internal static class GameLauncher
{
    public const string AppId = "1133870";

    public static bool IsGameRunning() => Process.GetProcessesByName("SpaceEngineers2").Length > 0;
    public static bool IsSteamRunning() => Process.GetProcessesByName("steam").Length > 0;

    public static string FindGame2Folder()
    {
        var steamRoots = new List<string>();
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrEmpty(pf86)) steamRoots.Add(Path.Combine(pf86, "Steam"));
        try
        {
            using RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (k?.GetValue("SteamPath") is string sp) steamRoots.Add(sp.Replace('/', '\\'));
        }
        catch { }
        var libs = new List<string>();
        foreach (string s in steamRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            libs.Add(Path.Combine(s, "steamapps"));
            string vdf = Path.Combine(s, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) continue;
            foreach (string line in File.ReadAllLines(vdf))
            {
                if (!line.Contains("\"path\"")) continue;
                string[] parts = line.Split('"');
                if (parts.Length >= 4) libs.Add(Path.Combine(parts[3].Replace(@"\\", @"\"), "steamapps"));
            }
        }
        foreach (string l in libs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string p = Path.Combine(l, "common", "SpaceEngineers2", "Game2");
            if (File.Exists(Path.Combine(p, "SpaceEngineers2.exe"))) return p;
        }
        return null;
    }

    public static string LinkDir => Path.Combine(Updater.Root, "admin-link");

    /// <summary>
    /// The game's window. The process the launcher starts is a small wrapper that starts the real game, which owns the window.
    /// </summary>
    public static IntPtr GameWindow(Process started)
    {
        try { started.Refresh(); if (!started.HasExited && started.MainWindowHandle != IntPtr.Zero) return started.MainWindowHandle; } catch { }
        foreach (Process p in Process.GetProcessesByName("SpaceEngineers2"))
        {
            try { if (p.MainWindowHandle != IntPtr.Zero) return p.MainWindowHandle; } catch { }
            finally { p.Dispose(); }
        }
        return IntPtr.Zero;
    }

    /// <summary>Hands one command to the game, which sends it to the server.</summary>
    public static void SendCommand(string cmd)
    {
        string outDir = Path.Combine(LinkDir, "out");
        Directory.CreateDirectory(outDir);
        int id = 900000 + Random.Shared.Next(99999);
        string tmp = Path.Combine(outDir, id + ".tmp");
        File.WriteAllText(tmp, cmd);
        File.Move(tmp, Path.Combine(outDir, id + ".cmd"), true);
    }

    public static Process Join(string server)
    {
        if (!IsSteamRunning()) throw new InvalidOperationException("Steam is not running. Start Steam, log in, then try again.");
        if (IsGameRunning()) throw new InvalidOperationException("Space Engineers 2 is already running. Close it first.");
        string hook = Path.Combine(Updater.HookDir, "SE2Hook.dll");
        if (!File.Exists(hook)) throw new InvalidOperationException("The join patch is not installed yet. Click 'Check for updates' first.");
        string game2 = FindGame2Folder() ?? throw new InvalidOperationException("Space Engineers 2 was not found in any Steam library. Install it through Steam first.");
        string data = Path.Combine(Updater.Root, "Client");
        Directory.CreateDirectory(data);

        var psi = new ProcessStartInfo(Path.Combine(game2, "SpaceEngineers2.exe"))
        {
            WorkingDirectory = game2,
            UseShellExecute = false,
        };
        foreach (string a in new[] { "-localDedicatedClient", "-enableMultiplayer", "-nosplash", "-appData:" + data })
            psi.ArgumentList.Add(a);
        psi.Environment["SteamAppId"] = AppId;
        psi.Environment["SteamGameId"] = AppId;
        psi.Environment["DOTNET_STARTUP_HOOKS"] = hook;
        psi.Environment["SE2HOOK_LOG"] = Path.Combine(Updater.Root, "hook-client.log");
        psi.Environment["SE2HOOK_CONNECT"] = server;
        psi.Environment["SE2HOOK_NETFIX"] = "1";
        psi.Environment["SE2HOOK_OUTBOX"] = CrashReports.Outbox;
        Directory.CreateDirectory(LinkDir);
        foreach (string old in new[] { "in", "out" }) { try { Directory.Delete(Path.Combine(LinkDir, old), true); } catch { } }
        psi.Environment["SE2HOOK_LINK"] = LinkDir;
        Process p = Process.Start(psi);
        File.AppendAllText(Path.Combine(Updater.Root, "join-history.txt"), $"joined {server} at {DateTime.Now:o} (patch {Updater.InstalledHookVersion})\r\n");
        return p;
    }

    /// <summary>Zips the newest game logs and the patch log to the Desktop; returns the zip path.</summary>
    public static string CollectLogs()
    {
        string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string zipPath = Path.Combine(desk, $"SE2-logs-{Environment.UserName}-{DateTime.Now:yyyyMMdd-HHmm}.zip");
        if (File.Exists(zipPath)) File.Delete(zipPath);
        using ZipArchive zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        string logs = Path.Combine(Updater.Root, "Client", "Temp", "Logs");
        if (Directory.Exists(logs))
            foreach (FileInfo f in new DirectoryInfo(logs).GetFiles("*.log").OrderByDescending(f => f.LastWriteTime).Take(8))
                zip.CreateEntryFromFile(f.FullName, "Logs/" + f.Name);
        foreach (string extra in new[] { "hook-client.log", "join-history.txt" })
        {
            string p = Path.Combine(Updater.Root, extra);
            if (File.Exists(p)) zip.CreateEntryFromFile(p, extra);
        }
        return zipPath;
    }
}

/// <summary>Finds game crashes in the client logs and packages them for the patch to send to the server.</summary>
internal static class CrashReports
{
    public static string Outbox => Path.Combine(Updater.Root, "crash-outbox");
    private static string LogsDir => Path.Combine(Updater.Root, "Client", "Temp", "Logs");

    public static int Pending => Directory.Exists(Outbox) ? Directory.GetFiles(Outbox, "*.zip").Length : 0;

    /// <summary>Main client logs written since <paramref name="sinceUtc"/> that end in a fatal crash.</summary>
    public static List<FileInfo> FindNewCrashes(DateTime sinceUtc)
    {
        var result = new List<FileInfo>();
        if (!Directory.Exists(LogsDir)) return result;
        foreach (FileInfo f in new DirectoryInfo(LogsDir).GetFiles("SpaceEngineers2.DedicatedClient_*.log"))
        {
            if (f.LastWriteTimeUtc <= sinceUtc) continue;
            string n = f.Name;
            if (n.Contains("Render12") || n.Contains("_Stats") || n.Contains("Mission")) continue;
            try
            {
                using var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs);
                string text = sr.ReadToEnd();
                if (text.Contains("A fatal exception was caught")) result.Add(f);
            }
            catch { }
        }
        return result.OrderBy(f => f.LastWriteTimeUtc).ToList();
    }

    /// <summary>Zips one crash (its logs + the tail of the patch log) into the outbox; returns the zip path.</summary>
    public static string Package(FileInfo crashLog)
    {
        Directory.CreateDirectory(Outbox);
        string stamp = crashLog.LastWriteTime.ToString("yyyyMMdd-HHmmss");
        string zipPath = Path.Combine(Outbox, $"crash-{stamp}.zip");
        if (File.Exists(zipPath)) return zipPath;
        string tmp = zipPath + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);
        using (ZipArchive zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            // the crashed session's logs share the name prefix up to the process id
            string prefix = Path.GetFileNameWithoutExtension(crashLog.Name);
            foreach (FileInfo f in crashLog.Directory.GetFiles(prefix + "*.log"))
                AddShared(zip, f.FullName, "Logs/" + f.Name, 4 * 1024 * 1024);
            AddShared(zip, Path.Combine(Updater.Root, "hook-client.log"), "hook-client.log", 512 * 1024);
            AddShared(zip, Path.Combine(Updater.Root, "join-history.txt"), "join-history.txt", 64 * 1024);
        }
        File.Move(tmp, zipPath);
        return zipPath;
    }

    // Adds a file that may still be open by the game; keeps only the last maxBytes.
    private static void AddShared(ZipArchive zip, string path, string entryName, int maxBytes)
    {
        if (!File.Exists(path)) return;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length > maxBytes) fs.Seek(-maxBytes, SeekOrigin.End);
        using Stream e = zip.CreateEntry(entryName, CompressionLevel.Optimal).Open();
        fs.CopyTo(e);
    }
}

/// <summary>Asks the server for its Steam query info (A2S_INFO) to show whether it is up.</summary>
internal static class ServerProbe
{
    public sealed record Info(bool Online, string Name, int Players, int MaxPlayers, int PingMs);

    public static (string host, int port) Split(string server)
    {
        string s = (server ?? "").Trim();
        int port = 27015;
        int colon = s.LastIndexOf(':');
        if (colon > 0 && int.TryParse(s[(colon + 1)..], out int p)) { port = p; s = s[..colon]; }
        return (s, port);
    }

    public static async Task<Info> QueryAsync(string server)
    {
        (string host, int port) = Split(server);
        if (string.IsNullOrWhiteSpace(host)) return new Info(false, "", 0, 0, 0);
        IPAddress ip = IPAddress.TryParse(host, out IPAddress parsed) ? parsed
            : (await Dns.GetHostAddressesAsync(host)).First(a => a.AddressFamily == AddressFamily.InterNetwork);
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        var ep = new IPEndPoint(ip, port);
        byte[] req = BuildQuery(null);
        var sw = Stopwatch.StartNew();
        int challenges = 0;
        Task<UdpReceiveResult> rx = null;
        for (int attempt = 0; attempt < 3; )
        {
            sw.Restart();
            await udp.SendAsync(req, req.Length, ep);
            rx ??= udp.ReceiveAsync();
            if (await Task.WhenAny(rx, Task.Delay(1500)) != rx) { attempt++; continue; }
            byte[] d = rx.Result.Buffer;
            rx = null;
            if (d.Length >= 9 && d[4] == 0x41 && challenges++ < 3) { req = BuildQuery(d.AsSpan(5, 4).ToArray()); continue; }
            if (d.Length > 6 && d[4] == 0x49) return Parse(d, (int)sw.ElapsedMilliseconds);
            attempt++;
        }
        return new Info(false, "", 0, 0, 0);
    }

    private static byte[] BuildQuery(byte[] challenge)
    {
        var b = new List<byte> { 0xFF, 0xFF, 0xFF, 0xFF, 0x54 };
        b.AddRange(Encoding.ASCII.GetBytes("Source Engine Query\0"));
        if (challenge != null) b.AddRange(challenge);
        return b.ToArray();
    }

    private static Info Parse(byte[] d, int ping)
    {
        int i = 6; // header(4) + 'I' + protocol
        string name = ReadStr(d, ref i);
        ReadStr(d, ref i); ReadStr(d, ref i); ReadStr(d, ref i); // map, folder, game
        i += 2; // app id
        int players = i < d.Length ? d[i++] : 0;
        int max = i < d.Length ? d[i++] : 0;
        return new Info(true, name, players, max, ping);
    }

    private static string ReadStr(byte[] d, ref int i)
    {
        int start = i;
        while (i < d.Length && d[i] != 0) i++;
        string s = Encoding.UTF8.GetString(d, start, i - start);
        i++;
        return s;
    }
}
