using System.Diagnostics;

namespace SE2Launcher;

internal sealed class MainForm : Form
{
    private readonly Settings _settings = Settings.Load();
    private readonly TextBox _server = new() { Width = 220, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    private readonly Label _serverStatus = new() { AutoSize = true, Text = "Server: not checked" };
    private readonly Label _versions = new() { AutoSize = true };
    private readonly Button _join = new() { Text = "Join", AutoSize = true, MinimumSize = new Size(120, 44), Font = new Font("Segoe UI", 12f, FontStyle.Bold) };
    private readonly Button _update = new() { Text = "Check for updates", AutoSize = true, MinimumSize = new Size(0, 44) };
    private readonly Button _ping = new() { Text = "Check server", AutoSize = true };
    private readonly Button _logs = new() { Text = "Collect logs", AutoSize = true, MinimumSize = new Size(0, 44) };
    private readonly Button _folder = new() { Text = "Open folder", AutoSize = true, MinimumSize = new Size(0, 44) };
    private readonly CheckBox _shortcut = new() { Text = "Desktop shortcut", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = SystemColors.Window };
    private bool _busy;

    public MainForm(string[] args)
    {
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        Font = new Font("Segoe UI", 9.5f);
        Text = "Space Engineers 2 - Server Launcher";
        StartPosition = FormStartPosition.CenterScreen;
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath); } catch { }
        ClientSize = new Size(600, 420);
        MinimumSize = new Size(560, 380);

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(10) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(new Label { Text = "Server address:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        top.Controls.Add(_server, 1, 0);
        top.Controls.Add(_ping, 2, 0);
        top.Controls.Add(_serverStatus, 1, 1);
        top.SetColumnSpan(_serverStatus, 2);
        top.Controls.Add(_versions, 1, 2);
        top.SetColumnSpan(_versions, 2);
        top.Controls.Add(_shortcut, 1, 3);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(10, 0, 10, 6) };
        buttons.Controls.AddRange(new Control[] { _join, _update, _logs, _folder });
        _shortcut.Checked = _settings.DesktopShortcut;
        _shortcut.CheckedChanged += (_, _) => ApplyShortcut(userChanged: true);

        var logBox = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 0, 10, 10) };
        logBox.Controls.Add(_log);
        Controls.Add(logBox);
        Controls.Add(buttons);
        Controls.Add(top);

        _server.Text = args.FirstOrDefault(a => !a.StartsWith('-')) ?? _settings.Server;
        _server.Leave += (_, _) => SaveServer();
        _join.Click += async (_, _) => await JoinAsync();
        _update.Click += async (_, _) => await CheckUpdatesAsync(interactive: true);
        _ping.Click += async (_, _) => await PingAsync();
        _logs.Click += (_, _) => CollectLogs();
        _folder.Click += (_, _) => Process.Start(new ProcessStartInfo(Updater.Root) { UseShellExecute = true });
        Shown += async (_, _) =>
        {
            Log("Launcher " + Updater.LauncherVersion.ToString(3) + "  |  patch " + (Updater.InstalledHookVersion is { Length: > 0 } v ? v : "not installed"));
            if (string.IsNullOrWhiteSpace(_server.Text)) Log("Enter the server address Mike gave you, then click Join.");
            RefreshVersions();
            ApplyShortcut(userChanged: false);
            if (_settings.AutoCheckUpdates) await CheckUpdatesAsync(interactive: false);
            CheckForCrashes();
            if (!string.IsNullOrWhiteSpace(_server.Text)) await PingAsync();
        };
    }

    private void Log(string s)
    {
        if (InvokeRequired) { BeginInvoke(() => Log(s)); return; }
        _log.AppendText($"{DateTime.Now:HH:mm:ss}  {s}\r\n");
    }

    private void RefreshVersions() =>
        _versions.Text = "Launcher " + Updater.LauncherVersion.ToString(3) + "   Patch " + (Updater.InstalledHookVersion is { Length: > 0 } v ? v : "(not installed)");

    private void SaveServer()
    {
        _settings.Server = _server.Text.Trim();
        try { _settings.Save(); } catch { }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _join.Enabled = _update.Enabled = _ping.Enabled = !busy;
        UseWaitCursor = busy;
    }

    private async Task CheckUpdatesAsync(bool interactive)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            Log("Checking for updates ...");
            Updater.Release r = await Updater.GetLatestAsync();
            bool any = false;
            if (Updater.LauncherNeedsUpdate(r))
            {
                any = true;
                Log("New launcher " + r.Tag + " available.");
                if (!interactive || MessageBox.Show(this, "A new launcher version (" + r.Tag + ") is available. Update and restart now?", Text, MessageBoxButtons.YesNo) == DialogResult.Yes)
                {
                    await Updater.InstallLauncherAndRestartAsync(r, Log);
                    return;
                }
            }
            if (Updater.HookNeedsUpdate(r))
            {
                any = true;
                if (GameLauncher.IsGameRunning()) Log("Patch " + r.Tag + " is available. Close Space Engineers 2, then click 'Check for updates'.");
                else await Updater.InstallHookAsync(r, Log);
            }
            if (!any) Log("Everything is up to date (" + r.Tag + ").");
            if (any && !string.IsNullOrWhiteSpace(r.Notes)) Log("What's new: " + r.Notes.Replace("\r", "").Replace("\n", "  "));
        }
        catch (HttpRequestException ex) { Log("Update check failed (no internet or GitHub unreachable): " + ex.Message); }
        catch (Exception ex) { Log("Update failed: " + ex.Message); }
        finally { SetBusy(false); RefreshVersions(); }
    }

    private async Task PingAsync()
    {
        SaveServer();
        if (string.IsNullOrWhiteSpace(_server.Text)) { _serverStatus.Text = "Server: enter an address"; return; }
        _serverStatus.Text = "Server: checking ...";
        try
        {
            ServerProbe.Info info = await ServerProbe.QueryAsync(_server.Text);
            _serverStatus.ForeColor = info.Online ? Color.ForestGreen : Color.DarkOrange;
            _serverStatus.Text = info.Online
                ? $"Server: ONLINE  {info.Players}/{info.MaxPlayers} players  ({info.PingMs} ms)"
                : "Server: no answer (it may be down, or your network blocks the check; you can still try Join)";
        }
        catch (Exception ex) { _serverStatus.ForeColor = Color.DarkOrange; _serverStatus.Text = "Server: check failed (" + ex.Message + ")"; }
    }

    private async Task JoinAsync()
    {
        if (_busy) return;
        SaveServer();
        if (string.IsNullOrWhiteSpace(_server.Text)) { MessageBox.Show(this, "Enter the server address first.", Text); return; }
        if (!File.Exists(Path.Combine(Updater.HookDir, "SE2Hook.dll"))) await CheckUpdatesAsync(interactive: false);
        try
        {
            Process game = GameLauncher.Join(_server.Text.Trim());
            Log("Space Engineers 2 is starting. Loading into the server takes 1-3 minutes, then the world can take another 10-30 seconds to appear.");
            if (CrashReports.Pending > 0) Log(CrashReports.Pending + " crash report(s) will be sent to the server about a minute after you are in.");
            if (game != null)
            {
                game.EnableRaisingEvents = true;
                game.Exited += (_, _) => BeginInvoke(() =>
                {
                    Log("Space Engineers 2 closed.");
                    CheckForCrashes();
                });
            }
        }
        catch (Exception ex)
        {
            Log("Could not join: " + ex.Message);
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>Looks for crashes since the last check and, with the player's consent, queues their logs.</summary>
    private void CheckForCrashes()
    {
        try
        {
            DateTime since = _settings.LastCrashScanUtc;
            if (since == DateTime.MinValue) since = DateTime.UtcNow.AddDays(-1); // first run: only recent crashes
            List<FileInfo> crashes = CrashReports.FindNewCrashes(since);
            _settings.LastCrashScanUtc = DateTime.UtcNow;
            _settings.Save();
            if (crashes.Count == 0) return;
            FileInfo latest = crashes[^1];
            Log("Space Engineers 2 crashed at " + latest.LastWriteTime.ToString("HH:mm") + ".");
            bool send = _settings.CrashReports == "always";
            if (_settings.CrashReports == "ask")
            {
                var sendBtn = new TaskDialogButton("Send to server");
                var skipBtn = new TaskDialogButton("Don't send");
                var page = new TaskDialogPage
                {
                    Caption = Text,
                    Heading = "Space Engineers 2 crashed",
                    Text = "Send the crash logs to Mike's server so the bug can be fixed?\n\n" +
                           "They are sent automatically about a minute after your next join. The logs contain game events, " +
                           "basic PC info the game writes itself (CPU, RAM, Windows version) and your player identity.",
                    Icon = TaskDialogIcon.Warning,
                    Buttons = { sendBtn, skipBtn },
                    Verification = new TaskDialogVerificationCheckBox("Always do this, don't ask again"),
                };
                TaskDialogButton answer = TaskDialog.ShowDialog(this, page);
                send = answer == sendBtn;
                if (page.Verification.Checked) { _settings.CrashReports = send ? "always" : "never"; _settings.Save(); }
            }
            if (!send) { Log("Crash logs not sent. You can still use 'Collect logs'."); return; }
            string zip = CrashReports.Package(latest);
            Log("Crash logs queued (" + new FileInfo(zip).Length / 1024 + " KB). They go to the server on your next join.");
        }
        catch (Exception ex) { Log("Crash check failed: " + ex.Message); }
    }

    /// <summary>Creates or removes "SE2 Launcher" on the Desktop to match the checkbox.</summary>
    private void ApplyShortcut(bool userChanged)
    {
        try
        {
            _settings.DesktopShortcut = _shortcut.Checked;
            _settings.Save();
            string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "SE2 Launcher.lnk");
            string exe = Environment.ProcessPath;
            if (_shortcut.Checked)
            {
                if (!userChanged && File.Exists(lnk)) return;
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic sc = shell.CreateShortcut(lnk);
                sc.TargetPath = exe;
                sc.WorkingDirectory = Path.GetDirectoryName(exe);
                sc.IconLocation = exe + ",0";
                sc.Description = "Join the Space Engineers 2 server";
                sc.Save();
                Log("Desktop shortcut created.");
            }
            else if (userChanged && File.Exists(lnk)) { File.Delete(lnk); Log("Desktop shortcut removed."); }
        }
        catch (Exception ex) { Log("Shortcut failed: " + ex.Message); }
    }

    private void CollectLogs()
    {
        try
        {
            string zip = GameLauncher.CollectLogs();
            Log("Logs saved to " + zip + " - send that file to Mike.");
            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + zip + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Log("Collecting logs failed: " + ex.Message); }
    }
}
