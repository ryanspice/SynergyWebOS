using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DragonTray;

internal sealed record Palette(Color Ground, Color Card, Color Ink, Color Muted, Color Line,
    Color Hover, Color Accent, Color OnAccent, Color Warning)
{
    internal static bool LightTheme(string key)
    {
        try
        {
            const string path = @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize";
            return Registry.GetValue(path, key, 1) is not 0;
        }
        catch (System.Security.SecurityException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
        catch (System.IO.IOException) { return true; }
    }

    internal static Palette Current()
    {
        if (SystemInformation.HighContrast)
            return new(SystemColors.Window, SystemColors.Window, SystemColors.WindowText,
                SystemColors.WindowText, SystemColors.WindowText, SystemColors.Control,
                SystemColors.Highlight, SystemColors.HighlightText, SystemColors.WindowText);
        static Color C(int rgb) => Color.FromArgb(255, Color.FromArgb(rgb));
        return LightTheme("AppsUseLightTheme")
            ? new(C(0xF2F5F8), Color.White, C(0x191C20), C(0x545B64), C(0xDCE1E6),
                  C(0xE8EEF5), C(0x0067C0), Color.White, C(0x93540B))
            : new(C(0x202226), C(0x2D3035), C(0xF6F7FA), C(0xB9C0CA), C(0x41454B),
                  C(0x393E46), C(0x65CEFF), C(0x13232D), C(0xFFCE83));
    }
}

internal sealed partial class Flyout : Form
{
    private const int WidthDip = 376;
    private const int BaseHeight = 563;
    private readonly Controller controller;
    private readonly ToolTip hints = new() { InitialDelay = 380, ReshowDelay = 120, AutoPopDelay = 10000 };
    private readonly SwitchRow audio, reserve, screenLock, book, tv;
    private readonly CommandButton refresh, openAudio, reconnectAudio;
    private readonly VolumeControl volume;
    private Snapshot state;
    private Screen? anchor;
    private int messageHeight;
    private bool placing;
    private Font title = null!, body = null!, detail = null!, glyph = null!;
    private Palette colors = Palette.Current();
    internal long LastDismissal { get; private set; } = -1000;

    internal Flyout(Controller controller)
    {
        this.controller = controller;
        state = controller.State;
        Text = "Dragon Connect";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = colors.Ground;
        audio = AddSwitch("LG TV audio", "\uE767", "audio");
        volume = new VolumeControl(this, controller.SetVolume);
        Controls.Add(volume);
        reserve = AddSwitch("Listening mode", "\uE7F6", "reserve");
        screenLock = AddSwitch("Lock to this PC", "\uE72E", "lock");
        book = AddSwitch("Spice Book", "", "book");
        tv = AddSwitch("LG C3", "", "tv");
        openAudio = AddButton("Volume mixer", "\uE9E9", controller.OpenAudio);
        reconnectAudio = AddButton("Reconnect audio", "\uE895", controller.ReconnectAudio);
        refresh = AddButton("Refresh", "\uE72C", controller.Refresh, true);
        ResizeForDpi();
        Apply(state);
    }

    private SwitchRow AddSwitch(string label, string symbol, string id)
    {
        var row = new SwitchRow(this, label, symbol);
        row.Click += (_, _) => controller.Toggle(id);
        Controls.Add(row);
        return row;
    }

    private CommandButton AddButton(string label, string symbol, Action action, bool compact = false)
    {
        var button = new CommandButton(this, label, symbol, compact);
        button.Click += (_, _) => action();
        hints.SetToolTip(button, label);
        Controls.Add(button);
        return button;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
            cp.ExStyle |= 0x80;       // WS_EX_TOOLWINDOW
            return cp;
        }
    }

    internal void Present()
    {
        anchor = Screen.FromPoint(Cursor.Position);
        Place();
        if (!Visible) Show();
        Activate();
        SetForegroundWindow(Handle);
    }

    private void Place()
    {
        if (placing) return;
        placing = true;
        try
        {
            var screen = anchor ?? Screen.PrimaryScreen!;
            var area = screen.WorkingArea;
            int w = P(WidthDip), h = P(BaseHeight) + messageHeight, pad = P(10);
            bool atTop = area.Top > screen.Bounds.Top && area.Bottom == screen.Bounds.Bottom;
            bool atLeft = area.Left > screen.Bounds.Left && area.Right == screen.Bounds.Right;
            int x = atLeft ? area.Left + pad : Math.Max(area.Left, area.Right - w - pad);
            int y = atTop ? area.Top + pad : Math.Max(area.Top, area.Bottom - h - pad);
            Bounds = new Rectangle(x, y, w, h);
        }
        finally { placing = false; }
    }

    internal void Apply(Snapshot value)
    {
        var before = state;
        state = value;
        audio.Set(value.Audio, value.AudioDevice);
        reconnectAudio.Enabled=value.Audio is { On:true, Enabled:true };
        hints.SetToolTip(reconnectAudio,reconnectAudio.Enabled ?
            "Reconnect just the TV audio stream" : "Turn on TV audio to reconnect");
        reserve.Set(value.Reserve ?? new Row(false,false,"Start TV audio to enable"));
        screenLock.Set(value.Lock);
        if (before.Network!=value.Network || before.History!=value.History || before.Health!=value.Health)
        {
            AccessibleDescription=$"{value.Detail}. {value.Network}. {value.Health}";
            Invalidate(R(12, 234, 352, 63));
        }
        book.Set(value.Book);
        tv.Set(value.Tv);
        volume.Sync(value.Volume, value.Audio.On && value.Audio.Enabled);
        if (before.Message != value.Message) Arrange();
        if (before.Heading != value.Heading || before.Detail != value.Detail || before.Message != value.Message)
            Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        RefreshTheme();
        ResizeForDpi();
    }

    internal void RefreshTheme()
    {
        colors = Palette.Current();
        BackColor = colors.Ground;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            int dark = colors.Ground.GetBrightness() < .5f ? 1 : 0, round = 2;
            DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
            DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
        }
        Invalidate(true);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ResizeForDpi();
        // Reapply the logical bounds after WinForms has scaled all child windows.
        if (IsHandleCreated) BeginInvoke(new Action(() => { if (!IsDisposed) Arrange(); }));
    }

    private void FreeFonts()
    {
        title?.Dispose();
        body?.Dispose();
        detail?.Dispose();
        glyph?.Dispose();
    }

    private void ResizeForDpi()
    {
        FreeFonts();
        title = new Font("Segoe UI Semibold", 16 * ScaleFactor, GraphicsUnit.Pixel);
        body = new Font("Segoe UI", 14 * ScaleFactor, GraphicsUnit.Pixel);
        detail = new Font("Segoe UI", 12 * ScaleFactor, GraphicsUnit.Pixel);
        glyph = new Font(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)
            ? "Segoe Fluent Icons" : "Segoe MDL2 Assets", 18 * ScaleFactor, GraphicsUnit.Pixel);
        Arrange();
    }

    private void Arrange()
    {
        SuspendLayout();
        messageHeight = string.IsNullOrWhiteSpace(state.Message) ? 0 :
            P(12) + Math.Min(P(52), TextRenderer.MeasureText(state.Message, detail,
                new Size(P(332), 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height);
        hints.SetToolTip(this, "");
        refresh.Bounds = R(324, 15, 36, 36);
        audio.Bounds = R(16, 70, 344, 58);
        volume.Bounds = R(16, 129, 344, 42);
        reserve.Bounds = R(16, 172, 344, 58);
        screenLock.Bounds = R(16, 331, 344, 58);
        book.Bounds = R(16, 390, 344, 58);
        tv.Bounds = R(16, 449, 344, 58);
        openAudio.Bounds = R(12, 519, 160, 34) with { Y = P(519) + messageHeight };
        reconnectAudio.Bounds = R(204, 519, 160, 34) with { Y = P(519) + messageHeight };
        Place();
        ResumeLayout();
        Invalidate(true);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        // Disabled controls pass mouse messages to their parent. Keep the explanation
        // available even when that action is unavailable or its description is clipped.
        string help = e.Y < P(64) ? state.Detail :
            e.Y >= P(234) && e.Y < P(297) ? "Last 40 TV checks. Taller bars mean slower replies. A full amber bar means no reply. Gaps count empty audio buffers." :
            e.Y >= P(513) && e.Y < P(519) + messageHeight ? state.Message : "";
        if (GetChildAtPoint(e.Location) is SwitchRow { Enabled: false } row)
            help = row.AccessibleDescription ?? "";
        if (hints.GetToolTip(this) != help) hints.SetToolTip(this, help);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!Visible) return;
        LastDismissal = Environment.TickCount64;
        Hide();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        base.OnFormClosing(e);
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData == Keys.Escape) { Hide(); return true; }
        return base.ProcessDialogKey(keyData);
    }

    private float ScaleFactor => DeviceDpi / 96f;
    private int P(float dip) => (int)Math.Round(dip * ScaleFactor);
    private Rectangle R(int x, int y, int width, int height) => Rectangle.FromLTRB(P(x), P(y), P(x + width), P(y + height));
    private static void Label(Graphics g, string text, Font font, Color color, Rectangle area,
        TextFormatFlags alignment = TextFormatFlags.Left) =>
        TextRenderer.DrawText(g, text, font, area, color, alignment | TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

    private static void Rounded(Graphics g, Rectangle r, int radius, Color color)
    {
        int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        using var brush = new SolidBrush(color);
        if (d < 2) { g.FillRectangle(brush, r); return; }
        using var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        g.FillPath(brush, path);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var c = colors;
        Rounded(g, R(18, 15, 36, 36), P(10), c.Accent);
        var saved = g.Save();
        g.TranslateTransform(P(25), P(22));
        g.ScaleTransform(P(22) / 16f, P(22) / 16f);
        TrayShell.DrawMark(g, c.OnAccent);
        g.Restore(saved);
        Label(g, state.Heading, title, c.Ink, R(66, 10, 248, 24));
        Label(g, state.Detail, detail, c.Muted, R(66, 34, 248, 18));
        foreach (var box in new[] { R(12, 66, 352, 168), R(12, 327, 352, 184) })
        {
            Rounded(g, box, P(9), c.Line);
            Rounded(g, Rectangle.Inflate(box, -1, -1), P(9) - 1, c.Card);
        }
        Label(g, "Pointer crossings", detail, c.Muted, R(20, 299, 300, 25));
        using var separator = new Pen(c.Line);
        foreach (var y in new[] {171, 389, 448}) g.DrawLine(separator, P(60), P(y), P(343), P(y));
        Label(g, state.Network, body, c.Ink, R(20, 241, 183, 24));
        Label(g, state.Health, detail, c.Muted, R(20, 266, 332, 22));
        for (int i=0;i<40;++i)
        {
            int index=i+state.History.Length-40;
            char mark=index<0 ? '?' : state.History[index];
            int h=mark switch { '!' => 20, '4' => 17, '3' => 13, '2' => 9, '1' => 5, _ => 2 };
            Rounded(g,R(197+i*4,263-h,3,h),P(1),mark=='!' ? c.Warning : mark=='?' ? c.Line : c.Accent);
        }
        if (messageHeight > 0)
            TextRenderer.DrawText(g, state.Message, detail, new Rectangle(P(22), P(521), P(332), messageHeight - P(6)),
                c.Warning, TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            hints.Dispose();
            FreeFonts();
        }
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);
}
