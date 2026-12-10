using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Windows.Forms;

namespace LightFeather
{
    internal static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(15, 17, 21);
        public static readonly Color Surface = Color.FromArgb(22, 25, 32);
        public static readonly Color Surface2 = Color.FromArgb(31, 35, 44);
        public static readonly Color Border = Color.FromArgb(46, 51, 63);
        public static readonly Color Text = Color.FromArgb(231, 233, 238);
        public static readonly Color Muted = Color.FromArgb(140, 148, 165);
        public static readonly Color Accent = Color.FromArgb(52, 211, 153);
        public static readonly Color AccentHover = Color.FromArgb(94, 228, 178);
        public static readonly Color Warn = Color.FromArgb(245, 180, 60);

        public static readonly Font Body = new Font("Segoe UI", 9.5f);
        public static readonly Font BodyBold = new Font("Segoe UI Semibold", 9.5f);
        public static readonly Font Small = new Font("Segoe UI", 8.5f);
        public static readonly Font Title = new Font("Segoe UI Semibold", 15f);
        public static readonly Font Hero = new Font("Segoe UI Semibold", 11.5f);
        public static readonly Font Mono = new Font("Consolas", 9f);

        public static GraphicsPath Rounded(Rectangle r, int radius)
        {
            int d = Math.Max(2, radius * 2);
            var path = new GraphicsPath();
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>Dark scroll bars and selection colours for a native control.</summary>
        public static void Dark(Control control)
        {
            control.HandleCreated += (s, e) => Native.SetWindowTheme(control.Handle, "DarkMode_Explorer", null);
        }

        public static void DoubleBuffer(Control control)
        {
            typeof(Control).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(control, true, null);
        }

        public static Button Button(string text, float scale)
        {
            var b = new Button
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                BackColor = Surface2,
                ForeColor = Text,
                Font = Body,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding((int)(8 * scale), (int)(2 * scale), (int)(8 * scale), (int)(2 * scale)),
                Margin = new Padding((int)(8 * scale), (int)(6 * scale), 0, 0),
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false,
            };
            b.FlatAppearance.BorderColor = Border;
            b.FlatAppearance.MouseOverBackColor = Border;
            b.FlatAppearance.MouseDownBackColor = Surface;
            return b;
        }

        public static ListView List(float scale, params object[] columns)
        {
            var list = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                CheckBoxes = true,
                FullRowSelect = true,
                HideSelection = true,
                MultiSelect = false,
                BorderStyle = BorderStyle.None,
                BackColor = Surface,
                ForeColor = Text,
                Font = Body,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
                OwnerDraw = true,
                ShowItemToolTips = true,
            };
            for (int i = 0; i + 1 < columns.Length; i += 2)
            {
                int width = (int)columns[i + 1];
                var header = list.Columns.Add((string)columns[i], (int)(Math.Abs(width) * scale));
                if (width < 0) header.TextAlign = HorizontalAlignment.Right;
            }

            list.DrawColumnHeader += (s, e) =>
            {
                using (var brush = new SolidBrush(Surface2)) e.Graphics.FillRectangle(brush, e.Bounds);
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
                    | (e.Header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
                TextRenderer.DrawText(e.Graphics, e.Header.Text, Small, Rectangle.Inflate(e.Bounds, -(int)(8 * scale), 0), Muted, flags);
            };
            list.DrawItem += (s, e) => e.DrawDefault = true;
            list.DrawSubItem += (s, e) => e.DrawDefault = true;

            list.ClientSizeChanged += (s, e) => FitColumns(list, scale);
            list.HandleCreated += (s, e) => FitColumns(list, scale);

            Dark(list);
            DoubleBuffer(list);
            return list;
        }

