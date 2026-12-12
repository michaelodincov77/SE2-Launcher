using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace SE2Launcher;

/// <summary>
/// Player name tags over the game: a click-through, see-through window that only draws while the game is in front.
/// The game patch writes where each other player's head is on screen into admin-link\view.txt (only players who
/// broadcast their name; admins get everyone, hidden ones in grey).
/// </summary>
internal sealed class NamesLayer : Form
{
    private static readonly Color Key = Color.FromArgb(1, 2, 3);
    private readonly Process _game;
    private readonly string _link;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
    private System.IO.MemoryMappedFiles.MemoryMappedFile? _mmf;
    private System.IO.MemoryMappedFiles.MemoryMappedViewAccessor? _mmv;
    private int _lastSeq = -1;
    private IntPtr _gw;
    private long _gwAt;
    private readonly Font _font = new("Segoe UI", 10f, FontStyle.Bold);
    private List<(float x, float y, string dist, bool hidden, string name)> _tags = new();

    public NamesLayer(Process game, string linkDir)
    {
        _game = game;
        _link = linkDir;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Key;
        TransparencyKey = Key;
        DoubleBuffered = true;
        _timer.Tick += (_, _) => Pump();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x20 | 0x80000 | 0x80 | 0x08000000; // transparent to clicks, layered, tool window, never activated
            return cp;
        }
    }

    public bool Enabled2 { get; private set; }

    public void SetEnabled(bool on)
    {
        Enabled2 = on;
        string flag = Path.Combine(_link, "names-on.txt");
        try { Directory.CreateDirectory(_link); if (on) File.WriteAllText(flag, "1"); else File.Delete(flag); } catch { }
        if (on) _timer.Start(); else { _timer.Stop(); Hide(); }
    }

    private void Pump()
    {
        if (_game.HasExited) { SetEnabled(false); return; }
        if (_gw == IntPtr.Zero || Environment.TickCount64 - _gwAt > 2000 || !IsWindow(_gw)) { _gw = GameLauncher.GameWindow(_game); _gwAt = Environment.TickCount64; }
        IntPtr gw = _gw;
        IntPtr fg = GetForegroundWindow();
        bool gameInFront = gw != IntPtr.Zero && (fg == gw || fg == Handle || IsOurWindow(fg));
        if (!gameInFront) { if (Visible) Hide(); return; }
        if (GetClientRect(gw, out RECT rc))
        {
            var p = new POINT();
            ClientToScreen(gw, ref p);
            var b = new Rectangle(p.X, p.Y, rc.Right - rc.Left, rc.Bottom - rc.Top);
            if (Bounds != b) Bounds = b;
        }
        if (!Visible) Show();
        string? text = ReadShared();
        if (text == null) return; // nothing new since the last frame
        var tags = new List<(float, float, string, bool, string)>();
        foreach (string l in text.Split('\n'))
        {
            string[] s = l.Split('|');
            if (s.Length < 6 || s[0] != "P") continue;
            try { tags.Add((float.Parse(s[1], CultureInfo.InvariantCulture), float.Parse(s[2], CultureInfo.InvariantCulture), s[3], s[4] == "1", string.Join("|", s, 5, s.Length - 5))); } catch { }
        }
        _tags = tags;
        Invalidate();
    }

    /// <summary>The game writes the name tags into shared memory every frame: [int seq][int length][UTF-8 text].</summary>
    private string? ReadShared()
    {
        try
        {
            if (_mmv == null)
            {
                _mmf = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting("SE2HookNames");
                _mmv = _mmf.CreateViewAccessor(0, 65536, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read);
            }
            int seq = _mmv.ReadInt32(0);
            if (seq == _lastSeq) return null;
            int len = _mmv.ReadInt32(4);
            if (len < 0 || len > 65536 - 8) return null;
            byte[] b = new byte[len];
            _mmv.ReadArray(8, b, 0, len);
            if (_mmv.ReadInt32(0) != seq) return null; // being rewritten: take the next one
            _lastSeq = seq;
            return System.Text.Encoding.UTF8.GetString(b);
        }
        catch { _mmv = null; _mmf = null; return null; }
    }

    private static bool IsOurWindow(IntPtr h)
    {
        GetWindowThreadProcessId(h, out uint pid);
        return pid == (uint)Environment.ProcessId;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        // crisp, unsmoothed text: smoothing would blend into the see-through colour and leave a halo
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.SingleBitPerPixelGridFit;
        int w = ClientSize.Width, h = ClientSize.Height;
        using var outline = new SolidBrush(Color.FromArgb(10, 10, 10));
        foreach (var t in _tags)
        {
            Color c = t.hidden ? Color.FromArgb(170, 176, 188) : Color.White;
            string name = t.hidden ? t.name + " (hidden)" : t.name;
            SizeF ns = g.MeasureString(name, _font);
            // the game gives a point just above the helmet; sit the name right on it
            float x = t.x * w - ns.Width / 2, y = t.y * h - ns.Height + 6;
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    if (dx != 0 || dy != 0) g.DrawString(name, _font, outline, x + dx, y + dy);
            using var fill = new SolidBrush(c);
            g.DrawString(name, _font, fill, x, y);
        }
    }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
}
