using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace LightFeatherSetup
{
    /// <summary>The setup window, in Light Feather's own colours: install or update, or uninstall.</summary>
    internal sealed class SetupForm : Form
    {
        static readonly Color Bg = Color.FromArgb(15, 17, 21);
        static readonly Color Surface = Color.FromArgb(22, 25, 32);
        static readonly Color Surface2 = Color.FromArgb(31, 35, 44);
        static readonly Color Border = Color.FromArgb(46, 51, 63);
        static readonly Color Ink = Color.FromArgb(231, 233, 238);
        static readonly Color Muted = Color.FromArgb(140, 148, 165);
        static readonly Color Accent = Color.FromArgb(52, 211, 153);
        static readonly Color Warn = Color.FromArgb(245, 180, 60);
        static readonly Color Bad = Color.FromArgb(240, 100, 100);

        static readonly Font Body = new Font("Segoe UI", 9.5f);
        static readonly Font BodyBold = new Font("Segoe UI Semibold", 9.5f);
        static readonly Font Small = new Font("Segoe UI", 8.5f);
        static readonly Font Title = new Font("Segoe UI Semibold", 15f);
        static readonly Font Heading = new Font("Segoe UI Semibold", 10.5f);
        static readonly Font Mono = new Font("Consolas", 9f);

        readonly bool uninstall;
        readonly Options options;
        readonly float scale;
        readonly List<Check> checks;
        readonly Panel middle;
        readonly Button primary, secondary;
        readonly CheckBox autoStart, desktop, open, purge;
        TextBox logBox;
        bool working, finished;

        int S(int value) { return (int)Math.Round(value * scale); }

        public SetupForm(bool uninstall, Options options)
        {
            this.uninstall = uninstall;
            this.options = options;
            scale = DeviceDpi / 96f;
            string installed = Installer.InstalledVersion();

            Text = uninstall ? "Uninstall Light Feather" : "Light Feather Setup";
            AutoScaleMode = AutoScaleMode.None;
            Font = Body;
            BackColor = Bg;
            ForeColor = Ink;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            ClientSize = new Size(S(680), S(uninstall ? 480 : 730));
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            // ---------------------------------------------------- header
            var header = new Panel { Dock = DockStyle.Top, Height = S(108) };
            var logo = new PictureBox { Size = new Size(S(48), S(48)), Location = new Point(S(24), S(22)), SizeMode = PictureBoxSizeMode.Zoom };
            try { logo.Image = Icon.ExtractAssociatedIcon(Application.ExecutablePath).ToBitmap(); } catch { }
            var title = new Label
            {
                Text = uninstall ? "Uninstall Light Feather " + (installed ?? Installer.Version) : "Light Feather " + Installer.Version,
                Font = Title, AutoSize = true, Location = new Point(S(86), S(20)), ForeColor = Ink,
            };
            var subtitle = new Label
            {
                Text = uninstall ? "Light Feather puts back everything it changed, then its files are removed."
                    : "Each game gets the PC's full speed and the network's priority, with a crisp picture. Everything is put back when the game closes.",
                Font = Body, ForeColor = Muted, Location = new Point(S(86), S(54)), Size = new Size(S(570), S(48)),
            };
            header.Controls.AddRange(new Control[] { logo, title, subtitle });

            // ---------------------------------------------------- buttons
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = S(64), Padding = new Padding(S(24), S(14), S(24), S(16)) };
            primary = MakeButton(uninstall ? "Uninstall" : installed == null ? "Install" : "Update", true);
            secondary = MakeButton("Cancel", false);
            primary.Click += (s, e) => Start();
            secondary.Click += (s, e) => Close();
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, WrapContents = false };
            buttons.Controls.Add(secondary);
            buttons.Controls.Add(primary);
            bottom.Controls.Add(buttons);

            // ---------------------------------------------------- options and notes above the buttons
            var lower = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
                Padding = new Padding(S(22), S(4), S(24), 0),
            };
            if (uninstall)
            {
                purge = MakeCheck("Also delete Light Feather's settings, game list and log", options.Purge);
                lower.Controls.Add(purge);
            }
            else
            {
                autoStart = MakeCheck("Start with Windows, in the tray, so Smart Boost catches every game", options.AutoStart);
                desktop = MakeCheck("Desktop shortcut", options.Desktop);
                open = MakeCheck("Open Light Feather when setup finishes", options.Run);
                lower.Controls.AddRange(new Control[] { autoStart, desktop, open });
                var license = new LinkLabel
                {
                    Text = "Free for personal, non-commercial use (PolyForm Noncommercial 1.0.0). Installing means you accept its license.",
                    AutoSize = false, Size = new Size(S(630), S(36)), Font = Small, ForeColor = Muted, BackColor = Bg,
                    LinkColor = Accent, ActiveLinkColor = Accent, VisitedLinkColor = Accent, Margin = new Padding(S(2), S(8), 0, 0),
                };
                license.LinkArea = new LinkArea(license.Text.IndexOf("its license", StringComparison.Ordinal), "its license".Length);
                license.LinkClicked += (s, e) => ShowLicense();
                lower.Controls.Add(license);
            }

            // ---------------------------------------------------- middle: what this PC supports, then the progress
            middle = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(24), S(6), S(24), S(6)) };
            if (uninstall)
            {
                var what = new Label
                {
                    Dock = DockStyle.Fill, ForeColor = Ink, Font = Body,
                    Text = "First Light Feather ends a boost that is on and puts back what it changed: the apps it closed or held back,"
                        + " services, power plan and visual settings, network priority, the crisp picture's colours, and the launch"
                        + " settings and frame rate caps it gave your games. It also stops starting with Windows and removes its shortcuts."
                        + "\n\nThen its files go from " + Installer.InstalledDir() + ". Your settings stay for a later install unless you tick the box below.",
                };
                middle.Controls.Add(what);
            }
            else
            {
                checks = Checks.Run();
                var list = new CheckList(checks, scale) { Dock = DockStyle.Fill };
                var heading = new Label
                {
                    Dock = DockStyle.Top, Height = S(52), Font = Body, ForeColor = Muted,
                    Text = (installed == null ? "Installs in " + Installer.DefaultDir + "."
                            : "Light Feather " + installed + " is installed: setup updates it, and your settings and game list stay.")
                        + " Light Feather installs no drivers of its own: it uses Windows and your graphics driver. What this PC supports:",
                };
                middle.Controls.Add(list);
                middle.Controls.Add(heading);
                if (Checks.Blocked(checks))
                {
                    primary.Enabled = false;
                    heading.ForeColor = Warn;
                    heading.Text = "Light Feather cannot be installed on this PC: see the line marked ✕.";
                }
            }

            Controls.Add(middle);
            Controls.Add(lower);
            Controls.Add(bottom);
            Controls.Add(header);
            AcceptButton = primary;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark = 1;
            try { Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4); } catch { }   // dark title bar
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (working) e.Cancel = true;   // a half-done install or uninstall would help no one
            base.OnFormClosing(e);
        }

        Button MakeButton(string text, bool main)
        {
            var b = new Button
            {
                Text = text, FlatStyle = FlatStyle.Flat, Font = main ? BodyBold : Body,
                BackColor = main ? Accent : Surface2, ForeColor = main ? Bg : Ink,
                Size = new Size(S(110), S(34)), Margin = new Padding(S(10), 0, 0, 0), Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false,
            };
            b.FlatAppearance.BorderColor = main ? Accent : Border;
            b.FlatAppearance.MouseOverBackColor = main ? Color.FromArgb(94, 228, 178) : Border;
            b.FlatAppearance.MouseDownBackColor = main ? Accent : Surface;
            return b;
        }

        CheckBox MakeCheck(string text, bool on)
        {
            var box = new CheckBox
            {
                Text = text, Checked = on, AutoSize = true, ForeColor = Ink, BackColor = Bg, FlatStyle = FlatStyle.Flat,
                Font = Body, Margin = new Padding(0, S(3), 0, S(3)), Cursor = Cursors.Hand,
            };
            box.FlatAppearance.BorderColor = Border;
            box.FlatAppearance.CheckedBackColor = Surface2;
            return box;
        }

        void ShowLicense()
        {
            string text;
            try
            {
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload\\LICENSE.md"))
                using (var reader = new StreamReader(stream)) text = reader.ReadToEnd();
            }
            catch (Exception ex) { text = "The license could not be read: " + ex.Message; }
            using (var dialog = new Form
            {
                Text = "Light Feather license", ClientSize = new Size(S(640), S(520)), StartPosition = FormStartPosition.CenterParent,
                BackColor = Bg, ForeColor = Ink, ShowInTaskbar = false, MinimizeBox = false,
            })
            {
                var box = new TextBox
                {
                    Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
                    BackColor = Surface, ForeColor = Ink, Font = Body, Text = text.Replace("\r\n", "\n").Replace("\n", "\r\n"),
                };
                dialog.Controls.Add(box);
                dialog.Padding = new Padding(S(12));
                dialog.ShowDialog(this);
            }
        }

        // ------------------------------------------------------------ work

        void Start()
        {
            if (finished)
            {
                Close();
                return;
            }
            if (uninstall) options.Purge = purge.Checked;
            else
            {
                options.AutoStart = autoStart.Checked;
                options.Desktop = desktop.Checked;
                options.Run = open.Checked;
            }
            foreach (var box in new[] { autoStart, desktop, open, purge }) if (box != null) box.Enabled = false;
            primary.Enabled = false;
            secondary.Enabled = false;
            working = true;

            middle.Controls.Clear();
            logBox = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
                BackColor = Surface, ForeColor = Ink, Font = Mono, WordWrap = true,
            };
            middle.Controls.Add(logBox);

            Action<string> log = line =>
            {
                Program.Log(line);
                try { BeginInvoke((Action)(() => logBox.AppendText(line + "\r\n"))); }
                catch (InvalidOperationException) { }
            };
            Func<string, bool, bool> ask = (question, quietAnswer) => (bool)Invoke((Func<bool>)(() =>
                MessageBox.Show(this, question, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes));

            var worker = new Thread(() =>
            {
                bool ok;
                try { ok = uninstall ? Installer.Uninstall(options, log, ask) : Installer.Install(options, log, ask); }
                catch (Exception ex)
                {
                    log("! " + ex.Message);
                    ok = false;
                }
                if (ok && !uninstall && options.Run) Installer.Open(log);
                try { BeginInvoke((Action)(() => Done(ok))); }
                catch (InvalidOperationException) { }
            }) { IsBackground = true, Name = "Setup" };
            worker.SetApartmentState(ApartmentState.STA);   // shortcuts go through the shell's COM objects
            worker.Start();
        }

        void Done(bool ok)
        {
            working = false;
            finished = true;
            primary.Text = "Close";
            primary.Enabled = true;
            secondary.Visible = false;
            if (!ok) logBox.AppendText("\r\n" + (uninstall ? "Uninstall" : "Setup") + " did not finish: see the lines above. The setup log is in "
                + Path.Combine(Path.GetTempPath(), "LightFeather-Setup.log") + ".\r\n");
            primary.Focus();
        }

        // ------------------------------------------------------------ the list of what this PC supports

        sealed class CheckList : Panel
        {
            readonly List<Check> checks;
            readonly float scale;
            const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.Left | TextFormatFlags.Top;

            public CheckList(List<Check> checks, float scale)
            {
                this.checks = checks;
                this.scale = scale;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                BackColor = Surface;
                AutoScroll = true;
                Scroll += (s, e) => Invalidate();
                MouseWheel += (s, e) => Invalidate();
            }

            int S(int value) { return (int)Math.Round(value * scale); }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                try { Native.SetWindowTheme(Handle, "DarkMode_Explorer", null); } catch { }   // dark scroll bar
            }

            protected override void OnResize(EventArgs e)
            {
                base.OnResize(e);
                // Room for a scroll bar, so the text does not move when one appears.
                AutoScrollMinSize = new Size(0, Rows(null, ClientSize.Width));
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.Clear(Surface);
                e.Graphics.TranslateTransform(0, AutoScrollPosition.Y);
                Rows(e.Graphics, ClientSize.Width);
            }

            /// <summary>Draws the rows when given a surface; returns their height either way.</summary>
            int Rows(Graphics g, int clientWidth)
            {
                int y = S(10), markSize = S(18), left = S(14), textLeft = left + markSize + S(12);
                int width = Math.Max(S(100), clientWidth - textLeft - S(14) - SystemInformation.VerticalScrollBarWidth);
                foreach (var c in checks)
                {
                    int nameHeight = TextRenderer.MeasureText(c.Name, BodyBold, new Size(width, 0), Flags).Height;
                    int detailHeight = TextRenderer.MeasureText(c.Detail, Small, new Size(width, 0), Flags).Height;
                    if (g != null)
                    {
                        Color color = c.State == Support.Yes ? Accent : c.State == Support.Partly ? Warn : c.State == Support.NotNeeded ? Muted : Bad;
                        var circle = new Rectangle(left, y + S(1), markSize, markSize);
                        using (var brush = new SolidBrush(Color.FromArgb(48, color))) g.FillEllipse(brush, circle);
                        TextRenderer.DrawText(g, c.Mark, BodyBold, circle, color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                        TextRenderer.DrawText(g, c.Name, BodyBold, new Rectangle(textLeft, y, width, nameHeight), Ink, Flags);
                        TextRenderer.DrawText(g, c.Detail, Small, new Rectangle(textLeft, y + nameHeight, width, detailHeight), Muted, Flags);
                    }
                    y += nameHeight + detailHeight + S(8);
                }
                return y + S(2);
            }
        }
    }
}
