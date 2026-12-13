using System.Diagnostics;

namespace SE2Launcher;

internal sealed class MainForm : Form
{
    private readonly Settings _settings = Settings.Load();
    private readonly TextBox _server = new() { Width = 220, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    private readonly Label _serverStatus = new() { AutoSize = true, Text = "Server: not checked" };
    private readonly ComboBox _pick = new() { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    private readonly Button _saveAs = new() { Text = "Save as...", AutoSize = true };
    private readonly Button _remove = new() { Text = "Remove", AutoSize = true };
    private readonly ComboBox _sectorPick = new() { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right, Visible = false };
    private readonly Label _sectorLabel = new() { Text = "Join:", AutoSize = true, Anchor = AnchorStyles.Left, Visible = false };
    private readonly CheckBox _hide = new() { Text = "Hide address", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Label _versions = new() { AutoSize = true };
    private readonly Button _join = new() { Text = "Join", AutoSize = true, MinimumSize = new Size(120, 44), Font = new Font("Segoe UI", 12f, FontStyle.Bold) };
    private readonly Button _update = new() { Text = "Check for updates", AutoSize = true, MinimumSize = new Size(0, 44) };
    private readonly Button _ping = new() { Text = "Check server", AutoSize = true };
    private readonly Button _logs = new() { Text = "Collect logs", AutoSize = true, MinimumSize = new Size(0, 44) };
    private readonly Button _folder = new() { Text = "Open folder", AutoSize = true, MinimumSize = new Size(0, 44) };
    private readonly CheckBox _shortcut = new() { Text = "Desktop shortcut", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly CheckBox _showNames = new() { Text = "Show player names (F3)", AutoSize = true };
    private readonly CheckBox _broadcast = new() { Text = "Show my name to others", AutoSize = true };
    private NamesLayer? _names;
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
        ClientSize = new Size(700, 440);
        MinimumSize = new Size(640, 400);

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(10) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(new Label { Text = "Server:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        top.Controls.Add(_pick, 1, 0);
        var pickButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        pickButtons.Controls.AddRange(new Control[] { _saveAs, _remove });
        top.Controls.Add(pickButtons, 2, 0);
        top.Controls.Add(new Label { Text = "Address:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        top.Controls.Add(_server, 1, 1);
        var addrButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        _hide.Margin = new Padding(8, 6, 0, 0);
        addrButtons.Controls.AddRange(new Control[] { _ping, _hide });
        top.Controls.Add(addrButtons, 2, 1);
        top.Controls.Add(_sectorLabel, 0, 2);
        top.Controls.Add(_sectorPick, 1, 2);
        top.SetColumnSpan(_sectorPick, 2);
        top.Controls.Add(_serverStatus, 1, 3);
        top.SetColumnSpan(_serverStatus, 2);
        top.Controls.Add(_versions, 1, 4);
        top.SetColumnSpan(_versions, 2);
        top.Controls.Add(_shortcut, 1, 5);
        var nameRow = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0), Anchor = AnchorStyles.Left };
        nameRow.Controls.AddRange(new Control[] { _showNames });
        top.Controls.Add(nameRow, 1, 6);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(10, 0, 10, 6) };
        buttons.Controls.AddRange(new Control[] { _join, _update, _logs, _folder });
        _shortcut.Checked = _settings.DesktopShortcut;
        _shortcut.CheckedChanged += (_, _) => ApplyShortcut(userChanged: true);
        _showNames.Checked = _settings.ShowNames;
        _broadcast.Checked = _settings.BroadcastName;
        _showNames.CheckedChanged += (_, _) => { _settings.ShowNames = _showNames.Checked; _settings.Save(); _names?.SetEnabled(_showNames.Checked); };
        _broadcast.CheckedChanged += (_, _) =>
        {
            _settings.BroadcastName = _broadcast.Checked; _settings.Save();
            if (_names != null) { try { GameLauncher.SendCommand("pub.broadcast " + (_broadcast.Checked ? "on" : "off")); } catch { } }
        };

        var logBox = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 0, 10, 10) };
        logBox.Controls.Add(_log);
        Controls.Add(logBox);
        Controls.Add(buttons);
        Controls.Add(top);

        _server.Text = args.FirstOrDefault(a => !a.StartsWith('-')) ?? _settings.Server;
        _server.Leave += (_, _) => SaveServer();
        _server.TextChanged += (_, _) => { _sectorPick.Visible = _sectorLabel.Visible = false; };
        _sectorPick.SelectionChangeCommitted += (_, _) => { if (_sectorPick.SelectedItem is ServerItem s) { _settings.JoinPort = s.Port; _settings.Save(); } ShowPicked(); };
        _hide.Checked = _settings.HideAddress; _server.UseSystemPasswordChar = _hide.Checked;
        _hide.CheckedChanged += (_, _) => { _server.UseSystemPasswordChar = _hide.Checked; _settings.HideAddress = _hide.Checked; SaveServer(); };
        FillPicker();
        _pick.SelectedIndexChanged += async (_, _) =>
        {
            if (_pick.SelectedItem is not SavedServer s || s.Address == _server.Text.Trim()) return;
            _server.Text = s.Address; SaveServer(); await PingAsync();
        };
        _saveAs.Click += (_, _) => SaveAsServer();
        _remove.Click += (_, _) =>
        {
            if (_pick.SelectedItem is not SavedServer s) return;
            if (MessageBox.Show(this, "Remove \"" + s.Name + "\" from your list?", Text, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            _settings.Servers.Remove(s); SaveServer(); FillPicker();
        };
        _join.Click += async (_, _) => await JoinAsync();
        _update.Click += async (_, _) => await CheckUpdatesAsync(interactive: true);
        _ping.Click += async (_, _) => await PingAsync();
        _logs.Click += (_, _) => CollectLogs();
        _folder.Click += (_, _) => Process.Start(new ProcessStartInfo(Updater.Root) { UseShellExecute = true });
        Shown += async (_, _) =>
        {
            Log("Launcher " + Updater.LauncherVersion.ToString(3) + "  |  patch " + (Updater.InstalledHookVersion is { Length: > 0 } v ? v : "not installed"));
            if (string.IsNullOrWhiteSpace(_server.Text)) Log("Enter the server address Mike gave you, click Save as... to give it a name, then click Join.");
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

    // the saved-server list; the entry matching the current address is selected
    private void FillPicker()
    {
        _pick.BeginUpdate(); _pick.Items.Clear();
        foreach (SavedServer s in _settings.Servers) _pick.Items.Add(s);
        _pick.EndUpdate();
        _pick.SelectedItem = _settings.Servers.FirstOrDefault(s => s.Address == _server.Text.Trim());
        _remove.Enabled = _pick.Items.Count > 0;
    }

    private void SaveAsServer()
    {
        string addr = _server.Text.Trim();
        if (addr.Length == 0) { MessageBox.Show(this, "Enter the server address first.", Text); return; }
        string name = Ask("Name for this server (for example the cluster's name):", (_pick.SelectedItem as SavedServer)?.Name ?? "");
        if (string.IsNullOrWhiteSpace(name)) return;
        SavedServer s = _settings.Servers.FirstOrDefault(x => x.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (s == null) _settings.Servers.Add(s = new SavedServer { Name = name.Trim() });
        s.Address = addr; SaveServer(); FillPicker();
        Log("Saved \"" + s.Name + "\" in your server list.");
    }

    private string Ask(string question, string value)
    {
        using var f = new Form { Text = Text, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12), Font = Font };
        var box = new TextBox { Text = value, Width = 320 };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var p = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        var b = new FlowLayoutPanel { AutoSize = true };
        b.Controls.AddRange(new Control[] { ok, cancel });
        p.Controls.AddRange(new Control[] { new Label { Text = question, AutoSize = true }, box, b });
        f.Controls.Add(p); f.AcceptButton = ok; f.CancelButton = cancel;
        return f.ShowDialog(this) == DialogResult.OK ? box.Text : null;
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

    /// <summary>One thing to join on the address: a single server, or a cluster of sector servers shown as one entry
    /// that always joins at its front door (the lowest port), never at a sector the player picks.</summary>
    private sealed record ServerItem(string Label, int Port, int Players = 0, int Max = 0, int Sectors = 1)
    {
        public override string ToString() => Label;
    }

    /// <summary>Ask the usual game ports on this address (27015-27059) and list what answers. Servers in the same
    /// block of ten ports are one cluster.</summary>
    private async Task ScanServersAsync()
    {
        (string host, int port) = ServerProbe.Split(_server.Text);
        if (string.IsNullOrWhiteSpace(host)) return;
        var ports = Enumerable.Range(27015, 45).Append(port).Distinct();
        var tasks = ports.Select(async p =>
        {
            try { var i = await ServerProbe.QueryAsync(host + ":" + p); return i.Online ? (p, i) : (p, (ServerProbe.Info)null); }
            catch { return (p, (ServerProbe.Info)null); }
        }).ToList();
        var up = (await Task.WhenAll(tasks)).Where(x => x.Item2 != null).OrderBy(x => x.p).ToList();
        if (ServerProbe.Split(_server.Text) != (host, port)) return;   // address changed while asking
        var items = new List<ServerItem>();
        foreach (var g in up.GroupBy(x => x.p / 10))
        {
            var list = g.ToList();
            if (list.Count == 1) { var (p, i) = list[0]; items.Add(new ServerItem($"{i.Name}   ({i.Players}/{i.MaxPlayers} players)", p, i.Players, i.MaxPlayers)); continue; }
            int players = list.Sum(x => x.Item2.Players), max = list.Sum(x => x.Item2.MaxPlayers);
            items.Add(new ServerItem($"{list[0].Item2.Name} cluster, {list.Count} sectors   ({players}/{max} players)", list[0].p, players, max, list.Count));
        }
        _sectorPick.BeginUpdate(); _sectorPick.Items.Clear();
        foreach (ServerItem s in items) _sectorPick.Items.Add(s);
        _sectorPick.EndUpdate();
        _sectorPick.DropDownWidth = Math.Max(_sectorPick.Width, items.Count == 0 ? 0 : items.Max(s => TextRenderer.MeasureText(s.Label, _sectorPick.Font).Width) + 30);
        bool show = items.Count > 0;
        _sectorPick.Visible = _sectorLabel.Visible = show;
        if (show)
        {
            // an explicit port in the address wins, then the last pick, then a cluster, then whatever answered first
            bool typedPort = _server.Text.Trim().Contains(':');
            _sectorPick.SelectedItem = (typedPort ? items.FirstOrDefault(s => s.Port / 10 == port / 10) : null)
                ?? items.FirstOrDefault(s => s.Port == _settings.JoinPort)
                ?? items.Where(s => s.Sectors > 1).OrderByDescending(s => s.Sectors).FirstOrDefault()
                ?? items[0];
            ShowPicked();
        }
    }

    /// <summary>The status line follows the Join pick, so it never describes a different server than the one you join.</summary>
    private void ShowPicked()
    {
        if (!_sectorPick.Visible || _sectorPick.SelectedItem is not ServerItem s) return;
        _serverStatus.ForeColor = Color.ForestGreen;
        string name = s.Label.Split("   ")[0];
        _serverStatus.Text = $"{name}: ONLINE  {s.Players}/{s.Max} players" + (s.Sectors > 1 ? "  (you join at its first sector)" : "");
    }
    /// <summary>The address to join: the typed host with the picked server's port.</summary>
    private string JoinAddress()
    {
        string typed = _server.Text.Trim();
        if (!_sectorPick.Visible || _sectorPick.SelectedItem is not ServerItem s) return typed;
        return ServerProbe.Split(typed).host + ":" + s.Port;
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
            await ScanServersAsync();
        }
        catch (Exception ex) { _serverStatus.ForeColor = Color.DarkOrange; _serverStatus.Text = "Server: check failed (" + ex.Message + ")"; }
    }

private AdminOverlay? _overlay;

    // Keeps the mouse inside the game window while the game is in front: in windowed/borderless mode SE2 lets the
    // hidden cursor slide onto another monitor when you spin around. Released when anything else is in front.
    private readonly System.Windows.Forms.Timer _mouseLock = new() { Interval = 100 };
    private Process? _gameProc;
    private bool _clipped;

    private void MouseLockTickHandler(object? s, EventArgs e) => MouseLockTick();

    private void MouseLockTick()
    {
        try
        {
            IntPtr gw = _gameProc == null || _gameProc.HasExited ? IntPtr.Zero : GameLauncher.GameWindow(_gameProc);
            bool want = gw != IntPtr.Zero && GetForegroundWindow() == gw && !IsIconic(gw);
            if (want && GetClientRect(gw, out RECT rc))
            {
                var tl = new POINT(); ClientToScreen(gw, ref tl);
                var r = new RECT { Left = tl.X, Top = tl.Y, Right = tl.X + rc.Right, Bottom = tl.Y + rc.Bottom };
                ClipCursor(ref r);
                _clipped = true;
            }
            else if (_clipped) { ClipCursor(IntPtr.Zero); _clipped = false; }
        }
        catch { }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ClipCursor(ref RECT r);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ClipCursor(IntPtr r);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h, out RECT r);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr h, ref POINT p);

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && _overlay != null) // WM_HOTKEY
        {
            if (m.WParam == (IntPtr)1) _overlay.Toggle();
            else if (m.WParam == (IntPtr)2) _overlay.ToggleInteractive();
            else if (m.WParam == (IntPtr)3) _showNames.Checked = !_showNames.Checked;
            return;
        }
        base.WndProc(ref m);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr h, int id);

    private async Task JoinAsync()
    {
        if (_busy) return;
        SaveServer();
        if (string.IsNullOrWhiteSpace(_server.Text)) { MessageBox.Show(this, "Enter the server address first.", Text); return; }
        if (!File.Exists(Path.Combine(Updater.HookDir, "SE2Hook.dll"))) await CheckUpdatesAsync(interactive: false);
        try
        {
            Process game = GameLauncher.Join(JoinAddress());
            Log("Space Engineers 2 is starting. Loading into the server takes 1-3 minutes, then the world can take another 10-30 seconds to appear.");
            if (CrashReports.Pending > 0) Log(CrashReports.Pending + " crash report(s) will be sent to the server about a minute after you are in.");
            if (game != null)
            {
                game.EnableRaisingEvents = true;
                _gameProc = game;
                _mouseLock.Tick -= MouseLockTickHandler; _mouseLock.Tick += MouseLockTickHandler; _mouseLock.Start();
                _overlay?.Dispose();
                _overlay = new AdminOverlay(game, GameLauncher.LinkDir);
                RegisterHotKey(Handle, 1, 0, 0x79); // F10: admin menu (F6-F9 belong to SE2's spectator camera)
                // (F9 no longer taken: Alt switches between the menu and flying)
                RegisterHotKey(Handle, 3, 0, 0x72); // F3: player names on/off
                _names?.Dispose();
                _names = new NamesLayer(game, GameLauncher.LinkDir);
                _names.SetEnabled(_settings.ShowNames);
                game.Exited += (_, _) => BeginInvoke(() =>
                {
                    Log("Space Engineers 2 closed.");
                    UnregisterHotKey(Handle, 1); UnregisterHotKey(Handle, 2); UnregisterHotKey(Handle, 3);
                    _names?.SetEnabled(false); _names?.Dispose(); _names = null;
                    _mouseLock.Stop(); if (_clipped) { ClipCursor(IntPtr.Zero); _clipped = false; }
                    _overlay?.HideOverlay();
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
