using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LightFeather
{
    internal sealed class MainForm : Form
    {
        public static readonly uint ShowMessage = Native.RegisterWindowMessage("LightFeather.Show");
        /// <summary>A shortcut's --enter or --exit, handed to the running window; WParam 1 = --settings-only.</summary>
        public static readonly uint EnterMessage = Native.RegisterWindowMessage("LightFeather.Enter");
        public static readonly uint ExitMessage = Native.RegisterWindowMessage("LightFeather.Exit");
        /// <summary>The uninstaller or the setup closes the window, as the tray's Quit does: a boost that is on stays recorded.</summary>
        public static readonly uint QuitMessage = Native.RegisterWindowMessage("LightFeather.Quit");
        /// <summary>The window's title, by which a second Light Feather finds it.</summary>
        internal const string WindowTitle = "Light Feather";
        const int HotkeyId = 0x4C46;
        /// <summary>
        /// How long the window waits for the boost to end when the session ends. The window then closes, and closing
        /// still waits for the controller's last work (see <see cref="BoostController.Dispose"/>).
        /// </summary>
        const int SessionEndWaitMs = 20000;
        const int WM_QUERYENDSESSION = 0x11, WM_ENDSESSION = 0x16;
        /// <summary>Set in the session messages' lParam when an installer closes the app (Restart Manager): the session goes on.</summary>
        const long ENDSESSION_CLOSEAPP = 0x1;
        /// <summary>Set in the session messages' lParam when only this account signs out: Windows keeps running.</summary>
        const long ENDSESSION_LOGOFF = 0x80000000;
        /// <summary>A shutdown block reason is up, from Windows' question until the session ends or the shutdown is cancelled.</summary>
        bool blockingShutdown;

        /// <summary>One line of the Apps list.</summary>
        sealed class AppRow
        {
            public int Kind;   // 0 running app, 1 kept app that is not running, 2 kept folder
            public string Key, Display, Status, Location;
            public long Memory;
            public int Count, Closing;
            public bool Checked;
        }

        sealed class Data
        {
            public List<Proc> Scan;
            public List<ServiceTweak.Item> Services;
            public Dictionary<string, string> Names;
        }

        readonly Config cfg;
        readonly float scale;
        Profile P { get { return cfg.Gaming; } }

        HeroButton hero;
        Label status, appsSummary;
        ListView apps, services;
        TextBox logBox;
        Panel navLine;
        readonly List<Control> pages = new List<Control>();
        readonly List<Button> navButtons = new List<Button>();
        NotifyIcon tray;
        ToolStripItem trayToggle, trayBoost;
        BoostController boost;

        List<Proc> scan = new List<Proc>();
        List<ServiceTweak.Item> svc = new List<ServiceTweak.Item>();
        Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>The boost's record when the window opened; the controller's afterwards.</summary>
        readonly Snapshot initial;
        Snapshot active { get { return boost != null ? boost.Active : initial; } }
        bool busy { get { return boost != null && boost.Busy; } }
        bool entering { get { return boost != null && boost.Entering; } }
        bool armed { get { return boost != null && boost.Armed; } }
        bool filling, loaded, refreshing, quitting, headless;
        /// <summary>Start with Windows is on (the scheduled task exists), as read when the Options page was built.</summary>
        bool autoStart;
        bool startInTray;

        /// <summary>Started at sign-in (--tray): the window stays hidden until the tray icon or a second start shows it.</summary>
        public bool StartInTray
        {
            get { return startInTray; }
            set
            {
                startInTray = value;
                if (value) WindowState = FormWindowState.Minimized;
            }
        }
        DateTime lastRefresh = DateTime.MinValue;

        public MainForm(Config cfg)
        {
            this.cfg = cfg;
            scale = DeviceDpi / 96f;
            initial = GamingMode.Current();

            Text = WindowTitle;
            AutoScaleMode = AutoScaleMode.None;
            Font = Theme.Body;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            ClientSize = new Size(S(980), S(680));
            MinimumSize = new Size(S(800), S(560));
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(20), S(6), S(20), S(18)), BackColor = Theme.Bg };
            pages.Add(BuildAppsPage());
            pages.Add(BuildServicesPage());
            pages.Add(BuildOptionsPage());
            pages.Add(BuildLogPage());
            foreach (var page in pages)
            {
                page.Dock = DockStyle.Fill;
                page.Visible = false;
                content.Controls.Add(page);
            }

            // Docking runs from the last control added to the first: header, then tabs, then content.
            Controls.Add(content);
            Controls.Add(BuildNav());
            Controls.Add(BuildHeader());

            Log.Line += OnLogLine;
            ShowPage(0);
            UpdateState();
        }

        int S(int value) { return (int)Math.Round(value * scale); }

        // ------------------------------------------------------------ layout

        Control BuildHeader()
        {
            var panel = new Panel { Dock = DockStyle.Top, Size = new Size(ClientSize.Width, S(130)), BackColor = Theme.Bg };

            var title = new Label
            {
                Text = "Light Feather", Font = Theme.Title, ForeColor = Theme.Text,
                AutoSize = true, Location = new Point(S(16), S(14)),
            };

            var ai = Pill("AI MODE · SOON", false);
            var gaming = Pill("SMART BOOST", true);
            ai.Location = new Point(panel.Width - S(20) - ai.Width, S(20));
            gaming.Location = new Point(ai.Left - S(8) - gaming.Width, S(20));
            ai.Anchor = gaming.Anchor = AnchorStyles.Top | AnchorStyles.Right;

            hero = new HeroButton
            {
                Location = new Point(S(20), S(62)), Size = new Size(S(270), S(52)),
                OnLabel = "SMART BOOST ON", OffLabel = "TURN ON SMART BOOST",
            };
            hero.Click += (s, e) => Toggle();

            status = new Label
            {
                Location = new Point(S(310), S(62)), Size = new Size(panel.Width - S(330), S(52)),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
            };

            panel.Controls.AddRange(new Control[] { title, gaming, ai, hero, status });
            return panel;
        }

        Label Pill(string text, bool selected)
        {
            var size = TextRenderer.MeasureText(text, Theme.Small);
            return new Label
            {
                Text = text, Font = Theme.Small, AutoSize = false, Size = new Size(size.Width + S(18), S(24)),
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = selected ? Theme.Surface2 : Theme.Bg,
                ForeColor = selected ? Theme.Accent : Theme.Muted,
            };
        }

        Control BuildNav()
        {
            var panel = new Panel { Dock = DockStyle.Top, Height = S(38), BackColor = Theme.Bg };
            string[] titles = { "Apps", "Services", "Options", "Activity" };
            int x = S(20);
            for (int i = 0; i < titles.Length; i++)
            {
                int index = i;
                var button = new Button
                {
                    Text = titles[i], FlatStyle = FlatStyle.Flat, Font = Theme.BodyBold,
                    BackColor = Theme.Bg, ForeColor = Theme.Muted, UseVisualStyleBackColor = false,
                    Location = new Point(x, 0), Size = new Size(S(96), S(34)), TabStop = false, Cursor = Cursors.Hand,
                };
                button.FlatAppearance.BorderSize = 0;
                button.FlatAppearance.MouseOverBackColor = Theme.Surface;
                button.FlatAppearance.MouseDownBackColor = Theme.Surface2;
                button.Click += (s, e) => ShowPage(index);
                navButtons.Add(button);
                panel.Controls.Add(button);
                x += button.Width + S(4);
            }
            navLine = new Panel { BackColor = Theme.Accent, Location = new Point(S(20), S(34)), Size = new Size(S(96), S(2)) };
            panel.Controls.Add(navLine);
            panel.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Theme.Surface2 });
            return panel;
        }

        Control BuildAppsPage()
        {
            var page = new Panel { BackColor = Theme.Bg };
            var bar = new Panel { Dock = DockStyle.Top, Height = S(46), BackColor = Theme.Bg };
            appsSummary = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Right, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false, BackColor = Theme.Bg,
            };
            var refresh = Theme.Button("Refresh", scale);
            refresh.Click += (s, e) => RefreshLists(true);
            var keepApp = Theme.Button("Keep an app…", scale);
            keepApp.Click += (s, e) => KeepApp();
            var keepFolder = Theme.Button("Keep a folder…", scale);
            keepFolder.Click += (s, e) => KeepFolder();
            buttons.Controls.AddRange(new Control[] { refresh, keepApp, keepFolder });
            bar.Controls.Add(appsSummary);
            bar.Controls.Add(buttons);

            apps = Theme.List(scale, "App", 290, "In gaming mode", 190, "Memory", -80, "Location", 300);
            apps.ItemChecked += AppChecked;
            page.Controls.Add(apps);
            page.Controls.Add(bar);
            return page;
        }

        Control BuildServicesPage()
        {
            var page = new Panel { BackColor = Theme.Bg };
            var hint = new Label
            {
                Dock = DockStyle.Top, Height = S(46), ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
                Text = "Ticked services keep running. Unticked ones stop in gaming mode and start again when you exit.",
            };
            services = Theme.List(scale, "Service", 320, "What it is", 270, "Now", 120);
            services.ItemChecked += ServiceChecked;
            page.Controls.Add(services);
            page.Controls.Add(hint);
            return page;
        }

        Control BuildOptionsPage()
        {
            autoStart = !headless && AutoStart.Allowed && AutoStart.IsOn();
            var page = new Panel { BackColor = Theme.Bg, AutoScroll = true };
            Theme.Dark(page);
            ChoiceRow strength = null, sharpen = null;
            var rows = new Control[]
            {
                Row("Close background apps", "Close apps the game does not need. Its launcher, anti-cheat, overlays, voice chat and anything playing audio stay. Apps ticked on the Apps tab stay too.",
                    () => P.CloseApps, v => P.CloseApps = v),
                Row("Hold back apps that stay open", "Apps that stay open run in efficiency mode on the last CPU core, with low memory and disk priority, so they cannot slow the game.",
                    () => P.LimitBackground, v => P.LimitBackground = v),
                Row("Raise the game and tune its launch settings", "Above-normal CPU priority (anti-cheat games: from the next launch), the fast GPU and windowed-game optimizations, until you turn this or Smart Boost off.",
                    () => P.BoostGame, v => { P.BoostGame = v; if (!v && boost != null) boost.RemoveLaunchSettings(false); }),
                Row("Crisp picture", "While the game is in front: sharper detail, richer colour and more contrast. Colour and contrast are made by the display hardware, so they cost no frames.",
                    () => P.CrispPicture, v => { P.CrispPicture = v; if (strength != null) strength.Invalidate(); if (sharpen != null) sharpen.Invalidate(); if (!v && boost != null) boost.RemoveFrameCaps(); }),
                strength = Choice("Crisp picture strength", "Medium is sharpening 50%, vibrance 70%, contrast +12%.",
                    new[] { "Light", "Medium", "Strong" }, () => Math.Max(0, Math.Min(2, P.CrispStrength - 1)), i => P.CrispStrength = i + 1, () => P.CrispPicture),
                sharpen = Choice("Sharpening", "AMD's CAS filter over a full-screen or borderless game. It runs only while it costs the game no frames: while the game runs at up to 1.5 times the screen's refresh rate and the graphics card has room. With NVIDIA graphics a faster game is held there from its next launch. Each frame shows one screen refresh later: turn it off for competitive shooters.",
                    new[] { "Off", "On" }, () => P.CrispSharpen ? 1 : 0, i => { P.CrispSharpen = i == 1; if (i == 0 && boost != null) boost.RemoveFrameCaps(); }, () => P.CrispPicture),
                Row("Network priority for online games", "Mark the game's traffic as real-time and cap uploads of apps held back. For downloads, turn on QoS in your router.",
                    () => P.NetworkPriority, v => P.NetworkPriority = v),
                LaptopMode.DellGSeries
                    ? Row("G-Mode during the boost", "Higher power limits and full fan speed, so the laptop keeps its clocks when it heats up. Your mode comes back afterwards.",
                        () => P.LaptopPerformance, v => P.LaptopPerformance = v)
                    : null,
                Row("Stop background services", "Pause indexing, telemetry, updates, printing and other services listed on the Services tab.",
                    () => P.StopServices, v => P.StopServices = v),
                Row("Block anything new from starting", "While gaming mode is on, end apps that start by themselves and re-stop paused services. Apps you open are left alone.",
                    () => P.BlockNew, v => P.BlockNew = v),
                Row("Best power settings for this PC", "Desktops: Ultimate Performance, or High performance. Laptops: Balanced at Best performance, which leaves more power for the graphics chip. CPUs with two core dies: Balanced, so Windows can keep the game on the faster core die.",
                    () => P.HighPerformancePower, v => P.HighPerformancePower = v),
                Row("Remove the desktop wallpaper", "Show a plain background instead of the picture or slideshow.",
                    () => P.HideWallpaper, v => P.HideWallpaper = v),
                Row("Turn off animations and transparency", "Windows opens, closes and draws its own interface without effects.",
                    () => P.DisableEffects, v => P.DisableEffects = v),
                Row("Windows Game Mode on, background recording off", "Let Windows prioritise the game and stop Game DVR capturing in the background.",
                    () => P.GameTweaks, v => P.GameTweaks = v),
                Row("Free up memory when it runs low", "When memory is tight, page out idle memory of the apps being held back. Needs \"Hold back apps that stay open\".",
                    () => P.FreeMemory, v => P.FreeMemory = v),
                Row("Close the Windows shell (extreme)", "Also close the taskbar, Start menu and desktop. Ctrl+Alt+F11 shows Light Feather again.",
                    () => P.CloseShell, v => P.CloseShell = v),
                Row("Force-close apps that do not exit", "Some apps agree to close but then keep a window open, such as a save prompt. Turn on to end them anyway; unsaved work is lost.",
                    () => P.ForceClose, v => P.ForceClose = v),
                Row("Reopen closed apps on exit", "Start the apps that gaming mode closed when you leave it.",
                    () => P.ReopenOnExit, v => P.ReopenOnExit = v),
                Row("Ask before turning on", "Show what Smart Boost does and wait for your OK.",
                    () => P.ConfirmEnter, v => P.ConfirmEnter = v),
                Row("Show in Windows Search", "Keep a Start menu shortcut, so typing \"Light Feather\" in Windows Search opens the app.",
                    () => cfg.StartMenuShortcut, v => { cfg.StartMenuShortcut = v; StartMenu.Sync(v); }),
                // Only for an installed copy: the task runs the exe with admin rights (see AutoStart).
                AutoStart.Allowed ? Row("Start with Windows", "Start in the tray when you sign in, so Smart Boost catches every game without opening Light Feather first.",
                    () => autoStart, v => { if (AutoStart.Set(v, Log.Write)) autoStart = v; }) : null,
            };
            for (int i = rows.Length - 1; i >= 0; i--) if (rows[i] != null) page.Controls.Add(rows[i]);
            return page;
        }

        ChoiceRow Choice(string title, string description, string[] choices, Func<int> get, Action<int> set, Func<bool> enabled)
        {
            return new ChoiceRow(title, description, choices, get, value =>
            {
                set(value);
                SaveSettings();
            }, enabled, scale);
        }

        ToggleRow Row(string title, string description, Func<bool> get, Action<bool> set)
        {
            return new ToggleRow(title, description, get, value =>
            {
                set(value);
                SaveSettings();
                UpdateState();
            }, scale);
        }

        Control BuildLogPage()
        {
            var page = new Panel { BackColor = Theme.Surface, Padding = new Padding(S(12)) };
            logBox = new TextBox
            {
                Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, Dock = DockStyle.Fill,
                BackColor = Theme.Surface, ForeColor = Theme.Text, Font = Theme.Mono,
                ScrollBars = ScrollBars.Vertical, WordWrap = true, TabStop = false,
            };
            Theme.Dark(logBox);
            try
            {
                if (File.Exists(Store.LogFile))
                {
                    var lines = File.ReadAllLines(Store.LogFile);
                    logBox.Text = string.Join("\r\n", lines.Skip(Math.Max(0, lines.Length - 200))) + "\r\n";
                }
            }
            catch { }
            page.Controls.Add(logBox);
            return page;
        }

        void ShowPage(int index)
        {
            for (int i = 0; i < pages.Count; i++)
            {
                pages[i].Visible = i == index;
                navButtons[i].ForeColor = i == index ? Theme.Text : Theme.Muted;
            }
            navLine.Left = navButtons[index].Left;
            navLine.Width = navButtons[index].Width;
            if (index == 3)
            {
                logBox.SelectionStart = logBox.TextLength;
                logBox.ScrollToCaret();
            }
        }

        // ------------------------------------------------------------ data

        void RefreshLists(bool force)
        {
            if (refreshing || busy) return;
            if (!force && (DateTime.UtcNow - lastRefresh).TotalSeconds < 3) return;
            refreshing = true;
            lastRefresh = DateTime.UtcNow;
            var rules = Rules.From(P);
            Task.Run(() => LoadData(rules)).ContinueWith(task =>
            {
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        refreshing = false;
                        if (task.Exception != null) Log.Write("Could not list apps: " + Format.Error(task.Exception));
                        else ApplyData(task.Result);
                    }));
                }
                catch (InvalidOperationException) { refreshing = false; } // window already closed
            });
        }

        static Data LoadData(Rules rules)
        {
            var data = new Data { Scan = ProcessScanner.Scan(), Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) };
            ProcessScanner.Classify(data.Scan, rules);
            data.Services = ServiceTweak.List(rules);
            foreach (var p in data.Scan)
            {
                if (p.Verdict == Verdict.Protected || data.Names.ContainsKey(p.Name)) continue;
                string friendly = null;
                try { friendly = FileVersionInfo.GetVersionInfo(p.Path).FileDescription; } catch { }
                data.Names[p.Name] = string.IsNullOrWhiteSpace(friendly) ? Path.GetFileNameWithoutExtension(p.Name) : friendly.Trim();
            }
            return data;
        }

        void ApplyData(Data data)
        {
            scan = data.Scan;
            svc = data.Services;
            names = data.Names;
            loaded = true;
            FillApps(true);
            FillServices();
            UpdateState();
        }

        /// <summary>Scroll bars appear only after the list has redrawn, so size the columns once that has happened.</summary>
        void FitLater(ListView list)
        {
            if (IsHandleCreated) BeginInvoke((Action)(() => Theme.FitColumns(list, scale)));
        }

        void Reclassify() { ProcessScanner.Classify(scan, Rules.From(P)); }

        List<AppRow> ComputeRows()
        {
            var rows = new List<AppRow>();
            var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in scan.Where(p => p.Verdict != Verdict.Protected).GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            {
                var list = group.OrderByDescending(p => p.WorkingSet).ToList();
                string display;
                if (!names.TryGetValue(group.Key, out display)) display = Path.GetFileNameWithoutExtension(group.Key);
                var row = new AppRow
                {
                    Kind = 0, Key = group.Key, Display = display, Location = list[0].Path,
                    Memory = list.Sum(p => p.WorkingSet), Count = list.Count,
                    Closing = list.Count(p => p.Verdict == Verdict.Close),
                };
                row.Checked = row.Closing == 0;
                row.Status = StatusOf(list, row);
                rows.Add(row);
                running.Add(group.Key);
            }
            rows = rows.OrderBy(r => r.Checked).ThenByDescending(r => r.Memory).ToList();

            foreach (var name in P.Keep)
                if (!running.Contains(name))
                    rows.Add(new AppRow { Kind = 1, Key = name, Display = name, Status = "Keep · not running now", Checked = true, Location = "" });
            foreach (var folder in P.KeepFolders)
                rows.Add(new AppRow { Kind = 2, Key = folder, Display = "Folder: " + folder, Status = "Keep everything inside", Checked = true, Location = folder });
            return rows;
        }

        static string StatusOf(List<Proc> list, AppRow row)
        {
            if (row.Closing == row.Count) return "Close";
            if (row.Closing > 0) return "Close " + row.Closing + " of " + row.Count;
            switch (list[0].Verdict)
            {
                case Verdict.KeepUser: return "Keep · your choice";
                case Verdict.KeepFolder: return "Keep · kept folder";
                case Verdict.KeepGaming: return "Keep · gaming or hardware";
                default: return "Keep · part of " + Path.GetFileNameWithoutExtension(list[0].KeptBy ?? "a kept app");
            }
        }

        static string RowId(AppRow row) { return row.Kind + "|" + row.Key.ToLowerInvariant(); }

        void PaintRow(ListViewItem item, AppRow row)
        {
            item.Tag = row;
            item.Text = row.Display + (row.Count > 1 ? "  ×" + row.Count : "");
            item.SubItems[1].Text = row.Status;
            item.SubItems[2].Text = row.Kind == 0 ? Format.Bytes(row.Memory) : "";
            item.SubItems[3].Text = row.Location;
            item.ToolTipText = row.Kind == 0 ? row.Key + "\n" + row.Location : row.Location;
            item.ForeColor = row.Checked ? Theme.Accent : row.Closing < row.Count ? Theme.Warn : Theme.Text;
            if (item.Checked != row.Checked) item.Checked = row.Checked;
        }

        void FillApps(bool rebuild)
        {
            var rows = ComputeRows();
            filling = true;
            apps.BeginUpdate();
            try
            {
                if (rebuild)
                {
                    int top = 0;
                    try { if (apps.TopItem != null) top = apps.TopItem.Index; } catch { }
                    apps.Items.Clear();
                    foreach (var row in rows)
                    {
                        var item = new ListViewItem(new[] { "", "", "", "" });
                        PaintRow(item, row);
                        apps.Items.Add(item);
                    }
                    try { if (top > 0 && top < apps.Items.Count) apps.TopItem = apps.Items[top]; } catch { }
                }
                else
                {
                    // Update in place so the row the user just clicked does not jump away.
                    var byId = new Dictionary<string, AppRow>();
                    foreach (var row in rows) byId[RowId(row)] = row;
                    for (int i = apps.Items.Count - 1; i >= 0; i--)
                    {
                        AppRow row;
                        if (byId.TryGetValue(RowId((AppRow)apps.Items[i].Tag), out row)) PaintRow(apps.Items[i], row);
                        else apps.Items.RemoveAt(i);
                    }
                }
            }
            finally
            {
                apps.EndUpdate();
                filling = false;
            }

            FitLater(apps);

            var running = rows.Where(r => r.Kind == 0).ToList();
            appsSummary.Text = !loaded ? "Checking what is running…"
                : running.Count(r => r.Closing > 0) + " apps will close, " + running.Count(r => r.Closing == 0)
                  + " stay. Tick an app to keep it running in gaming mode.";
        }

        void FillServices()
        {
            filling = true;
            services.BeginUpdate();
            try
            {
                services.Items.Clear();
                foreach (var s in svc)
                {
                    var item = new ListViewItem(new[] { s.Display, s.Note, s.Running ? "Running" : "Not running" })
                    {
                        Tag = s, ToolTipText = s.Name, ForeColor = s.WillStop ? Theme.Text : Theme.Accent,
                    };
                    item.Checked = !s.WillStop;
                    services.Items.Add(item);
                }
            }
            finally
            {
                services.EndUpdate();
                filling = false;
            }
            FitLater(services);
        }

        // ------------------------------------------------------------ user choices

        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        static void Add(List<string> list, string value) { if (!list.Any(v => Same(v, value))) list.Add(value); }
        static void Remove(List<string> list, string value) { list.RemoveAll(v => Same(v, value)); }

        void Revert(ListViewItem item, bool value)
        {
            filling = true;
            item.Checked = value;
            filling = false;
        }

        void SaveSettings()
        {
            cfg.Save();
            if (boost != null) boost.SettingsChanged();
        }

        void AppChecked(object sender, ItemCheckedEventArgs e)
        {
            // Windows replays check events with no item while a list is being created.
            if (filling || e.Item == null) return;
            var row = e.Item.Tag as AppRow;
            bool keep = e.Item.Checked;
            // Windows replays check events when the list is first shown; only a real change counts.
            if (row == null || keep == row.Checked) return;
            if (busy) { Revert(e.Item, row.Checked); return; }

            if (row.Kind == 2)
            {
                if (!keep) Remove(P.KeepFolders, row.Key);
            }
            else if (keep)
            {
                Add(P.Keep, row.Key);
                Remove(P.Close, row.Key);
            }
            else
            {
                Remove(P.Keep, row.Key);
                Reclassify();
                // Still kept by a built-in rule (game folder, hardware, part of a kept app)? Then close it anyway.
                if (scan.Any(p => p.IsKept && Same(p.Name, row.Key))) Add(P.Close, row.Key);
            }
            SaveSettings();
            Reclassify();
            FillApps(false);
            UpdateState();
        }

        void ServiceChecked(object sender, ItemCheckedEventArgs e)
        {
            if (filling || e.Item == null) return;
            var service = e.Item.Tag as ServiceTweak.Item;
            bool keep = e.Item.Checked;
            if (service == null || keep == !service.WillStop) return;
            if (busy) { Revert(e.Item, !service.WillStop); return; }

            if (service.Curated)
            {
                if (keep) Add(P.ServiceSkip, service.Key); else Remove(P.ServiceSkip, service.Key);
            }
            else
            {
                if (keep) Remove(P.ServiceStop, service.Key); else Add(P.ServiceStop, service.Key);
            }

            // Per-user copies of one service share a setting.
            foreach (ListViewItem item in services.Items)
            {
                var other = item == null ? null : item.Tag as ServiceTweak.Item;
                if (other == null || other.Curated != service.Curated || !Same(other.Key, service.Key)) continue;
                other.WillStop = !keep;
                item.ForeColor = keep ? Theme.Accent : Theme.Text;
                if (item.Checked != keep) Revert(item, keep);
            }
            SaveSettings();
            UpdateState();
        }

        void KeepApp()
        {
            using (var dialog = new OpenFileDialog { Title = "Choose an app to keep running", Filter = "Apps (*.exe)|*.exe" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string name = Path.GetFileName(dialog.FileName);
                Add(P.Keep, name);
                Remove(P.Close, name);
            }
            SaveSettings();
            Reclassify();
            FillApps(true);
            UpdateState();
        }

        void KeepFolder()
        {
            using (var dialog = new FolderBrowserDialog { Description = "Everything running from this folder stays open in gaming mode.", ShowNewFolderButton = false })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                Add(P.KeepFolders, dialog.SelectedPath.TrimEnd('\\'));
            }
            SaveSettings();
            Reclassify();
            FillApps(true);
            UpdateState();
        }

        // ------------------------------------------------------------ the mode itself

        void Counts(out int appCount, out int processCount, out long memory, out int serviceCount)
        {
            var closing = scan.Where(p => p.Verdict == Verdict.Close).ToList();
            appCount = closing.Select(p => p.Name.ToLowerInvariant()).Distinct().Count();
            processCount = closing.Count;
            memory = closing.Sum(p => p.WorkingSet);
            serviceCount = svc.Count(s => s.WillStop && s.Running);
        }

        /// <summary>The hero button: Smart Boost on (watch for games) or off (and end any boost).</summary>
        /// <param name="keepBoost">From the tray's "Turn on Smart Boost": a boost started by hand stays on, and Smart Boost
        /// turns on with it.</param>
        void Toggle(bool keepBoost = false)
        {
            if (busy || boost == null) return;
            if (armed || (active != null && !keepBoost))
            {
                // Games' launch settings stay between boosts; they go when Smart Boost is turned off, not when a
                // boost started by hand ends.
                bool smartBoostWasOn = armed || cfg.SmartBoost;
                cfg.SmartBoost = false;
                cfg.Save();
                boost.SetArmed(false);
                boost.Exit();
                if (smartBoostWasOn) boost.RemoveLaunchSettings(true);
                return;
            }

            if (P.ConfirmEnter)
            {
                int appCount, processCount, serviceCount;
                long memory;
                Counts(out appCount, out processCount, out memory, out serviceCount);
                var lines = new List<string> { "•  Keep what the game needs: its launcher, anti-cheat, overlays, voice chat and anything playing audio" };
                if (P.CloseApps) lines.Add("•  Close the other background apps (about " + appCount + " now, " + Format.Bytes(memory) + ")");
                if (P.LimitBackground) lines.Add("•  Hold back the apps that stay open");
                if (P.BoostGame) lines.Add("•  Give the game more CPU priority, and tune its launch settings (fast GPU, windowed-game optimizations)");
                if (P.CrispPicture) lines.Add("•  Crisp picture while the game is in front: " + (P.CrispSharpen ? "sharper detail, " : "") + "richer colour and more contrast");
                if (P.NetworkPriority) lines.Add("•  Mark the game's network traffic as real-time");
                if (P.LaptopPerformance && LaptopMode.DellGSeries) lines.Add("•  Turn on G-Mode: higher power limits, fans at full speed");
                if (P.StopServices) lines.Add("•  Stop " + serviceCount + " background services");
                if (P.HighPerformancePower || P.HideWallpaper || P.DisableEffects) lines.Add("•  Switch Windows to its fastest settings");
                if (P.CloseShell) lines.Add("•  Close the taskbar, Start menu and desktop");
                string after;
                // From the tray during a boost started by hand: that boost stays on, and a game that starts joins it.
                if (active != null)
                    after = "The boost that is on now stays on until you end it, and a game that starts before then joins it. After that, each game's boost is undone when the game closes"
                        + (P.BoostGame ? ", except its launch settings, which stay until you turn Smart Boost off." : ".");
                else after = P.BoostGame ? "When the game closes, all of this is undone except its launch settings, which stay until you turn Smart Boost off."
                        : "Everything is put back when the game closes.";
                string message = "Smart Boost watches for games. When one starts, it will:\n\n" + string.Join("\n", lines)
                    + "\n\n" + (P.ForceClose ? "Apps that keep a window open after agreeing to close, such as a save prompt, are ended with any unsaved work." : "Apps that ask to save stay open.")
                    + "\n" + after;
                if (MessageBox.Show(this, message, "Turn on Smart Boost", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK)
                    return;
            }

            cfg.SmartBoost = true;
            cfg.Save();
            boost.SetArmed(true);
            ShowPage(3);
        }

        /// <summary>Tray: boost now without waiting for a game, or end the boost that is on.</summary>
        void BoostNow()
        {
            if (busy || boost == null) return;
            if (active != null) boost.Exit();
            else boost.Enter();
            ShowPage(3);
        }

        /// <summary>Called by the controller from any thread.</summary>
        void OnBoostChanged()
        {
            if (!IsHandleCreated || IsDisposed) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    UpdateState();
                    if (!busy) RefreshLists(true);
                }));
            }
            catch (InvalidOperationException) { }
        }

        void UpdateState()
        {
            var snap = active;
            hero.Active = armed || snap != null;
            // A boost started by hand while Smart Boost is off: the button ends that boost.
            hero.OnLabel = armed || cfg.SmartBoost ? "SMART BOOST ON" : "BOOST ON";
            hero.Busy = busy;
            hero.Invalidate();

            string text;
            if (busy)
            {
                var game = boost.Game;
                text = entering
                    ? (game != null ? "Boosting " + game.Title + "…" : "Boosting…") + "\nClosing background apps and services."
                    : "Restoring Windows…";
            }
            else if (snap != null)
            {
                DateTime since;
                DateTime.TryParse(snap.EnteredUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out since);
                long freed = Math.Max(0, snap.AvailAfter - snap.AvailBefore);
                int held = snap.Treated.Count(t => !t.Game && t.Level != LimitLevel.Light);
                text = (snap.GameTitle != null ? "Boosting " + snap.GameTitle : "Boost is on") + " since " + since.ToLocalTime().ToString("HH:mm") + ".\n"
                    + snap.ClosedCount + " processes closed · " + held + " held back · " + snap.StoppedServices.Count + " services stopped · "
                    + Format.Bytes(freed) + " freed"
                    + (snap.Blocked > 0 ? " · " + snap.Blocked + " background starts blocked" : "")
                    + (snap.Kept.Count > 0 ? "\nKept for the game: " + string.Join(", ", snap.Kept.Take(4)) + (snap.Kept.Count > 4 ? "…" : "") : "");
            }
            else if (armed)
            {
                text = "Smart Boost is on. Waiting for a game.\nStart any game: Light Feather boosts it, and ends the boost when the game closes.";
            }
            else if (!loaded)
            {
                text = "Ready.\nChecking what is running…";
            }
            else
            {
                int appCount, processCount, serviceCount;
                long memory;
                Counts(out appCount, out processCount, out memory, out serviceCount);
                text = "Smart Boost is off.\nTurn it on and every game you start gets the PC to itself"
                    + (P.CloseApps ? " (about " + appCount + " background apps, " + Format.Bytes(memory) + ")" : "") + ".";
            }
            status.Text = text;

            if (tray != null)
            {
                tray.Text = snap != null ? "Light Feather — boosting" + (snap.GameTitle != null ? " " + Clip(snap.GameTitle, 30) : "")
                    : armed ? "Light Feather — Smart Boost on" : "Light Feather";
                trayToggle.Text = armed ? "Turn off Smart Boost" : "Turn on Smart Boost";
                trayBoost.Text = snap != null ? "End the boost now" : "Boost now, without waiting for a game";
            }
        }

        static string Clip(string text, int length) { return text.Length <= length ? text : text.Substring(0, length - 1) + "…"; }

        void OnLogLine(string line)
        {
            if (!IsHandleCreated || IsDisposed) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    logBox.AppendText(line + "\r\n");
                }));
            }
            catch (InvalidOperationException) { }
        }

        // ------------------------------------------------------------ window behaviour

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark = 1;
            Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);   // dark title bar
            if (!headless) Native.RegisterHotKey(Handle, HotkeyId, 0x1 | 0x2, 0x7A);   // Ctrl+Alt+F11
            // A start from the Start menu runs without admin rights at first: it may show this window (and nothing else).
            if (!headless) Native.ChangeWindowMessageFilterEx(Handle, ShowMessage, Native.MSGFLT_ALLOW, IntPtr.Zero);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (headless) return;

            var menu = new ContextMenuStrip();
            menu.Items.Add("Show Light Feather", null, (s, a) => ShowMe());
            trayToggle = menu.Items.Add("Turn on Smart Boost", null, (s, a) => { ShowMe(); Toggle(true); });
            trayBoost = menu.Items.Add("Boost now, without waiting for a game", null, (s, a) => { ShowMe(); BoostNow(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit", null, (s, a) => { quitting = true; Close(); });
            tray = new NotifyIcon { Icon = Icon, Text = "Light Feather", ContextMenuStrip = menu, Visible = true };
            tray.DoubleClick += (s, a) => ShowMe();

            boost = new BoostController(() => cfg, Log.Write, OnBoostChanged, false);
            boost.SettingsChanged();   // a boost may already be on from an earlier run: block new background apps again
            if (cfg.SmartBoost) boost.SetArmed(true);
            UpdateState();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (startInTray)
            {
                // Started at sign-in: only the tray icon shows. The lists fill when the window is first shown.
                Hide();
                return;
            }
            if (!headless) RefreshLists(true);
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (!headless) RefreshLists(false);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // While Smart Boost is on, closing the window only tucks it away so it costs nothing.
            if (!quitting && !headless && (active != null || armed) && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                if (ShellTweak.Running) Hide(); else WindowState = FormWindowState.Minimized;
                MemoryTweak.TrimSelf();
                return;
            }
            base.OnFormClosing(e);
        }

        /// <summary>
        /// Windows is signing out or shutting down for certain: nothing would end the boost until Light Feather runs
        /// again, so it ends now. Windows shows the reason set when it asked whether the session may end; it stays up
        /// while the window closes.
        /// </summary>
        /// <param name="signOut">Only this account is signing out: another Windows user's boost stays on.</param>
        void EndBoostForSessionEnd(bool signOut)
        {
            if (!boost.EndForSession(SessionEndWaitMs, signOut))
                Log.Write("The boost is still ending; if Windows ends the session first, its record stays, so it can still be undone.");
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (boost != null)
            {
                boost.Dispose();
                boost = null;
            }
            Log.Line -= OnLogLine;
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            if (IsHandleCreated) Native.UnregisterHotKey(Handle, HotkeyId);
            base.OnFormClosed(e);
        }

        protected override void WndProc(ref Message m)
        {
            // A second Light Feather waits for the answer to these: 1 means the request was taken.
            if (m.Msg == (int)ShowMessage || (m.Msg == Native.WM_HOTKEY && m.WParam.ToInt32() == HotkeyId))
            {
                ShowMe();
                m.Result = new IntPtr(1);
                return;
            }
            if (m.Msg == (int)QuitMessage)
            {
                quitting = true;
                BeginInvoke((Action)Close);
                m.Result = new IntPtr(1);
                return;
            }
            if (m.Msg == (int)EnterMessage || m.Msg == (int)ExitMessage)
            {
                bool queued = boost != null && (m.Msg == (int)ExitMessage ? boost.Exit() : boost.Enter(m.WParam != IntPtr.Zero));
                m.Result = new IntPtr(queued ? 1 : 0);
                return;
            }
            if (m.Msg == WM_QUERYENDSESSION || m.Msg == WM_ENDSESSION)
            {
                // Handled before the base class, which closes the window on WM_ENDSESSION and disposes the controller.
                long flags = m.LParam.ToInt64();
                bool sessionEnds = (flags & ENDSESSION_CLOSEAPP) == 0;
                bool signOut = (flags & ENDSESSION_LOGOFF) != 0;
                // Another Windows user's boost is not ended by this account signing out: their game may still be
                // running, and their own Light Feather ends it.
                bool boosted = boost != null && (busy || (active != null && !(signOut && GamingMode.OtherUser(active))));
                if (m.Msg == WM_QUERYENDSESSION)
                {
                    // The boost ends only once the session really ends: a cancelled shutdown keeps it, and the apps it closed.
                    if (sessionEnds && boosted && !blockingShutdown)
                        blockingShutdown = ShutdownBlockReasonCreate(Handle, "Putting back the settings Light Feather changed for gaming.");
                }
                else if (m.WParam != IntPtr.Zero)
                {
                    // The reason stays up while the window closes, which still waits for the boost's last steps.
                    if (sessionEnds && boosted) EndBoostForSessionEnd(signOut);
                }
                else if (blockingShutdown)
                {
                    // The shutdown was cancelled: the boost stays on.
                    ShutdownBlockReasonDestroy(Handle);
                    blockingShutdown = false;
                }
            }
            base.WndProc(ref m);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool ShutdownBlockReasonCreate(IntPtr hwnd, string reason);

        [DllImport("user32.dll")]
        static extern bool ShutdownBlockReasonDestroy(IntPtr hwnd);

        void ShowMe()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        /// <summary>Development aid: renders one page of the window to a PNG and closes.</summary>
        public void Screenshot(string file, string pageName)
        {
            headless = true;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-30000, -30000);
            ShowInTaskbar = false;
            Show();
            ApplyData(LoadData(Rules.From(P)));
            int index = Array.IndexOf(new[] { "apps", "services", "options", "activity" }, (pageName ?? "apps").ToLowerInvariant());
            ShowPage(Math.Max(index, 0));
            Application.DoEvents();
            using (var bitmap = new Bitmap(Width, Height))
            {
                DrawToBitmap(bitmap, new Rectangle(0, 0, Width, Height));
                bitmap.Save(file ?? "lightfeather.png", ImageFormat.Png);
            }
            Close();
        }
    }
}