        /// <summary>Gives the last column whatever width is left, so no bare header strip or sideways scroll bar shows.</summary>
        public static void FitColumns(ListView list, float scale)
        {
            if (!list.IsHandleCreated || list.Columns.Count == 0) return;
            Native.RECT client;
            if (!Native.GetClientRect(list.Handle, out client)) return;
            int rest = client.Right - client.Left;
            // Leave room for the vertical scroll bar even before it appears, so it never forces a sideways one.
            bool hasVerticalBar = (Native.GetWindowLong(list.Handle, -16) & 0x00200000) != 0;
            if (!hasVerticalBar) rest -= SystemInformation.VerticalScrollBarWidth;
            for (int i = 0; i < list.Columns.Count - 1; i++) rest -= list.Columns[i].Width;
            var last = list.Columns[list.Columns.Count - 1];
            int width = Math.Max(rest, (int)(120 * scale));
            if (last.Width != width) last.Width = width;
        }
    }

    /// <summary>The large button that turns the mode on and off.</summary>
    internal sealed class HeroButton : Control
    {
        public bool Active, Busy;
        /// <summary>Text when on and off; the defaults name gaming mode.</summary>
        public string OnLabel = "EXIT GAMING MODE", OffLabel = "ENTER GAMING MODE";
        bool hover, down;

        public HeroButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);

            var rect = new Rectangle(1, 1, Width - 3, Height - 3);
            Color fill, text;
            if (Busy) { fill = Theme.Surface2; text = Theme.Muted; }
            else if (Active) { fill = hover ? Theme.AccentHover : Theme.Accent; text = Theme.Bg; }
            else { fill = down ? Theme.Surface : hover ? Theme.Border : Theme.Surface2; text = Theme.Accent; }

            using (var path = Theme.Rounded(rect, Height / 5))
            {
                using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
                using (var pen = new Pen(Busy ? Theme.Border : Theme.Accent, 1.5f)) g.DrawPath(pen, path);
            }

            string label = Busy ? "WORKING…" : Active ? OnLabel : OffLabel;
            TextRenderer.DrawText(g, label, Theme.Hero, rect, text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    /// <summary>One setting: a title, a line of explanation, and a switch.</summary>
    /// <summary>A row with a title, a description and a few choices side by side, one of them picked.</summary>
    internal sealed class ChoiceRow : Control
    {
        readonly string title, description;
        readonly string[] choices;
        readonly Func<int> get;
        readonly Action<int> set;
        readonly Func<bool> enabled;
        readonly float scale;

        /// <param name="enabled">False greys the row out and ignores clicks, for a choice that belongs to an option that is off.</param>
        public ChoiceRow(string title, string description, string[] choices, Func<int> get, Action<int> set, Func<bool> enabled, float scale)
        {
            this.title = title;
            this.description = description;
            this.choices = choices;
            this.get = get;
            this.set = set;
            this.enabled = enabled;
            this.scale = scale;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Top;
            Height = (int)(58 * scale);
            Cursor = Cursors.Hand;
        }

        Rectangle Segment(int i)
        {
            int w = (int)(66 * scale), h = (int)(24 * scale);
            int left = Width - w * choices.Length - (int)(12 * scale);
            return new Rectangle(left + i * w, (Height - h) / 2, w, h);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (enabled())
                for (int i = 0; i < choices.Length; i++)
                    if (Segment(i).Contains(e.Location) && i != get())
                    {
                        set(i);
                        Invalidate();
                    }
            base.OnMouseClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);
            bool on = enabled();
            int picked = get();

            var all = Rectangle.Union(Segment(0), Segment(choices.Length - 1));
            using (var path = Theme.Rounded(all, all.Height / 2))
            using (var brush = new SolidBrush(Theme.Surface2))
                g.FillPath(brush, path);
            int pad = (int)(2 * scale);
            for (int i = 0; i < choices.Length; i++)
            {
                var r = Segment(i);
                if (i == picked)
                {
                    var inner = Rectangle.Inflate(r, -pad, -pad);
                    using (var path = Theme.Rounded(inner, inner.Height / 2))
                    using (var brush = new SolidBrush(on ? Theme.Accent : Theme.Border))
                        g.FillPath(brush, path);
                }
                TextRenderer.DrawText(g, choices[i], Theme.Small, r, i == picked && on ? Theme.Bg : on ? Theme.Text : Theme.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }

            int textWidth = all.Left - (int)(20 * scale);
            TextRenderer.DrawText(g, title, Theme.BodyBold, new Rectangle(0, (int)(9 * scale), textWidth, (int)(20 * scale)),
                on ? Theme.Text : Theme.Muted, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, description, Theme.Small, new Rectangle(0, (int)(30 * scale), textWidth, (int)(20 * scale)),
                Theme.Muted, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            using (var pen = new Pen(Theme.Surface2)) g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
        }
    }

    internal sealed class ToggleRow : Control
    {
        readonly string title, description;
        readonly Func<bool> get;
        readonly Action<bool> set;
        readonly float scale;

        public ToggleRow(string title, string description, Func<bool> get, Action<bool> set, float scale)
        {
            this.title = title;
            this.description = description;
            this.get = get;
            this.set = set;
            this.scale = scale;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Top;
            Height = (int)(58 * scale);
            Cursor = Cursors.Hand;
        }

        protected override void OnClick(EventArgs e)
        {
            set(!get());
            Invalidate();
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);
            bool on = get();

            int w = (int)(38 * scale), h = (int)(20 * scale), pad = (int)(3 * scale);
            var track = new Rectangle(Width - w - (int)(12 * scale), (Height - h) / 2, w, h);
            using (var path = Theme.Rounded(track, h / 2))
            using (var brush = new SolidBrush(on ? Theme.Accent : Theme.Border))
                g.FillPath(brush, path);
            int knob = h - pad * 2;
            int x = on ? track.Right - knob - pad : track.Left + pad;
            using (var brush = new SolidBrush(on ? Theme.Bg : Theme.Muted))
                g.FillEllipse(brush, x, track.Top + pad, knob, knob);

            int textWidth = track.Left - (int)(20 * scale);
            TextRenderer.DrawText(g, title, Theme.BodyBold, new Rectangle(0, (int)(9 * scale), textWidth, (int)(20 * scale)),
                Theme.Text, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, description, Theme.Small, new Rectangle(0, (int)(30 * scale), textWidth, (int)(20 * scale)),
                Theme.Muted, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            using (var pen = new Pen(Theme.Surface2)) g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
        }
    }
}
