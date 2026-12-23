using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DragonTray;

internal sealed class TrayShell : ApplicationContext
{
    private readonly Controller controller;
    private readonly Flyout panel;
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip menu = new();
    private NetworkPanel? network;
    private ControllerPanel? controllers;
    private Icon icon;
    private bool disposed;

    public TrayShell(Controller controller)
    {
        this.controller = controller;
        panel = new Flyout(controller);
        // Create the window once. No browser, process start or network request on click.
        _ = panel.Handle;
        menu.Items.Add("Open Dragon Connect", null, (_, _) => ShowPanel());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Network status…",null,(_,_)=>{
            if(network==null || network.IsDisposed)network=new NetworkPanel(controller);
            if(!network.Visible) network.Show();
            network.Activate();
        });
        menu.Items.Add("Controllers…",null,(_,_)=>{
            if(controllers==null || controllers.IsDisposed)controllers=new ControllerPanel();
            if(!controllers.Visible) controllers.Show();
            controllers.Activate();
        });
        var audio=menu.Items.Add("TV audio",null,(_,_)=>controller.Toggle("audio"));
        var reconnect=menu.Items.Add("Reconnect TV audio", null, (_, _) => controller.ReconnectAudio());
        menu.Items.Add(new ToolStripSeparator());
        var local=menu.Items.Add("Lock to this PC",null,(_,_)=>controller.Toggle("lock"));
        var allow=menu.Items.Add("Allow all crossings",null,(_,_)=>controller.AllowCrossings());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Windows volume mixer", null, (_, _) => controller.OpenAudio());
        menu.Items.Add(new ToolStripSeparator());
        var setup=new ToolStripMenuItem("Advanced");
        setup.DropDownItems.Add("Synergy pairing and layout…",null,(_,_)=>controller.OpenDragon());
        menu.Items.Add(setup);
        menu.Items.Add("Exit Dragon Connect", null, (_, _) =>
        {
            controller.Quit();
            ExitThread();
        });
        menu.ShowImageMargin = false;
        menu.Opening += (_, _) =>
        {
            var s=controller.State;
            audio.Text=s.Audio.On ? "Stop TV audio" : "Start TV audio";
            audio.Enabled=s.Audio.Enabled;
            reconnect.Enabled=s.CanReconnect;
            local.Text=s.Lock.On ? "Unlock this PC’s edges" : "Lock to this PC";
            local.Enabled=s.Lock.Enabled;
            allow.Enabled=s.Lock.On || (s.Book.Enabled && !s.Book.On) || (s.Tv.Enabled && !s.Tv.On);
            var colors = Palette.Current();
            menu.ForeColor = colors.Ink;
            menu.BackColor = colors.Card;
            menu.Renderer = new ToolStripProfessionalRenderer(new MenuColors(colors)) { RoundedEdges = false };
        };

        icon = MakeIcon();
        tray = new NotifyIcon { Icon = icon, ContextMenuStrip = menu };
        tray.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            if (panel.Visible) panel.Hide();
            // Clicking this icon can deactivate the flyout before MouseClick arrives.
            else if (Environment.TickCount64 - panel.LastDismissal > 260) ShowPanel();
        };
        controller.Changed += UpdateState;
        SystemEvents.UserPreferenceChanged += PreferencesChanged;
        UpdateState();
        tray.Visible = true;
    }

    internal void ShowPanel()
    {
        if (disposed) return;
        panel.Present();
        panel.BeginInvoke(new Action(() => { if (!disposed) controller.Refresh(); }));
    }

    private void UpdateState()
    {
        if (disposed) return;
        var state = controller.State;
        var tip = $"{state.Heading} · {state.Detail} · {state.Network} · {state.Audio.Detail}";
        if (tip.Length > 120) tip = tip[..119] + "…";
        if (tray.Text != tip) tray.Text = tip;
        panel.Apply(state);
    }

    private void PreferencesChanged(object sender, UserPreferenceChangedEventArgs args)
    {
        if (disposed || !panel.IsHandleCreated) return;
        panel.BeginInvoke(new Action(() =>
        {
            if (disposed) return;
            var old = icon;
            tray.Icon = icon = MakeIcon();
            old.Dispose();
            panel.RefreshTheme();
        }));
    }

    private sealed class MenuColors(Palette colors) : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => colors.Card;
        public override Color MenuBorder => colors.Line;
        public override Color MenuItemSelected => colors.Hover;
        public override Color MenuItemBorder => colors.Hover;
        public override Color SeparatorDark => colors.Line;
        public override Color SeparatorLight => colors.Card;
    }

    // One linked pair of displays. The left-hand display gets a stem, the right a
    // shorter tablet silhouette. Draw at native small-icon resolution for the taskbar.
    private static Icon MakeIcon()
    {
        int size = Math.Max(16, SystemInformation.SmallIconSize.Width);
        using var bitmap = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.ScaleTransform(size / 16f, size / 16f);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color ink = SystemInformation.HighContrast ? SystemColors.WindowText :
                Palette.LightTheme("SystemUsesLightTheme") ? Color.FromArgb(30, 30, 30) : Color.White;
            DrawMark(g, ink);
        }
        var handle = bitmap.GetHicon();
        try
        {
            using var temporary = Icon.FromHandle(handle);
            return (Icon)temporary.Clone();
        }
        finally { DestroyIcon(handle); }
    }

    internal static void DrawMark(Graphics g, Color color)
    {
        using var p = new Pen(color, 1.45f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLines(p, new PointF[] {new(5,11), new(1,11), new(1,3), new(11,3), new(11,5)});
        g.DrawLine(p, 4, 11, 4, 13);
        g.DrawLine(p, 2.5f, 13, 5.5f, 13);
        g.DrawRectangle(p, 8, 7, 7, 6);
    }

    protected override void ExitThreadCore()
    {
        Cleanup();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Cleanup();
        base.Dispose(disposing);
    }

    private void Cleanup()
    {
        if (disposed) return;
        disposed = true;
        controller.Changed -= UpdateState;
        SystemEvents.UserPreferenceChanged -= PreferencesChanged;
        tray.Visible = false;
        tray.Dispose();
        icon.Dispose();
        menu.Dispose();
        network?.Dispose();
        controllers?.Dispose();
        panel.Dispose();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}
