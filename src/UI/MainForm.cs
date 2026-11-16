using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LightFeather
{
    internal sealed class MainForm : Form
    {
        public static readonly uint ShowMessage = Native.RegisterWindowMessage("LightFeather.Show");
        const int HotkeyId = 0x4C46;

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
        ToolStripItem trayToggle;
        Guard guard;

        List<Proc> scan = new List<Proc>();
        List<ServiceTweak.Item> svc = new List<ServiceTweak.Item>();
        Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Snapshot active;
        bool filling, busy, entering, loaded, refreshing, quitting, headless;
        DateTime lastRefresh = DateTime.MinValue;

        public MainForm(Config cfg)
        {
            this.cfg = cfg;
            scale = DeviceDpi / 96f;
            active = GamingMode.Current();

            Text = "Light Feather";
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
            var gaming = Pill("GAMING MODE", true);
            ai.Location = new Point(panel.Width - S(20) - ai.Width, S(20));
            gaming.Location = new Point(ai.Left - S(8) - gaming.Width, S(20));
            ai.Anchor = gaming.Anchor = AnchorStyles.Top | AnchorStyles.Right;

            hero = new HeroButton { Location = new Point(S(20), S(62)), Size = new Size(S(270), S(52)) };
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
            var page = new Panel { BackColor = Theme.Bg, AutoScroll = true };
            Theme.Dark(page);
            var rows = new[]
            {
                Row("Close background apps", "End every app that is not Windows itself, gaming-related, or ticked on the Apps tab.",
                    () => P.CloseApps, v => P.CloseApps = v),
                Row("Stop background services", "Pause indexing, telemetry, updates, printing and other services listed on the Services tab.",
                    () => P.StopServices, v => P.StopServices = v),
                Row("Block anything new from starting", "While gaming mode is on, end apps that start by themselves and re-stop paused services. Apps you open are left alone.",
                    () => P.BlockNew, v => P.BlockNew = v),
                Row("Highest-performance power plan", "Switch to Ultimate Performance (or High performance) while gaming.",
                    () => P.HighPerformancePower, v => P.HighPerformancePower = v),
                Row("Remove the desktop wallpaper", "Show a plain background instead of the picture or slideshow.",
                    () => P.HideWallpaper, v => P.HideWallpaper = v),
                Row("Turn off animations and transparency", "Windows opens, closes and draws its own interface without effects.",
                    () => P.DisableEffects, v => P.DisableEffects = v),
                Row("Windows Game Mode on, background recording off", "Let Windows prioritise the game and stop Game DVR capturing in the background.",
                    () => P.GameTweaks, v => P.GameTweaks = v),
                Row("Free up memory", "Page out idle memory held by the processes that stay running.",
                    () => P.FreeMemory, v => P.FreeMemory = v),
                Row("Close the Windows shell (extreme)", "Also close the taskbar, Start menu and desktop. Ctrl+Alt+F11 shows Light Feather again.",
                    () => P.CloseShell, v => P.CloseShell = v),
                Row("Force-close apps that do not exit", "Apps asking to save are normally left open. Turn on to end them anyway; unsaved work is lost.",
                    () => P.ForceClose, v => P.ForceClose = v),
                Row("Reopen closed apps on exit", "Start the apps that gaming mode closed when you leave it.",
                    () => P.ReopenOnExit, v => P.ReopenOnExit = v),
                Row("Ask before entering", "Show what will be closed and wait for your OK.",
                    () => P.ConfirmEnter, v => P.ConfirmEnter = v),
                Row("Show in Windows Search", "Keep a Start menu shortcut, so typing \"Light Feather\" in Windows Search opens the app.",
                    () => cfg.StartMenuShortcut, v => { cfg.StartMenuShortcut = v; StartMenu.Sync(v); }),
            };
            for (int i = rows.Length - 1; i >= 0; i--) page.Controls.Add(rows[i]);
            return page;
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
            SyncGuard();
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

        void Toggle()
        {
            if (busy) return;
            entering = active == null;

            if (entering && P.ConfirmEnter)
            {
                int appCount, processCount, serviceCount;
                long memory;
                Counts(out appCount, out processCount, out memory, out serviceCount);
                var lines = new List<string>();
                if (P.CloseApps) lines.Add("•  Close " + appCount + " background apps (" + processCount + " processes, about " + Format.Bytes(memory) + ")");
                if (P.StopServices) lines.Add("•  Stop " + serviceCount + " background services");
                if (P.HighPerformancePower || P.HideWallpaper || P.DisableEffects) lines.Add("•  Switch Windows to its fastest settings");
                if (P.CloseShell) lines.Add("•  Close the taskbar, Start menu and desktop");
                string message = "Gaming mode will:\n\n" + string.Join("\n", lines)
                    + "\n\nSave your work first. " + (P.ForceClose ? "Apps are closed even if they ask to save." : "Apps that ask to save stay open.")
                    + "\nEverything is put back when you exit gaming mode.";
                if (MessageBox.Show(this, message, "Enter gaming mode", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
                    return;
            }

            busy = true;
            UpdateState();
            ShowPage(3);
            var profile = P;
            bool enter = entering;
            var watcher = guard;   // must have fully stopped before exit reopens apps
            guard = null;
            Task.Run(() =>
            {
                if (watcher != null) watcher.Stop();
                if (enter) GamingMode.Enter(profile, Log.Write);
                else GamingMode.Exit(profile, Log.Write);
            }).ContinueWith(task =>
            {
                if (task.Exception != null) Log.Write("Error: " + Format.Error(task.Exception));
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        busy = false;
                        active = GamingMode.Current();
                        SyncGuard();
                        UpdateState();
                        RefreshLists(true);
                    }));
                }
                catch (InvalidOperationException) { }
            });
        }

        /// <summary>Starts, stops or re-briefs the background blocker to match the current state and settings.</summary>
        void SyncGuard()
        {
            bool wanted = active != null && !busy && !headless && P.BlockNew && (P.CloseApps || P.StopServices);
            if (wanted && guard == null)
            {
                var snapshot = active;
                guard = new Guard(P, snapshot, Log.Write,
                    () => { lock (snapshot) snapshot.Save(); },
                    () => { try { BeginInvoke((Action)UpdateState); } catch (InvalidOperationException) { } });
                guard.Start();
                Log.Write("Blocking new background apps while gaming mode is on.");
            }
            else if (!wanted && guard != null)
            {
                var watcher = guard;
                guard = null;
                Task.Run(() => watcher.Stop());
            }
            else if (guard != null)
            {
                guard.Update(P);
            }

            // Light Feather itself must never compete with the game.
            try
            {
                using (var self = Process.GetCurrentProcess())
                    self.PriorityClass = active != null ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;
            }
            catch { }
        }

        void UpdateState()
        {
            hero.Active = active != null;
            hero.Busy = busy;
            hero.Invalidate();

            string text;
            if (busy)
            {
                text = entering ? "Entering gaming mode…\nClosing background apps and services." : "Restoring Windows…";
            }
            else if (active != null)
            {
                DateTime since;
                DateTime.TryParse(active.EnteredUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out since);
                long freed = Math.Max(0, active.AvailAfter - active.AvailBefore);
                text = "Gaming mode is ON since " + since.ToLocalTime().ToString("HH:mm") + ".\n"
                    + active.ClosedCount + " processes closed · " + active.StoppedServices.Count + " services stopped · "
                    + Format.Bytes(freed) + " memory freed"
                    + (active.LeftOpen > 0 ? " · " + active.LeftOpen + " apps left open" : "")
                    + (active.Blocked > 0 ? " · " + active.Blocked + " background starts blocked" : "");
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
                text = "Ready.\n"
                    + (P.CloseApps ? appCount + " apps (" + processCount + " processes, about " + Format.Bytes(memory) + ") will close" : "Apps stay open")
                    + " · " + (P.StopServices ? serviceCount + " services will stop" : "services keep running");
            }
            status.Text = text;

            if (tray != null)
            {
                tray.Text = active != null ? "Light Feather — gaming mode ON" : "Light Feather";
                trayToggle.Text = active != null ? "Exit gaming mode" : "Enter gaming mode";
            }
        }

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
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (headless) return;

            var menu = new ContextMenuStrip();
            menu.Items.Add("Show Light Feather", null, (s, a) => ShowMe());
            trayToggle = menu.Items.Add("Enter gaming mode", null, (s, a) => { ShowMe(); Toggle(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit", null, (s, a) => { quitting = true; Close(); });
            tray = new NotifyIcon { Icon = Icon, Text = "Light Feather", ContextMenuStrip = menu, Visible = true };
            tray.DoubleClick += (s, a) => ShowMe();
            SyncGuard();   // gaming mode may already be on from an earlier run
            UpdateState();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (!headless) RefreshLists(true);
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (!headless) RefreshLists(false);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // While gaming mode is on, closing the window only tucks it away so it costs nothing.
            if (!quitting && !headless && active != null && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                if (ShellTweak.Running) Hide(); else WindowState = FormWindowState.Minimized;
                MemoryTweak.TrimSelf();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (guard != null)
            {
                guard.Stop();
                guard = null;
                Log.Write("Light Feather closed: gaming mode stays on, but new background apps are no longer blocked.");
            }
            Log.Line -= OnLogLine;
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            if (IsHandleCreated) Native.UnregisterHotKey(Handle, HotkeyId);
            base.OnFormClosed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == (int)ShowMessage || (m.Msg == Native.WM_HOTKEY && m.WParam.ToInt32() == HotkeyId))
            {
                ShowMe();
                return;
            }
            base.WndProc(ref m);
        }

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
