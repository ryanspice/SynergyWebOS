using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace DragonTray;

internal sealed partial class Flyout
{
    // Keep actual checkbox/button HWNDs and native tab navigation. Only the drawing changes.
    private sealed class SwitchRow : CheckBox
    {
        private readonly Flyout owner;
        private readonly string symbol;
        private readonly System.Windows.Forms.Timer motion = new() { Interval = 15 };
        private string caption = "";
        private bool hover;
        private long started;

        public SwitchRow(Flyout owner, string label, string symbol)
        {
            this.owner = owner;
            this.symbol = symbol;
            Text = AccessibleName = label;
            AutoCheck = false;
            AutoSize = false;
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            UseVisualStyleBackColor = false;
            FlatStyle = FlatStyle.Flat;
            motion.Tick += (_, _) =>
            {
                if (!Visible || Environment.TickCount64 - started >= 110) motion.Stop();
                Invalidate(owner.R(286, 16, 48, 28));
            };
        }

        internal void Set(Row row, string device = "")
        {
            string text = string.IsNullOrWhiteSpace(row.Detail) ? device : row.Detail;
            string help = row.On && device.Length > 0 && !text.Contains(device, StringComparison.OrdinalIgnoreCase)
                ? $"{text} · {device}" : text;
            if (Checked == row.On && Enabled == row.Enabled && caption == text && AccessibleDescription == help)
                return;
            caption = text;
            if (Visible && Checked != row.On && SystemInformation.IsMenuAnimationEnabled)
            {
                started = Environment.TickCount64;
                motion.Start();
            }
            Checked = row.On;
            Enabled = row.Enabled;
            AccessibleDescription = help;
            owner.hints.SetToolTip(this, help);
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        private void DrawSymbol(Graphics g, Color ink)
        {
            if (symbol.Length > 0)
            {
                Label(g, symbol, owner.glyph, ink, owner.R(4, 0, 36, 58), TextFormatFlags.HorizontalCenter);
                return;
            }
            var saved = g.Save();
            g.ScaleTransform(owner.ScaleFactor, owner.ScaleFactor);
            using var pen = new Pen(ink, 1.45f) { StartCap = LineCap.Round, EndCap = LineCap.Round,
                LineJoin = LineJoin.Round };
            if (this == owner.book)
            {
                g.DrawRectangle(pen, 14, 22, 16, 11);
                g.DrawLines(pen, new PointF[] { new(14,33), new(11,36), new(33,36), new(30,33) });
            }
            else
            {
                g.DrawRectangle(pen, 12, 21, 20, 13);
                g.DrawLine(pen, 17, 37, 27, 37);
            }
            g.Restore(saved);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var c = owner.colors;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(c.Card);
            if (Enabled && hover) Rounded(g, ClientRectangle, owner.P(6), c.Hover);
            Color ink = Enabled ? c.Ink : c.Muted;
            DrawSymbol(g, Enabled && Checked ? c.Accent : ink);
            Label(g, Text, owner.body, ink, owner.R(44, caption.Length == 0 ? 17 : 8, 230, 22));
            Label(g, caption, owner.detail, c.Muted, owner.R(44, 31, 230, 18));

            var track = owner.R(290, 19, 40, 20);
            Color trackColor = !Enabled ? c.Line : Checked ? c.Accent : c.Muted;
            Rounded(g, track, track.Height, trackColor);
            if (!Checked)
                Rounded(g, Rectangle.Inflate(track, -owner.P(1), -owner.P(1)), track.Height,
                    hover && Enabled ? c.Hover : c.Card);
            int radius = owner.P(hover && Enabled ? 6.5f : 5.5f);
            float t = motion.Enabled ? Math.Clamp((Environment.TickCount64 - started) / 110f, 0f, 1f) : 1;
            float eased = 1 - (1 - t) * (1 - t) * (1 - t);
            int x = owner.P(300 + 20 * (Checked ? eased : 1 - eased));
            using var fill = new SolidBrush(!Enabled || !Checked ? c.Muted : c.OnAccent);
            g.FillEllipse(fill, x - radius, owner.P(29) - radius, radius * 2, radius * 2);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -2, -2), c.Ink, c.Card);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) motion.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class CommandButton : Button
    {
        private readonly Flyout owner;
        private readonly string symbol;
        private readonly bool compact;
        private bool hover;

        public CommandButton(Flyout owner, string label, string symbol, bool compact)
        {
            this.owner = owner;
            this.symbol = symbol;
            this.compact = compact;
            Text = AccessibleName = label;
            AutoSize = false;
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var c = owner.colors;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(c.Ground);
            if (hover) Rounded(g, ClientRectangle, owner.P(6), c.Hover);
            if (compact)
                Label(g, symbol, owner.glyph, c.Ink, ClientRectangle, TextFormatFlags.HorizontalCenter);
            else
            {
                bool right = this == owner.reconnectAudio;
                var ink = !Enabled ? c.Muted : right ? c.Accent : c.Ink;
                Label(g, symbol, owner.glyph, ink, owner.R(right ? 126 : 9, 0, 26, 34), TextFormatFlags.HorizontalCenter);
                Label(g, Text, owner.body, ink, owner.R(right ? 4 : 40, 0, 116, 34),
                    right ? TextFormatFlags.Right : TextFormatFlags.Left);
            }
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -2, -2), c.Ink, c.Ground);
        }
    }

    private sealed class VolumeControl : Control
    {
        private readonly Flyout owner;
        private readonly Action<int> commit;
        private int value, dragStart;
        private bool dragging, hover;

        internal VolumeControl(Flyout owner, Action<int> commit)
        {
            this.owner = owner;
            this.commit = commit;
            DoubleBuffered = true;
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleName = "TV audio volume";
            AccessibleRole = AccessibleRole.Slider;
            Cursor = Cursors.Hand;
            owner.hints.SetToolTip(this, "Volume for TV audio on this PC");
        }

        internal void Sync(int percent, bool enabled)
        {
            Enabled = enabled;
            if (!Enabled) dragging = false;
            if (!dragging) SetLocal(percent);
        }

        private void SetLocal(int percent)
        {
            int next = Math.Clamp(percent, 0, 100);
            if (value == next && AccessibleDescription != null) return;
            value = next;
            AccessibleDescription = $"{value} percent";
            Invalidate();
        }

        private void Adjust(int next)
        {
            int last = value;
            SetLocal(next);
            if (last != value) commit(value);
        }

        private int TrackStart => owner.P(20);
        private int TrackEnd => Width - owner.P(65);
        private int At(int x) => (int)Math.Round(100d * (x - TrackStart) / Math.Max(1, TrackEnd - TrackStart));
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || e.X > TrackEnd + owner.P(10)) return;
            Focus();
            Capture = true;
            dragging = true;
            dragStart = value;
            SetLocal(At(e.X));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging) SetLocal(At(e.X));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (dragging && e.Button == MouseButtons.Left)
            {
                SetLocal(At(e.X));
                dragging = false;
                Capture = false;
                if (value != dragStart) commit(value);
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (dragging && !Capture)
            {
                dragging = false;
                SetLocal(dragStart);
            }
        }

        protected override bool IsInputKey(Keys keyData) => keyData is Keys.Left or Keys.Right or Keys.Up or
            Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                case Keys.Left: case Keys.Down: Adjust(value - 2); break;
                case Keys.Right: case Keys.Up: Adjust(value + 2); break;
                case Keys.PageUp: Adjust(value + 10); break;
                case Keys.PageDown: Adjust(value - 10); break;
                case Keys.Home: Adjust(0); break;
                case Keys.End: Adjust(100); break;
                default: base.OnKeyDown(e); return;
            }
            e.Handled = true;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (!dragging) Adjust(value + Math.Sign(e.Delta) * 2);
            base.OnMouseWheel(e);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var c = owner.colors;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(c.Card);
            var accent = Enabled ? c.Accent : c.Muted;
            int x = TrackStart + (TrackEnd - TrackStart) * value / 100;
            int y = Height / 2;
            int thick = owner.P(4);
            Rounded(g, new(TrackStart, y - thick / 2, TrackEnd - TrackStart, thick), thick, c.Line);
            Rounded(g, new(TrackStart, y - thick / 2, x - TrackStart, thick), thick, accent);
            int radius = owner.P(10);
            int inner = owner.P((hover || dragging) && Enabled ? 7 : 5.5f);
            using var rim = new Pen(c.Line, owner.P(1));
            using var outer = new SolidBrush(c.Card);
            using var thumb = new SolidBrush(accent);
            g.FillEllipse(outer, x - radius, y - radius, radius * 2, radius * 2);
            g.DrawEllipse(rim, x - radius, y - radius, radius * 2, radius * 2);
            g.FillEllipse(thumb, x - inner, y - inner, inner * 2, inner * 2);
            Label(g, $"{value}%", owner.body, Enabled ? c.Ink : c.Muted, owner.R(284, 0, 46, 42), TextFormatFlags.Right);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -2, -2), c.Ink, c.Card);
        }
    }
}
