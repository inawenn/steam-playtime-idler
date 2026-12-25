using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace SteamIdle
{
    sealed class MainForm : Form
    {
        const int MaxGames = 32;   // Steam does not count more than 32 at once

        [DllImport("kernel32")]
        static extern uint SetThreadExecutionState(uint flags);
        const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 1;

        static readonly Color Back = Color.FromArgb(23, 29, 37), Panel = Color.FromArgb(32, 41, 53),
            Line = Color.FromArgb(48, 60, 76), Fore = Color.FromArgb(222, 228, 235), Dim = Color.FromArgb(143, 158, 175),
            Accent = Color.FromArgb(26, 110, 190), Good = Color.FromArgb(143, 209, 79), Bad = Color.FromArgb(240, 130, 110);

        readonly TextBox search = new TextBox();
        readonly CheckBox onlySelected = new CheckBox(), onlyInstalled = new CheckBox(), keepAwake = new CheckBox();
        readonly Button selectShown = new Button();
        readonly HashSet<uint> installed = new HashSet<uint>();
        DateTime playtimeStamp;
        readonly NumericUpDown hours = new NumericUpDown();
        readonly Button start = new Button(), stop = new Button(), reload = new Button();
        readonly DataGridView grid = new DataGridView();
        readonly Label status = new Label();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();

        readonly Dictionary<uint, IdleSession> sessions = new Dictionary<uint, IdleSession>();
        readonly HashSet<uint> selected = new HashSet<uint>();
        bool loading, trayHintShown;
        string notice = "";

        static string SettingsFile { get { return Path.Combine(Application.StartupPath, "settings.txt"); } }

        public MainForm()
        {
            Text = "Steam 掛時數";
            Font = new Font("Microsoft JhengHei UI", 10f);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            ClientSize = new Size(860, 620);
            MinimumSize = new Size(760, 420);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Back;
            ForeColor = Fore;
            Icon = MakeIcon();

            BuildGrid();
            FlowLayoutPanel top = Bar(DockStyle.Top), bottom = Bar(DockStyle.Bottom);

            top.Controls.Add(Caption("搜尋"));
            search.Width = 230;
            search.BackColor = Panel;
            search.ForeColor = Fore;
            search.BorderStyle = BorderStyle.FixedSingle;
            search.Margin = new Padding(3, 6, 14, 3);
            search.TextChanged += delegate { ApplyFilter(); };
            top.Controls.Add(search);
            Check(onlySelected, "只看已勾選");
            onlySelected.CheckedChanged += delegate { ApplyFilter(); };
            top.Controls.Add(onlySelected);
            Check(onlyInstalled, "只看已安裝");
            onlyInstalled.CheckedChanged += delegate { ApplyFilter(); };
            top.Controls.Add(onlyInstalled);
            Style(selectShown, "全選顯示中的", Panel);
            selectShown.Click += delegate { SelectShown(); };
            top.Controls.Add(selectShown);
            Style(reload, "重新整理", Panel);
            reload.Click += delegate { LoadLibrary(); };
            top.Controls.Add(reload);

            Style(start, "開始掛機", Accent);
            start.Click += delegate { StartSelected(); };
            Style(stop, "全部停止", Panel);
            stop.Click += delegate { StopAll(); };
            bottom.Controls.Add(start);
            bottom.Controls.Add(stop);
            bottom.Controls.Add(Caption("每款掛滿"));
            hours.Maximum = 9999;
            hours.DecimalPlaces = 1;
            hours.Width = 80;
            hours.BackColor = Panel;
            hours.ForeColor = Fore;
            hours.Margin = new Padding(3, 7, 3, 3);
            bottom.Controls.Add(hours);
            bottom.Controls.Add(Caption("小時後停止（0 = 不限）"));
            Check(keepAwake, "掛機時不讓電腦睡眠");
            keepAwake.Checked = true;
            bottom.Controls.Add(keepAwake);

            status.Dock = DockStyle.Bottom;
            status.Height = 30;
            status.Padding = new Padding(12, 0, 0, 0);
            status.TextAlign = ContentAlignment.MiddleLeft;
            status.ForeColor = Dim;
            status.AutoEllipsis = true;

            Controls.Add(grid);      // Fill must be added first
            Controls.Add(top);
            Controls.Add(bottom);
            Controls.Add(status);

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("開啟視窗", null, delegate { Restore(); });
            menu.Items.Add("全部停止", null, delegate { StopAll(); });
            menu.Items.Add("結束程式", null, delegate { Close(); });
            tray.Icon = Icon;
            tray.Text = Text;
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { Restore(); };
            tray.Visible = true;

            LoadSettings();
            timer.Interval = 1000;
            timer.Tick += delegate { Tick(); };
            timer.Start();
        }

        // ---------- layout helpers ----------

        static FlowLayoutPanel Bar(DockStyle dock)
        {
            FlowLayoutPanel p = new FlowLayoutPanel();
            p.Dock = dock;
            p.AutoSize = true;
            p.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            p.Padding = new Padding(9, 7, 9, 7);
            return p;
        }

        static Label Caption(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.ForeColor = Dim;
            l.Margin = new Padding(3, 10, 3, 3);
            return l;
        }

        static void Check(CheckBox c, string text)
        {
            c.Text = text;
            c.AutoSize = true;
            c.Margin = new Padding(8, 8, 10, 3);
        }

        static void Style(Button b, string text, Color back)
        {
            b.Text = text;
            b.AutoSize = true;
            b.Padding = new Padding(10, 2, 10, 2);
            b.BackColor = back;
            b.ForeColor = Color.White;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Line;
            b.Margin = new Padding(3, 3, 8, 3);
        }

        static Icon MakeIcon()
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                using (Pen hand = new Pen(Color.White, 3))
                using (Brush fill = new SolidBrush(Accent))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.FillEllipse(fill, 1, 1, 30, 30);
                    g.DrawLine(hand, 16, 16, 16, 7);
                    g.DrawLine(hand, 16, 16, 22, 20);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        void BuildGrid()
        {
            grid.Dock = DockStyle.Fill;
            grid.BackgroundColor = Back;
            grid.GridColor = Line;
            grid.BorderStyle = BorderStyle.None;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.RowHeadersVisible = false;
            grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows = false;
            grid.ReadOnly = true;     // the checkbox is toggled in code, on a click anywhere in the row
            grid.MultiSelect = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            grid.ColumnHeadersDefaultCellStyle.BackColor = grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Panel;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Dim;
            grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(4, 6, 4, 6);
            grid.DefaultCellStyle.BackColor = Back;
            grid.DefaultCellStyle.ForeColor = Fore;
            grid.DefaultCellStyle.SelectionBackColor = Panel;
            grid.DefaultCellStyle.SelectionForeColor = Fore;
            grid.DefaultCellStyle.Padding = new Padding(4, 0, 4, 0);
            typeof(DataGridView).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .SetValue(grid, true, null);

            DataGridViewCheckBoxColumn check = new DataGridViewCheckBoxColumn();
            check.Name = "check";
            check.HeaderText = "掛";
            check.FillWeight = 8;
            check.SortMode = DataGridViewColumnSortMode.Automatic;
            grid.Columns.Add(check);
            grid.Columns.Add("name", "遊戲");
            grid.Columns.Add("total", "總時數");
            grid.Columns.Add("session", "這次已掛");
            grid.Columns.Add("status", "狀態");
            grid.Columns["name"].FillWeight = 50;
            grid.Columns["total"].FillWeight = 19;
            grid.Columns["total"].ValueType = typeof(int);   // minutes; shown as text below, sorted as a number
            grid.CellFormatting += delegate(object s, DataGridViewCellFormattingEventArgs e)
            {
                if (e.RowIndex < 0 || grid.Columns[e.ColumnIndex].Name != "total" || !(e.Value is int)) return;
                int m = (int)e.Value;
                e.Value = m < 0 ? "未玩過" : m < 60 ? m + " 分鐘" : (m / 60.0).ToString("0.0") + " 小時";
                if (m < 0) e.CellStyle.ForeColor = e.CellStyle.SelectionForeColor = Dim;
                e.FormattingApplied = true;
            };
            grid.Columns["session"].FillWeight = 15;
            grid.Columns["status"].FillWeight = 24;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.CellClick += delegate(object s, DataGridViewCellEventArgs e) { if (e.RowIndex >= 0) Toggle(grid.Rows[e.RowIndex]); };
            grid.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Space && grid.CurrentRow != null) { Toggle(grid.CurrentRow); e.Handled = true; }
            };
        }

        // ---------- library ----------

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            LoadLibrary();
        }

        void LoadLibrary()
        {
            if (loading) return;
            loading = true;
            reload.Enabled = false;
            notice = "正在讀取收藏庫…";
            UpdateStatus();
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<GameInfo> games = null;
                string error = null;
                try { games = FetchGames(); }
                catch (Exception ex) { error = ex.Message; }
                try { BeginInvoke((MethodInvoker)delegate { ShowGames(games, error); }); }
                catch (InvalidOperationException) { }   // window already closed
            });
        }

        static List<GameInfo> FetchGames()
        {
            HashSet<uint> owned = new HashSet<uint>();
            string last = "";
            using (Process p = Process.Start(IdleSession.WorkerStartInfo("--owned")))
            {
                string line;
                while ((line = p.StandardOutput.ReadLine()) != null)
                {
                    last = line;
                    uint id;
                    if (uint.TryParse(line, out id)) owned.Add(id);
                }
            }
            if (last != "OK") throw new Exception(last.StartsWith("ERR ") ? last.Substring(4) : "無法讀取收藏庫");

            Dictionary<uint, int> playtime = Library.ReadPlaytime();
            HashSet<uint> onDisk = Library.ReadInstalled();
            List<GameInfo> games = new List<GameInfo>();
            foreach (GameInfo g in Library.ReadAppInfo())
            {
                if (!owned.Contains(g.AppId) || !g.Type.Equals("game", StringComparison.OrdinalIgnoreCase)) continue;
                int minutes;
                if (playtime.TryGetValue(g.AppId, out minutes)) g.PlaytimeMinutes = minutes;
                g.Installed = onDisk.Contains(g.AppId);
                games.Add(g);
            }
            games.Sort(delegate(GameInfo a, GameInfo b) { return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); });
            return games;
        }

        void ShowGames(List<GameInfo> games, string error)
        {
            loading = false;
            reload.Enabled = true;
            if (error != null)
            {
                notice = "讀取失敗：" + error + "。處理好後按「重新整理」。";
                UpdateStatus();
                return;
            }
            DataGridViewColumn sortBy = grid.SortedColumn ?? grid.Columns["total"];
            bool descending = grid.SortedColumn == null || grid.SortOrder == SortOrder.Descending;
            grid.Rows.Clear();
            installed.Clear();
            HashSet<uint> listed = new HashSet<uint>();
            foreach (GameInfo g in games)
            {
                int i = grid.Rows.Add(selected.Contains(g.AppId), g.Name, g.PlaytimeMinutes, "", "");
                grid.Rows[i].Tag = g.AppId;
                grid.Rows[i].Height = grid.Font.Height + 14;
                listed.Add(g.AppId);
                if (g.Installed) installed.Add(g.AppId);
            }
            selected.IntersectWith(listed);   // settings may come from another account or computer
            grid.Sort(sortBy, descending ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending);
            notice = "共 " + games.Count + " 款遊戲，已安裝 " + installed.Count + " 款。勾選要掛的遊戲，再按「開始掛機」。";
            ApplyFilter();
            Tick();
        }

        void ApplyFilter()
        {
            string q = search.Text.Trim();
            grid.CurrentCell = null;   // the current row cannot be hidden
            foreach (DataGridViewRow row in grid.Rows)
                row.Visible = ((string)row.Cells["name"].Value).IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0
                    && (!onlySelected.Checked || selected.Contains((uint)row.Tag))
                    && (!onlyInstalled.Checked || installed.Contains((uint)row.Tag));
        }

        void SelectShown()
        {
            bool full = false;
            foreach (DataGridViewRow row in grid.Rows)
            {
                uint id = (uint)row.Tag;
                if (!row.Visible || selected.Contains(id)) continue;
                if (selected.Count >= MaxGames) { full = true; break; }
                selected.Add(id);
                row.Cells["check"].Value = true;
            }
            notice = "已勾選 " + selected.Count + " 款" + (full ? "，達到 Steam 同時計算的上限。" : "。");
            SaveSettings();
            Tick();
        }

        /// <summary>Pick up new totals as soon as Steam writes them, without a manual refresh.</summary>
        void RefreshPlaytime()
        {
            try
            {
                DateTime stamp = Library.PlaytimeStamp;
                if (stamp == playtimeStamp) return;
                Dictionary<uint, int> playtime = Library.ReadPlaytime();
                foreach (DataGridViewRow row in grid.Rows)
                {
                    int minutes;
                    if (playtime.TryGetValue((uint)row.Tag, out minutes) && minutes > (int)row.Cells["total"].Value)
                        row.Cells["total"].Value = minutes;
                }
                playtimeStamp = stamp;
            }
            catch (Exception) { }   // Steam is writing the file or not installed; try again next second
        }

        // ---------- idling ----------

        void Toggle(DataGridViewRow row)
        {
            uint id = (uint)row.Tag;
            if (selected.Remove(id))
            {
                IdleSession s;
                if (sessions.TryGetValue(id, out s)) s.Stop();
            }
            else if (selected.Count >= MaxGames)
            {
                MessageBox.Show(this, "Steam 最多同時計算 " + MaxGames + " 款遊戲的時數。", Text);
                return;
            }
            else selected.Add(id);
            row.Cells["check"].Value = selected.Contains(id);
            SaveSettings();
            Tick();
        }

        void StartSelected()
        {
            if (selected.Count == 0) { notice = "請先勾選至少一款遊戲。"; UpdateStatus(); return; }
            uint running = SteamEnv.RunningAppId;
            bool skipped = false;
            foreach (DataGridViewRow row in grid.Rows)
            {
                uint id = (uint)row.Tag;
                if (!selected.Contains(id)) continue;
                IdleSession s;
                if (sessions.TryGetValue(id, out s) && !s.Exited) continue;
                if (id == running && (s == null || !s.JustExited)) { skipped = true; continue; }   // really being played right now
                try { sessions[id] = new IdleSession(id); }
                catch (Exception ex) { notice = "無法啟動：" + ex.Message; UpdateStatus(); return; }
            }
            notice = skipped ? "有一款勾選的遊戲正在執行，已略過。" : "";
            SaveSettings();
            Tick();
        }

        void StopAll()
        {
            foreach (IdleSession s in sessions.Values) s.Stop();
            notice = "";
            Tick();
        }

        void Tick()
        {
            RefreshPlaytime();
            TimeSpan limit = TimeSpan.FromHours((double)hours.Value);
            foreach (IdleSession s in sessions.Values)
                if (limit > TimeSpan.Zero && s.Active && s.Elapsed >= limit) s.Stop();

            foreach (DataGridViewRow row in grid.Rows)
            {
                IdleSession s;
                if (!sessions.TryGetValue((uint)row.Tag, out s)) continue;
                TimeSpan t = s.Elapsed;
                string text = s.Status;
                row.Cells["session"].Value = string.Format("{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds);
                row.Cells["status"].Value = text;
                Color c = text == "掛機中" ? Good : text == "已停止" || text.EndsWith("…") ? Dim : Bad;
                row.Cells["status"].Style.ForeColor = row.Cells["status"].Style.SelectionForeColor = c;
            }
            UpdateStatus();
        }

        void UpdateStatus()
        {
            int active = 0;
            foreach (IdleSession s in sessions.Values) if (s.Active) active++;
            SetThreadExecutionState(active > 0 && keepAwake.Checked ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED : ES_CONTINUOUS);
            stop.ForeColor = active > 0 ? Color.White : Dim;
            string head = active > 0 ? "正在掛 " + active + " 款遊戲。" : "";
            status.Text = head + notice;
            tray.Text = active > 0 ? "Steam 掛時數：正在掛 " + active + " 款" : Text;
        }

        // ---------- window, tray, settings ----------

        void Restore()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState != FormWindowState.Minimized) return;
            Hide();
            if (trayHintShown) return;
            trayHintShown = true;
            tray.ShowBalloonTip(3000, Text, "已縮到系統匣，掛機會繼續。雙擊圖示可以開回視窗。", ToolTipIcon.Info);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SaveSettings();
            foreach (IdleSession s in sessions.Values) s.Stop();
            tray.Visible = false;
            base.OnFormClosing(e);
        }

        void LoadSettings()
        {
            if (!File.Exists(SettingsFile)) return;
            foreach (string line in File.ReadAllLines(SettingsFile))
            {
                string[] kv = line.Split(new char[] { '=' }, 2);
                if (kv.Length != 2) continue;
                decimal d;
                if (kv[0] == "hours" && decimal.TryParse(kv[1], out d) && d >= 0 && d <= hours.Maximum) hours.Value = d;
                if (kv[0] == "awake") keepAwake.Checked = kv[1] == "1";
                if (kv[0] == "games")
                    foreach (string s in kv[1].Split(','))
                    {
                        uint id;
                        if (uint.TryParse(s, out id)) selected.Add(id);
                    }
            }
        }

        void SaveSettings()
        {
            try
            {
                File.WriteAllLines(SettingsFile, new string[] {
                    "hours=" + hours.Value, "awake=" + (keepAwake.Checked ? "1" : "0"), "games=" + string.Join(",", selected) });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
