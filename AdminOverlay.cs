using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;

namespace SE2Launcher;

/// <summary>
/// The in-game admin overlay: a see-through window laid over the game.
/// F10 opens/closes it; Alt switches between clicking the overlay and flying the game with the overlay still showing.
/// It talks to the game through the admin-link folder (the game sends the commands to the server, which only
/// accepts them from admins in its admins.txt).
/// </summary>
internal sealed class AdminOverlay : Form
{
    private const int KeyColor = 0x010203;
    private int _actionsEnd;   // right edge of the action buttons, measured on the last frame
    private static readonly Color Key = Color.FromArgb(1, 2, 3);
    private static readonly Color Panel = Color.FromArgb(14, 16, 21);
    private static readonly Color Line = Color.FromArgb(48, 52, 60);
    private static readonly Color Gold = Color.FromArgb(240, 179, 60);
    private static readonly Color Text1 = Color.FromArgb(236, 238, 242);
    private static readonly Color Text2 = Color.FromArgb(150, 158, 172);
    private static readonly Color Red = Color.FromArgb(255, 140, 128);

    private readonly Process _game;
    private readonly string _link;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 150 };
    private readonly Font _f = new("Segoe UI", 9f), _fb = new("Segoe UI", 9f, FontStyle.Bold), _fh = new("Segoe UI", 11f, FontStyle.Bold), _fs = new("Segoe UI", 8f);
    private readonly List<(Rectangle r, Action a)> _hits = new();
    private readonly Dictionary<int, Action<string>> _pending = new();
    private int _req = Environment.TickCount & 0xFFFFFF;
    private long _lastStatus;

    private string _tab = "look";
    private bool _interactive = true;
    private bool? _isAdmin;
    private string _me = "", _players = "", _log = "", _toast = "", _bodies = "";

    // ---- Ores tab state ----
    private sealed class Ore { public string Name = "", X = "", Y = "", Z = "", Gx = "", Gy = "", Gz = ""; public double Dist, Size; }
    private string _oreHead = "idle|0|0|0|0|";
    private List<Ore> _oreList = new();
    private List<Tag> _oreTags = new();
    private double _oreRangeKm = 5;
    private Rectangle _oreTrack;
    private bool _oreDrag;
    private long _oreAsked;
    private string _oreShown = "";
    private bool _oreAlways;
    private long _toastUntil;
    private List<Tag> _tags = new();
    private Tag? _look, _selected;
    private string _cardFor = "", _cardInfo = "";
    private long _cardAsked;

    private sealed class Tag { public float X, Y; public string Dist = "", Name = "", Px = "", Py = "", Pz = ""; public string Key => Px + " " + Py + " " + Pz; }

    public AdminOverlay(Process game, string linkDir)
    {
        _game = game;
        _link = linkDir;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Key;
        TransparencyKey = Key;
        Opacity = 0.9;
        DoubleBuffered = true;
        KeyPreview = true;
        Text = "SE2 Admin";
        _timer.Tick += (_, _) => Pump();
        _oreAlways = File.Exists(Path.Combine(_link, "ores-always.txt"));
        MouseDown += (_, e) => { if (_tab == "ores" && _oreTrack.Contains(e.Location)) { _oreDrag = true; SetOreRangeFromMouse(e.X); } };
        MouseMove += (_, e) => { if (_oreDrag) SetOreRangeFromMouse(e.X); };
        MouseUp += (_, e) => _oreDrag = false;
        MouseClick += (_, e) => { foreach (var (r, a) in _hits.ToArray()) if (r.Contains(e.Location)) { a(); Invalidate(); return; } };
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) HideOverlay();
            else if (e.KeyCode == Keys.Space && _interactive) { e.Handled = true; e.SuppressKeyPress = true; ToggleInteractive(); }
        };
        _hookProc = KeyboardHook;
        _kbHook = SetWindowsHookEx(13, _hookProc, GetModuleHandle(null), 0); // WH_KEYBOARD_LL: watch for an Alt tap
    }

    public bool IsOpen => Visible;
    private bool _parked;
    private IntPtr _gw;
    private long _gwAt;

    // ---------------- show / hide / click-through ----------------

    public void Toggle()
    {
        if (Visible) HideOverlay(); else ShowOverlay();
    }

    public void ShowOverlay()
    {
        _parked = false; Opacity = 0.9;
        Directory.CreateDirectory(Path.Combine(_link, "out"));
        File.WriteAllText(Path.Combine(_link, "overlay-on.txt"), "1");
        FitToGame();
        _interactive = true;
        Show();
        SetClickThrough(false);
        TakeFocus();
        _timer.Start();
        _lastStatus = 0;
    }

    public void HideOverlay()
    {
        _timer.Stop();
        Hide();
        try { File.Delete(Path.Combine(_link, "overlay-on.txt")); } catch { }
        FocusGame();
    }

    /// <summary>Alt: let the mouse and keys go to the game (fly around, card follows the crosshair) or back to the overlay.</summary>
    public void ToggleInteractive()
    {
        if (!Visible) return;
        _interactive = !_interactive;
        SetClickThrough(!_interactive);
        if (_interactive) TakeFocus(); else FocusGame();
        Invalidate();
    }

    private void SetClickThrough(bool through)
    {
        int ex = GetWindowLong(Handle, -20);
        ex = through ? ex | 0x20 | 0x80000 : (ex & ~0x20) | 0x80000; // WS_EX_TRANSPARENT, WS_EX_LAYERED
        SetWindowLong(Handle, -20, ex);
    }

    private void FocusGame()
    {
        try { IntPtr gw = GameLauncher.GameWindow(_game); if (gw != IntPtr.Zero) SetForegroundWindow(gw); } catch { }
    }

    private void FitToGame()
    {
        try
        {
            IntPtr h = GameLauncher.GameWindow(_game);
            if (h != IntPtr.Zero && GetClientRect(h, out RECT rc))
            {
                var p = new POINT();
                ClientToScreen(h, ref p);
                Bounds = new Rectangle(p.X, p.Y, rc.Right - rc.Left, rc.Bottom - rc.Top);
                return;
            }
        }
        catch { }
        Bounds = Screen.PrimaryScreen!.Bounds;
    }

    // ---------------- talking to the game ----------------

    private void Send(string cmd, Action<string>? onAnswer = null)
    {
        int id = ++_req;
        if (onAnswer != null) _pending[id] = onAnswer;
        string outDir = Path.Combine(_link, "out");
        Directory.CreateDirectory(outDir);
        string tmp = Path.Combine(outDir, id + ".tmp");
        File.WriteAllText(tmp, cmd);
        File.Move(tmp, Path.Combine(outDir, id + ".cmd"), true);
    }

    private void Do(string cmd) => Send(cmd, r => { Toast(r); RefreshStatus(); });

    private void Toast(string text) { _toast = text.Length > 160 ? text[..160] + "…" : text; _toastUntil = Environment.TickCount64 + 5000; }

    private void RefreshStatus()
    {
        _lastStatus = Environment.TickCount64;
        Send("j.me", r => { if (r.StartsWith("DENIED")) { _isAdmin = false; } else { _isAdmin = true; _me = r; } });
        Send("j.players", r => { if (!r.StartsWith("DENIED")) _players = r; });
        Send("log", r => { if (!r.StartsWith("DENIED")) _log = r; });
        if (_tab == "bodies") Send("j.bodies", r => { if (!r.StartsWith("DENIED")) _bodies = r; });
    }

    private void Pump()
    {
        if (_game.HasExited) { HideOverlay(); return; }
        // another program in front (e.g. a notepad over the game): fade the menu out and let clicks through until
        // the game is in front again, instead of drawing over that program
        if (_gw == IntPtr.Zero || Environment.TickCount64 - _gwAt > 2000) { _gw = GameLauncher.GameWindow(_game); _gwAt = Environment.TickCount64; }
        IntPtr fgw = GetForegroundWindow();
        GetWindowThreadProcessId(fgw, out uint fgPid);
        bool gameOrUs = fgw == _gw || fgPid == (uint)Environment.ProcessId;
        if (!gameOrUs && !_parked) { _parked = true; Opacity = 0; SetClickThrough(true); }
        else if (gameOrUs && _parked) { _parked = false; Opacity = 0.9; SetClickThrough(!_interactive); FitToGame(); Invalidate(); }
        if (_parked) return;
        if (Environment.TickCount64 - _lastStatus > 3000) RefreshStatus();
        if (_tab == "ores" && Environment.TickCount64 - _oreAsked > (_oreHead.StartsWith("scanning") ? 1000 : 4000)) { _oreAsked = Environment.TickCount64; Send("j.ores", OnOres); }
        SyncOreFile();
        string inDir = Path.Combine(_link, "in");
        if (Directory.Exists(inDir))
            foreach (string f in Directory.GetFiles(inDir, "*.txt"))
            {
                if (!int.TryParse(Path.GetFileNameWithoutExtension(f), out int id)) continue;
                string text;
                try { text = File.ReadAllText(f); File.Delete(f); } catch { continue; }
                if (_pending.Remove(id, out var cb)) cb(text);
            }
        ReadView();
        Invalidate();
    }

    private void ReadView()
    {
        string path = Path.Combine(_link, "view.txt");
        string[] lines;
        try { lines = File.ReadAllLines(path); } catch { return; }
        var tags = new List<Tag>(); var oreTags = new List<Tag>();
        Tag? look = null;
        foreach (string l in lines)
        {
            string[] p = l.Split('|');
            if (p.Length < 8 || (p[0] != "T" && p[0] != "L" && p[0] != "O")) continue;
            var t = new Tag
            {
                X = float.Parse(p[1], CultureInfo.InvariantCulture), Y = float.Parse(p[2], CultureInfo.InvariantCulture),
                Dist = FormatDist(p[3]), Px = p[4], Py = p[5], Pz = p[6], Name = string.Join("|", p, 7, p.Length - 7),
            };
            if (p[0] == "T") tags.Add(t); else if (p[0] == "O") oreTags.Add(t); else look = t;
        }
        _tags = tags; _oreTags = oreTags;
        _look = look;
        Tag? card = CardGrid();
        if (card != null && (card.Name + card.Key != _cardFor || Environment.TickCount64 - _cardAsked > 5000) && Environment.TickCount64 - _cardAsked > 800)
        {
            string forKey = card.Name + card.Key;
            if (forKey != _cardFor) _cardInfo = "";
            _cardFor = forKey;
            _cardAsked = Environment.TickCount64;
            Send("grid " + card.Key, r => { if (_cardFor == forKey) _cardInfo = r; });
        }
    }

    private static string FormatDist(string m)
    {
        double d = double.Parse(m, CultureInfo.InvariantCulture);
        return d >= 1000 ? (d / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " km" : d.ToString("0", CultureInfo.InvariantCulture) + " m";
    }

    private Tag? CardGrid() => _tab == "grids" && _selected != null ? (_tags.Find(t => t.Name == _selected.Name && Close(t, _selected)) ?? _selected) : _look;

    private static bool Close(Tag a, Tag b)
    {
        double dx = D(a.Px) - D(b.Px), dy = D(a.Py) - D(b.Py), dz = D(a.Pz) - D(b.Pz);
        return dx * dx + dy * dy + dz * dz < 400;
    }

    private static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);

    private string MeFlag(string k)
    {
        foreach (string part in _me.Split('|')) if (part.StartsWith(k + "=")) return part[(k.Length + 1)..];
        return "";
    }

    // ---------------- drawing ----------------

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        _hits.Clear();
        int w = ClientSize.Width, h = ClientSize.Height;

        if (_isAdmin == false)
        {
            Box(g, new Rectangle(w / 2 - 200, h / 2 - 40, 400, 80));
            Txt(g, "Admin menu", _fh, Gold, w / 2 - 184, h / 2 - 30);
            Txt(g, "You are not an admin on this server. (F10 closes this)", _f, Text1, w / 2 - 184, h / 2 + 2);
            return;
        }

        // top bar
        int x = 120;
        int tabsEnd = x;
        foreach (var (_, label) in new[] { ("look", "Look at"), ("grids", "Grids"), ("players", "Players"), ("bodies", "Bodies"), ("ores", "Ores"), ("log", "Log") })
            tabsEnd += TextRenderer.MeasureText(label, _f).Width + 24;
        g.FillRectangle(B(Panel), 0, 0, tabsEnd, 40);
        g.DrawLine(P(Color.FromArgb(120, Gold)), 0, 40, tabsEnd, 40);
        Txt(g, "SE2 ADMIN", _fb, Gold, 14, 11);
        foreach (var (id, label) in new[] { ("look", "Look at"), ("grids", "Grids"), ("players", "Players"), ("bodies", "Bodies"), ("ores", "Ores"), ("log", "Log") })
        {
            var sz = TextRenderer.MeasureText(label, _f);
            var r = new Rectangle(x, 0, sz.Width + 20, 40);
            bool on = _tab == id;
            Txt(g, label, on ? _fb : _f, on ? Gold : Text1, x + 10, 11);
            if (on) g.FillRectangle(B(Gold), x + 6, 37, sz.Width + 8, 3);
            string tid = id;
            _hits.Add((r, () => { _tab = _tab == tid ? "" : tid; _selected = null; _lastStatus = 0; })); // click the open tab again to close it
            x += r.Width + 4;
        }
        string status = (_isAdmin == null ? "connecting to server…" : "Online " + MeFlag("online")) + "   " + (_interactive ? "Alt or Space: fly" : "tap Alt: back to the menu") + "   F10: close";
        var ssz = TextRenderer.MeasureText(status, _fs);
        g.FillRectangle(B(Panel), w - ssz.Width - 28, 0, ssz.Width + 28, 40);
        g.DrawLine(P(Color.FromArgb(120, Gold)), w - ssz.Width - 28, 40, w, 40);
        Txt(g, status, _fs, Text2, w - ssz.Width - 14, 13);

        // action bar
        x = 10;
        if (_actionsEnd > 0) g.FillRectangle(B(Color.FromArgb(10, 12, 16)), 0, 41, _actionsEnd, 30);
        bool creative = MeFlag("creative") == "1", god = MeFlag("god") == "1", kickban = MeFlag("kickban") == "1";
        x = Btn(g, x, 44, "Creative: " + (creative ? "ON" : "OFF"), creative ? Gold : Text1, () => Do("creative me " + (creative ? "off" : "on")));
        x = Btn(g, x, 44, "God: " + (god ? "ON" : "OFF"), god ? Gold : Text1, () => Do("god me " + (god ? "off" : "on")));
        x = Btn(g, x, 44, "Save now", Text1, () => Do("save"));
        x = Btn(g, x, 44, "Restart…", Text1, AskRestart);
        x = Btn(g, x, 44, "Message all…", Text1, AskMessage);
        x = Btn(g, x, 44, "Kick/Ban: " + (kickban ? "ON" : "OFF"), kickban ? Red : Text2, () => Do("kickban " + (kickban ? "off" : "on")));
        _actionsEnd = x + 6;

        // tab content
        if (_tab == "players") DrawPlayers(g, 12, 84, Math.Min(460, w - 24));
        else if (_tab == "bodies") DrawBodies(g, 12, 84, Math.Min(560, w - 24));
        else if (_tab == "ores") { DrawOreTags(g, w, h); DrawOres(g, 12, 84, Math.Min(520, w - 24)); }
        else if (_tab == "log") DrawLog(g, 12, 84, Math.Min(760, w - 24), h - 84 - 40);
        if (_tab == "grids") DrawTags(g, w, h);
        if (_oreAlways && _tab != "ores") DrawOreTags(g, w, h); // always-on tags stay visible (and clickable) over the menu

        // crosshair helper + grid card
        if (_tab == "look" || _tab == "grids")
        {
            Tag? card = CardGrid();
            if (_tab == "look") g.DrawEllipse(new Pen(Color.FromArgb(200, 255, 255, 255), 2), w / 2 - 7, h / 2 - 7, 14, 14);
            if (card != null) DrawCard(g, card, _tab == "look" ? w / 2 + 40 : Math.Clamp((int)(card.X * w) + 30, 12, w - 352), _tab == "look" ? h / 2 - 60 : Math.Clamp((int)(card.Y * h) - 40, 84, h - 260));
            else if (_tab == "look") Txt(g, "Point the crosshair at a ship or station" + (_interactive ? " (tap Alt to fly, tap Alt again for the menu)" : ""), _f, Text1, w / 2 + 24, h / 2 - 8);
        }

        // bottom hints / toast
        g.FillRectangle(B(Panel), 0, h - 26, w, 26);
        string hint = Environment.TickCount64 < _toastUntil ? _toast : _interactive ? "Tap Alt or Space: fly (overlay stays) · F10 / Esc: close · Grids tab: click a name for its card" : "Flying: tap Alt for the cursor and menu · F10: close";
        Txt(g, hint, _fs, Environment.TickCount64 < _toastUntil ? Gold : Text2, 12, h - 21);
    }

    private void DrawTags(Graphics g, int w, int h)
    {
        foreach (Tag t in _tags)
        {
            string label = t.Name + "  " + t.Dist;
            var sz = TextRenderer.MeasureText(label, _fs);
            int px = (int)(t.X * w) - sz.Width / 2, py = (int)(t.Y * h) - 30;
            if (py < 76) continue;
            var r = new Rectangle(px - 6, py, sz.Width + 12, sz.Height + 6);
            bool sel = _selected != null && t.Name == _selected.Name && Close(t, _selected);
            g.FillRectangle(B(Panel), r);
            g.DrawRectangle(P(sel ? Gold : Line), r);
            Txt(g, label, _fs, sel ? Gold : Text1, px, py + 3);
            Tag tt = t;
            _hits.Add((r, () => _selected = tt));
        }
        if (_tags.Count == 0) Txt(g, "No ships or stations in view (within 10 km).", _f, Text1, 14, 84);
    }

    private void DrawCard(Graphics g, Tag t, int x, int y)
    {
        const int W = 430;
        string[] info = _cardInfo.Split('|');
        bool have = info.Length >= 4;
        int h = 150;
        Box(g, new Rectangle(x, y, W, h), Gold);
        Txt(g, Trim(t.Name, 30), _fh, Text1, x + 12, y + 8);
        var dsz = TextRenderer.MeasureText(t.Dist, _fs);
        Txt(g, t.Dist, _fs, Text2, x + W - dsz.Width - 12, y + 12);
        g.DrawLine(P(Line), x, y + 36, x + W, y + 36);
        int ry = y + 44;
        if (_cardInfo == "NOTFOUND") Txt(g, "The server can't find this grid (it may have moved).", _f, Text2, x + 12, ry);
        else if (!have) Txt(g, "asking the server…", _f, Text2, x + 12, ry);
        else
        {
            Row(g, x, ref ry, "Owner", info[1] + (info[2] == "1" ? " (online)" : ""));
            Row(g, x, ref ry, "Blocks", info[3]);
        }
        g.DrawLine(P(Line), x, y + h - 42, x + W, y + h - 42);
        int bx = x + 10, by = y + h - 36;
        Tag tt = t;
        bx = Btn(g, bx, by, "Go there", Text1, () => Do("tp me " + tt.Key));
        bx = Btn(g, bx, by, "Take it", Gold, () => Do("givegrid " + tt.Key + " me"));
        bx = Btn(g, bx, by, "Give to…", Gold, () =>
        {
            string? who = Prompt("Give this grid to which player? (their name as shown in Players)", "");
            if (!string.IsNullOrWhiteSpace(who)) Do("givegrid " + tt.Key + " " + who.Trim());
        });
        bx = Btn(g, bx, by, "Delete grid", Red, () =>
        {
            string what = have ? info[0] + " (" + info[3] + " blocks, owner " + info[1] + ")" : tt.Name;
            if (MessageBox.Show(this, "Delete " + what + "?\n\nThis can't be undone from the menu.", "Delete grid", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                Do("delgrid " + tt.Key);
        });
    }

    private void Row(Graphics g, int x, ref int y, string k, string v)
    {
        Txt(g, k, _f, Text2, x + 12, y);
        Txt(g, v, _f, Text1, x + 120, y);
        y += 22;
    }

    private void DrawPlayers(Graphics g, int x, int y, int w)
    {
        string[] rows = _players.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        bool kickban = MeFlag("kickban") == "1";
        int h = 40 + Math.Max(1, rows.Length) * 62;
        Box(g, new Rectangle(x, y, w, h));
        Txt(g, "Players", _fb, Text1, x + 12, y + 10);
        int ry = y + 36;
        foreach (string row in rows)
        {
            string[] p = row.Split('|');
            if (p.Length < 4) continue;
            string label = p[0], online = p[1], admin = p[2], shown = label; // the server sends the Steam name here
            bool owner = p.Length > 4 && p[4] == "1";
            g.DrawLine(P(Line), x, ry, x + w, ry);
            Txt(g, Trim(shown, 22), _fb, Text1, x + 12, ry + 6);
            Txt(g, (online == "1" ? "online" : "offline") + (owner ? " · owner" : admin == "1" ? " · admin" : ""), _fs, admin == "1" ? Gold : Text2, x + 200, ry + 8);
            int bx = x + 10, by = ry + 30;
            string who = label;
            if (online == "1")
            {
                bx = Btn(g, bx, by, "Go to", Text1, () => Do("tp me " + who));
                bx = Btn(g, bx, by, "Bring here", Text1, () => Do("tp " + who + " me"));
            }
            if (!owner) bx = Btn(g, bx, by, admin == "1" ? "Remove admin" : "Make admin", Gold, () =>
            {
                if (MessageBox.Show(this, (admin == "1" ? "Take admin away from " : "Make ") + who + (admin == "1" ? "?" : " an admin?"), "Admins", MessageBoxButtons.YesNo) == DialogResult.Yes)
                    Do("admin " + (admin == "1" ? "remove " : "add ") + who);
            });
            if (kickban && online == "1" && !owner)
            {
                bx = Btn(g, bx, by, "Kick", Red, () => { if (MessageBox.Show(this, "Kick " + who + "?", "Kick", MessageBoxButtons.YesNo) == DialogResult.Yes) Do("kick " + who); });
                bx = Btn(g, bx, by, "Ban", Red, () => { if (MessageBox.Show(this, "Ban " + who + "? They can't join until unbanned.", "Ban", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes) Do("ban " + who); });
            }
            ry += 62;
        }
        if (rows.Length == 0) Txt(g, "loading…", _f, Text2, x + 12, ry + 8);
    }

    private void OnOres(string r)
    {
        if (r.StartsWith("DENIED")) return;
        string[] lines = r.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return;
        _oreHead = lines[0];
        var list = new List<Ore>();
        for (int i = 1; i < lines.Length; i++)
        {
            string[] p = lines[i].Split('|');
            if (p.Length < 9) continue;
            list.Add(new Ore
            {
                Name = p[0], Dist = double.Parse(p[1], CultureInfo.InvariantCulture), X = p[2], Y = p[3], Z = p[4], Gx = p[5], Gy = p[6], Gz = p[7],
                Size = double.Parse(p[8], CultureInfo.InvariantCulture),
            });
        }
        _oreList = list;
        Invalidate();
    }

    // the game projects these into O| lines in view.txt while the Ores tab is open
    private void SyncOreFile()
    {
        string want = _tab == "ores" || _oreAlways ? string.Join("\n", _oreList.ConvertAll(o => o.Name + "|" + o.X + "|" + o.Y + "|" + o.Z)) : "";
        if (want == _oreShown) return;
        _oreShown = want;
        string f = Path.Combine(_link, "ores-show.txt");
        try { if (want.Length == 0) File.Delete(f); else File.WriteAllText(f, want); } catch { }
    }

    private void SetOreRangeFromMouse(int mx)
    {
        if (_oreTrack.Width <= 0) return;
        double t = Math.Clamp((mx - _oreTrack.X) / (double)_oreTrack.Width, 0, 1);
        _oreRangeKm = Math.Max(0.5, Math.Round(t * 25 * 2) / 2); // 0.5 km steps
        Invalidate();
    }

    private void DrawOres(Graphics g, int x, int y, int w)
    {
        string[] h = _oreHead.Split('|');
        string state = h.Length > 0 ? h[0] : "idle";
        var groups = new Dictionary<string, (int count, Ore nearest)>();
        foreach (Ore o in _oreList)
            groups[o.Name] = groups.TryGetValue(o.Name, out var gp) ? (gp.count + 1, gp.nearest.Dist <= o.Dist ? gp.nearest : o) : (1, o);
        int rows = Math.Max(1, groups.Count);
        Box(g, new Rectangle(x, y, w, 150 + rows * 34));
        Txt(g, "Ore finder", _fb, Text1, x + 12, y + 10);


        int ty = y + 50;
        Txt(g, "Range", _f, Text2, x + 12, ty - 9);
        _oreTrack = new Rectangle(x + 70, ty - 8, w - 170, 16);
        g.FillRectangle(B(Color.FromArgb(40, 44, 52)), _oreTrack.X, ty - 2, _oreTrack.Width, 4);
        int knob = _oreTrack.X + (int)(_oreTrack.Width * Math.Min(1, _oreRangeKm / 25));
        g.FillRectangle(B(Gold), _oreTrack.X, ty - 2, knob - _oreTrack.X, 4);
        g.FillEllipse(B(Gold), knob - 7, ty - 7, 14, 14);
        Txt(g, _oreRangeKm.ToString("0.#", CultureInfo.InvariantCulture) + " km", _fb, Gold, x + w - 90, ty - 10);
        Txt(g, "0", _fs, Text2, _oreTrack.X - 4, ty + 8); Txt(g, "25 km", _fs, Text2, _oreTrack.Right - 22, ty + 8);

        int by = y + 80, bx = x + 12;
        bool scanning = state == "scanning";
        bx = Btn(g, bx, by, scanning ? "Rescan" : "Scan", Gold, () => { Do("ores.scan me " + (_oreRangeKm * 1000).ToString("0", CultureInfo.InvariantCulture)); _oreAsked = 0; _oreList = new(); });
        if (scanning) bx = Btn(g, bx, by, "Stop", Text1, () => Do("ores.stop"));
        Btn(g, x + w - 168, y + 8, "Always show tags: " + (_oreAlways ? "ON" : "OFF"), _oreAlways ? Gold : Text1, () =>
        {
            _oreAlways = !_oreAlways;
            string f = Path.Combine(_link, "ores-always.txt");
            try { if (_oreAlways) File.WriteAllText(f, "1"); else File.Delete(f); } catch { }
            _oreShown = "-"; // rewrite the tag file
        });
        string status = state switch
        {
            "scanning" => "Scanning… " + h[1] + " / " + h[2] + " chunks · " + h[4] + " s",
            "done" => "Done: " + _oreList.Count + " deposit(s) within " + Km(h[3]) + " · " + h[4] + " s",
            "stopped" => "Stopped at " + h[1] + " / " + h[2] + " chunks",
            "failed" => "Scan failed: " + (h.Length > 5 ? h[5] : ""),
            _ => "Pick a range and press Scan. Bigger ranges take longer.",
        };
        Txt(g, status, _fs, state == "failed" ? Red : Text2, bx + 8, by + 5);

        int ry = y + 116;
        g.DrawLine(P(Line), x, ry, x + w, ry);
        ry += 6;
        if (groups.Count == 0)
            Txt(g, state == "done" ? "No ore found in range." : state == "scanning" ? "Nothing yet…" : "", _f, Text2, x + 12, ry + 6);
        foreach (var kv in groups.OrderBy(k => k.Value.nearest.Dist))
        {
            Ore near = kv.Value.nearest;
            Txt(g, kv.Key, _fb, Text1, x + 12, ry + 6);
            Txt(g, kv.Value.count + " found · nearest " + Km(near.Dist.ToString("0", CultureInfo.InvariantCulture)), _fs, Text2, x + 170, ry + 8);
            Ore go = near;
            Btn(g, x + w - 92, ry + 3, "Go there", Text1, () => Do("tp me " + go.Gx + " " + go.Gy + " " + go.Gz));
            ry += 34;
        }
    }

    private static string Km(string metres)
    {
        double m = double.Parse(metres, CultureInfo.InvariantCulture);
        return m < 1000 ? m.ToString("0") + " m" : (m / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " km";
    }

    private void DrawOreTags(Graphics g, int w, int h)
    {
        Color cyan = Color.FromArgb(110, 220, 255);
        foreach (Tag t in _oreTags)
        {
            string label = t.Name + "  " + t.Dist;
            var sz = TextRenderer.MeasureText(label, _fs);
            int px = (int)(t.X * w) - sz.Width / 2, py = (int)(t.Y * h) - 26;
            if (py < 76) continue;
            var r = new Rectangle(px - 6, py, sz.Width + 12, sz.Height + 6);
            g.FillRectangle(B(Panel), r);
            g.DrawRectangle(P(Color.FromArgb(160, cyan)), r);
            Txt(g, label, _fs, cyan, px, py + 3);
            g.FillEllipse(B(cyan), (int)(t.X * w) - 3, (int)(t.Y * h) - 3, 6, 6);
            Tag tt = t;
            _hits.Add((r, () =>
            {
                Ore? o = _oreList.Find(q => q.X == tt.Px && q.Y == tt.Py && q.Z == tt.Pz);
                if (o == null) return;
                if (MessageBox.Show(this, "Teleport above this " + o.Name + " deposit (" + tt.Dist + " away)?", "Go to ore", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    Do("tp me " + o.Gx + " " + o.Gy + " " + o.Gz);
            }));
        }
    }

    private void DrawBodies(Graphics g, int x, int y, int w)
    {
        string[] rows = _bodies.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Box(g, new Rectangle(x, y, w, 40 + Math.Max(1, rows.Length) * 44));
        Txt(g, "Bodies (player characters in the world)", _fb, Text1, x + 12, y + 10);
        int ry = y + 36;
        foreach (string row in rows)
        {
            string[] p = row.Split('|');
            if (p.Length < 6) continue;
            string id = p[0], owner = p[1];
            bool online = p[2] == "1", home = p[3] == "1", alive = p[4] == "1", canDelete = p[5] == "1";
            g.DrawLine(P(Line), x, ry, x + w, ry);
            Txt(g, Trim(owner, 22), _fb, Text1, x + 12, ry + 12);
            string state = (online ? "online" : "offline") + " · " + (home ? "home body" : "spare") + " · " + (alive ? "alive" : "dead");
            Txt(g, state, _fs, Text2, x + 190, ry + 14);
            if (canDelete)
                Btn(g, x + w - 80, ry + 10, "Delete", Red, () =>
                {
                    if (MessageBox.Show(this, "Delete " + owner + "'s body (" + state + ")?", "Delete body", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                        Send("delete " + id, r => { Toast(r); _lastStatus = 0; });
                });
            ry += 44;
        }
        if (rows.Length == 0) Txt(g, "loading…", _f, Text2, x + 12, ry + 8);
    }

    private void DrawLog(Graphics g, int x, int y, int w, int maxH)
    {
        string[] rows = _log.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        int show = Math.Min(rows.Length, Math.Max(1, (maxH - 44) / 20));
        Box(g, new Rectangle(x, y, w, 44 + show * 20));
        Txt(g, "Admin log (newest last)", _fb, Text1, x + 12, y + 10);
        int ry = y + 36;
        for (int i = rows.Length - show; i < rows.Length; i++)
        {
            string[] p = rows[i].Split(" | ");
            string line = p.Length >= 4 ? p[0][^5..] + "  " + p[1] + ": " + p[2] + "  →  " + p[3] : rows[i];
            Txt(g, Trim(line, 120), _fs, Text1, x + 12, ry);
            ry += 20;
        }
        if (rows.Length == 0) Txt(g, "nothing yet", _f, Text2, x + 12, ry);
    }

    private int Btn(Graphics g, int x, int y, string label, Color c, Action a)
    {
        var sz = TextRenderer.MeasureText(label, _fs);
        var r = new Rectangle(x, y, sz.Width + 16, 24);
        g.FillRectangle(B(Color.FromArgb(30, 33, 40)), r);
        g.DrawRectangle(P(Color.FromArgb(70, c)), r);
        Txt(g, label, _fs, c, x + 8, y + 5);
        _hits.Add((r, a));
        return r.Right + 6;
    }

    private void Box(Graphics g, Rectangle r, Color? border = null)
    {
        g.FillRectangle(B(Panel), r);
        g.DrawRectangle(P(border ?? Line), r);
    }

    private static void Txt(Graphics g, string s, Font f, Color c, int x, int y) => TextRenderer.DrawText(g, s, f, new Point(x, y), c, Panel);
    private static string Trim(string s, int n) => s.Length > n ? s[..(n - 1)] + "…" : s;
    private static SolidBrush B(Color c) => new(c);
    private static Pen P(Color c) => new(c);

    // ---------------- small prompts ----------------

    private void AskRestart()
    {
        string? m = Prompt("Restart the server in how many minutes? Players get warnings, then it saves and restarts.", "5");
        if (m != null && int.TryParse(m, out int n) && n >= 1 && n <= 60) Do("restart " + n);
    }

    private void AskMessage()
    {
        string? t = Prompt("Message to show everyone on the server:", "");
        if (!string.IsNullOrWhiteSpace(t)) Do("say " + t.Replace('\n', ' '));
    }

    private string? Prompt(string question, string value)
    {
        using var f = new Form { Text = "SE2 Admin", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, TopMost = true, Padding = new Padding(12) };
        var lay = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
        var q = new Label { Text = question, AutoSize = true, MaximumSize = new Size(420, 0) };
        var box = new TextBox { Text = value, Width = 420 };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        lay.Controls.AddRange(new Control[] { q, box, ok });
        f.Controls.Add(lay);
        f.AcceptButton = ok;
        return f.ShowDialog(this) == DialogResult.OK ? box.Text : null;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideOverlay(); return; }
        base.OnFormClosing(e);
    }

    // ---------------- Alt tap = switch between flying and the cursor (like the Goobers editor) ----------------
    // A tap is Alt pressed and released within 350 ms with no other key in between, so holding Alt for SE2's
    // free look does not switch. The key still reaches the game (nothing is blocked).

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    private readonly HookProc _hookProc;
    private readonly IntPtr _kbHook;
    private long _altDown;
    private bool _altClean;

    private IntPtr KeyboardHook(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (code >= 0 && Visible)
            {
                int vk = Marshal.ReadInt32(lParam);
                int msg = wParam.ToInt32();
                bool down = msg == 0x100 || msg == 0x104, up = msg == 0x101 || msg == 0x105;
                bool alt = vk == 0x12 || vk == 0xA4 || vk == 0xA5;
                if (alt && down) { if (_altDown == 0) { _altDown = Environment.TickCount64; _altClean = true; } }
                else if (alt && up)
                {
                    bool tap = _altDown != 0 && _altClean && Environment.TickCount64 - _altDown < 350;
                    _altDown = 0;
                    if (tap) BeginInvoke(ToggleInteractive);
                }
                else if (down) _altClean = false;
            }
        }
        catch { }
        return CallNextHookEx(_kbHook, code, wParam, lParam);
    }

    protected override void Dispose(bool disposing)
    {
        if (_kbHook != IntPtr.Zero) UnhookWindowsHookEx(_kbHook);
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);

    /// <summary>
    /// Windows only lets the program the user last typed into take focus. After an Alt tap that is the game, so
    /// borrow its input queue for a moment; otherwise the cursor shows but the game keeps getting mouse and keys.
    /// </summary>
    private void TakeFocus()
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            uint fgThread = GetWindowThreadProcessId(fg, out _), me = GetCurrentThreadId();
            bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
            BringWindowToTop(Handle);
            SetForegroundWindow(Handle);
            Activate();
            Focus();
            if (attached) AttachThreadInput(me, fgThread, false);
        }
        catch { Activate(); }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr h);

    // ---------------- Win32 ----------------

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
}
