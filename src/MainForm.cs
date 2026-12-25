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

        readonly TextBox search = new TextBox();
        readonly SoftCheck onlySelected = new SoftCheck(true), onlyInstalled = new SoftCheck(true), keepAwake = new SoftCheck(false);
        readonly SoftButton selectShown = new SoftButton();
        readonly HashSet<uint> installed = new HashSet<uint>();
        DateTime playtimeStamp;
        readonly NumericUpDown hours = new NumericUpDown();
        readonly SoftButton start = new SoftButton(), stop = new SoftButton(), reload = new SoftButton();
        readonly DataGridView grid = new DataGridView();
        readonly Label headline = new Label(), status = new Label(), hint = new Label();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();

        readonly Dictionary<uint, IdleSession> sessions = new Dictionary<uint, IdleSession>();
        readonly HashSet<uint> selected = new HashSet<uint>();
        Dictionary<uint, Cover> covers = new Dictionary<uint, Cover>();
        int hoverRow = -1;
        bool loading, trayHintShown;
        string notice = "";

        static string SettingsFile { get { return Path.Combine(Application.StartupPath, "settings.txt"); } }

        public MainForm()
        {
            SuspendLayout();         // scale for the screen once, after everything has been added
            Text = "Steam 掛時數";
            Font = new Font("Microsoft JhengHei UI", 10f);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            ClientSize = new Size(920, 700);
            MinimumSize = new Size(780, 480);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Look.Night;
            ForeColor = Look.Text;
            Icon = AppIcon(SystemInformation.IconSize);

            BuildGrid();

            // what is happening now, and the two buttons that change it
            TableLayoutPanel head = new TableLayoutPanel();
            head.Dock = DockStyle.Top;
            head.AutoSize = true;
            head.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            head.Padding = new Padding(16, 14, 20, 6);
            head.ColumnCount = 3;
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            head.ColumnStyles.Add(new ColumnStyle());
            head.ColumnStyles.Add(new ColumnStyle());
            head.RowCount = 2;
            head.RowStyles.Add(new RowStyle());
            head.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            headline.Font = new Font(Font.FontFamily, 18f, FontStyle.Bold);
            headline.AutoSize = true;
            headline.Margin = new Padding(0);
            status.AutoSize = false;
            status.AutoEllipsis = true;
            status.Height = 24;
            status.Dock = DockStyle.Fill;
            status.Margin = new Padding(1, 2, 0, 0);
            status.ForeColor = Look.Mist;
            head.Controls.Add(headline, 0, 0);
            head.Controls.Add(status, 0, 1);
            Style(stop, "全部停止");
            stop.Click += delegate { StopAll(); };
            Style(start, "開始掛機");
            start.Primary = true;
            start.Font = new Font(Font, FontStyle.Bold);
            start.Click += delegate { StartSelected(); };
            stop.Padding = start.Padding = new Padding(16, 11, 16, 11);
            stop.Margin = new Padding(12, 0, 0, 0);
            start.Margin = new Padding(8, 0, 0, 0);
            stop.Anchor = start.Anchor = AnchorStyles.Right;
            head.Controls.Add(stop, 1, 0);
            head.Controls.Add(start, 2, 0);
            head.SetRowSpan(stop, 2);
            head.SetRowSpan(start, 2);

            // finding games
            FlowLayoutPanel find = Bar(DockStyle.Top);
            Field searchField = new Field(true);
            searchField.Size = new Size(260, 36);
            searchField.Margin = new Padding(0, 4, 12, 4);
            search.BorderStyle = BorderStyle.None;
            search.BackColor = Look.Dusk;
            search.ForeColor = Look.Text;
            search.Location = new Point(34, 9);
            search.Width = 216;
            search.TextChanged += delegate { hint.Visible = search.Text == ""; ApplyFilter(); };
            hint.Text = "搜尋遊戲";
            hint.AutoSize = true;
            hint.ForeColor = Look.Mist;
            hint.BackColor = Look.Dusk;
            hint.Location = new Point(33, 9);
            hint.Cursor = Cursors.IBeam;
            hint.Click += delegate { search.Focus(); };
            searchField.Controls.Add(hint);   // in front of the box
            searchField.Controls.Add(search);
            searchField.Click += delegate { search.Focus(); };
            find.Controls.Add(searchField);
            Check(onlySelected, "只看已勾選");
            onlySelected.CheckedChanged += delegate { ApplyFilter(); };
            find.Controls.Add(onlySelected);
            Check(onlyInstalled, "只看已安裝");
            onlyInstalled.CheckedChanged += delegate { ApplyFilter(); };
            find.Controls.Add(onlyInstalled);
            Style(selectShown, "全選顯示中的");
            selectShown.Click += delegate { SelectShown(); };
            selectShown.Margin = new Padding(12, 4, 8, 4);
            find.Controls.Add(selectShown);
            Style(reload, "重新整理");
            reload.Click += delegate { LoadLibrary(); };
            find.Controls.Add(reload);

            // settings
            FlowLayoutPanel options = Bar(DockStyle.Bottom);
            options.Controls.Add(Caption("每款掛滿"));
            options.Controls.Add(HoursField());
            options.Controls.Add(Caption("小時後停止（0 = 不限）"));
            Check(keepAwake, "掛機時不讓電腦睡眠");
            keepAwake.Margin = new Padding(24, 4, 0, 4);
            keepAwake.Checked = true;
            options.Controls.Add(keepAwake);

            Controls.Add(grid);      // Fill must be added first; of the docked bars, the last one is outermost
            Controls.Add(find);
            Controls.Add(head);
            Controls.Add(options);
            ResumeLayout(false);
            PerformAutoScale();
            PerformLayout();
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("開啟視窗", null, delegate { Restore(); });
            menu.Items.Add("全部停止", null, delegate { StopAll(); });
            menu.Items.Add("結束程式", null, delegate { Close(); });
            tray.Icon = AppIcon(SystemInformation.SmallIconSize);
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
            p.Padding = new Padding(20, 6, 20, 8);
            return p;
        }

        static Label Caption(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.ForeColor = Look.Mist;
            l.Margin = new Padding(0, 13, 6, 0);
            return l;
        }

        static void Check(SoftCheck c, string text)
        {
            c.Text = text;
            c.Margin = new Padding(0, 4, 8, 4);
        }

        static void Style(SoftButton b, string text)
        {
            b.Text = text;
            b.AutoSize = true;
            b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            b.Padding = new Padding(10, 9, 10, 9);
            b.Margin = new Padding(0, 4, 8, 4);
        }

        Control HoursField()
        {
            Field field = new Field(false);
            field.Size = new Size(124, 36);
            field.Margin = new Padding(0, 4, 8, 4);
            hours.Maximum = 9999;
            hours.DecimalPlaces = 1;
            hours.BorderStyle = BorderStyle.None;
            hours.TextAlign = HorizontalAlignment.Center;
            hours.BackColor = Look.Dusk;
            hours.ForeColor = Look.Text;
            // the built-in arrows cannot be coloured: keep them outside the visible part and use our own buttons
            System.Windows.Forms.Panel window = new System.Windows.Forms.Panel();
            window.Bounds = new Rectangle(34, 9, 56, 22);
            window.BackColor = Look.Dusk;
            hours.Bounds = new Rectangle(0, 0, 56 + SystemInformation.VerticalScrollBarWidth, 24);
            window.Controls.Add(hours);
            field.Controls.Add(window);
            field.Controls.Add(Step("−", 3, delegate { hours.DownButton(); }));
            field.Controls.Add(Step("+", 91, delegate { hours.UpButton(); }));
            return field;
        }

        static SoftButton Step(string text, int x, EventHandler click)
        {
            SoftButton b = new SoftButton();
            b.Text = text;
            b.TabStop = false;     // the arrow keys do the same inside the field
            b.Bounds = new Rectangle(x, 3, 30, 30);
            b.Click += click;
            return b;
        }

        static Icon AppIcon(Size size)
        {
            using (Stream s = typeof(MainForm).Assembly.GetManifestResourceStream("app.ico")) return new Icon(s, size);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Look.DarkTitleBar(Handle);
        }

        // ---------- the list ----------

        void BuildGrid()
        {
            grid.Dock = DockStyle.Fill;
            grid.BackgroundColor = Look.Night;
            grid.BorderStyle = BorderStyle.None;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.None;
            grid.RowHeadersVisible = false;
            grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows = grid.AllowUserToResizeColumns = false;
            grid.ReadOnly = true;     // the checkbox is toggled in code, on a click anywhere in the row
            grid.MultiSelect = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersHeight = Look.Px(34);
            grid.DefaultCellStyle.BackColor = Look.Night;
            grid.DefaultCellStyle.ForeColor = Look.Text;
            grid.ShowCellToolTips = false;
            typeof(DataGridView).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .SetValue(grid, true, null);

            DataGridViewCheckBoxColumn check = new DataGridViewCheckBoxColumn();
            check.Name = "check";
            check.HeaderText = "掛";
            check.SortMode = DataGridViewColumnSortMode.Automatic;
            grid.Columns.Add(check);
            grid.Columns.Add("name", "遊戲");
            grid.Columns.Add("total", "總時數");
            grid.Columns.Add("session", "這次已掛");
            grid.Columns.Add("status", "狀態");
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
            Fix("check", 62);
            Fix("total", 124);
            Fix("session", 118);
            Fix("status", 176);
            grid.Columns["name"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            grid.Columns["name"].MinimumWidth = Look.Px(200);
            grid.Columns["total"].ValueType = typeof(int);   // minutes; shown as text below, sorted as a number
            grid.CellFormatting += delegate(object s, DataGridViewCellFormattingEventArgs e)
            {
                if (e.RowIndex < 0 || grid.Columns[e.ColumnIndex].Name != "total" || !(e.Value is int)) return;
                int m = (int)e.Value;
                e.Value = m < 0 ? "未玩過" : m < 60 ? m + " 分鐘" : (m / 60.0).ToString("0.0") + " 小時";
                e.FormattingApplied = true;
            };
            grid.CellPainting += PaintCell;
            grid.CellMouseEnter += delegate(object s, DataGridViewCellEventArgs e) { Hover(e.RowIndex); };
            grid.MouseLeave += delegate { Hover(-1); };
            grid.CellClick += delegate(object s, DataGridViewCellEventArgs e) { if (e.RowIndex >= 0) Toggle(grid.Rows[e.RowIndex]); };
            grid.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Space && grid.CurrentRow != null) { Toggle(grid.CurrentRow); e.Handled = true; }
            };
        }

        void Fix(string column, int width)
        {
            grid.Columns[column].AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            grid.Columns[column].Width = Look.Px(width);
        }

        void Hover(int row)
        {
            if (row == hoverRow) return;
            int old = hoverRow;
            hoverRow = row;
            if (old >= 0 && old < grid.Rows.Count) grid.InvalidateRow(old);
            if (row >= 0) grid.InvalidateRow(row);
        }

        const TextFormatFlags OneLine = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;

        void PaintCell(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.ColumnIndex < 0) return;
            e.Handled = true;
            Graphics g = e.Graphics;
            string column = grid.Columns[e.ColumnIndex].Name;
            bool right = column == "total" || column == "session";
            Rectangle r = e.CellBounds, inner = Rectangle.FromLTRB(r.Left + Look.Px(column == "status" ? 28 : 6), r.Top, r.Right - Look.Px(6), r.Bottom);
            if (column == "check") inner = Rectangle.FromLTRB(r.Left + Look.Px(22), r.Top, r.Right, r.Bottom);

            if (e.RowIndex < 0)
            {
                Fill(g, r, Look.Night);
                Fill(g, new Rectangle(r.X, r.Bottom - 1, r.Width, 1), Look.Rule);
                bool sorted = grid.SortedColumn != null && grid.SortedColumn.Index == e.ColumnIndex;
                Color ink = sorted ? Look.Text : Look.Mist;
                string caption = grid.Columns[e.ColumnIndex].HeaderText;
                TextRenderer.DrawText(g, caption, grid.Font, inner, ink, OneLine | (right ? TextFormatFlags.Right : TextFormatFlags.Left));
                if (!sorted) return;
                int w = TextRenderer.MeasureText(caption, grid.Font).Width, s = Look.Px(4);
                int x = right ? inner.Right - w - s : inner.Left + w + s, y = r.Top + r.Height / 2, d = grid.SortOrder == SortOrder.Descending ? 1 : -1;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (Brush b = new SolidBrush(ink))
                    g.FillPolygon(b, new PointF[] { new PointF(x - s, y - d * s * 0.6f), new PointF(x + s, y - d * s * 0.6f), new PointF(x, y + d * s * 0.7f) });
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.Default;
                return;
            }

            DataGridViewRow row = grid.Rows[e.RowIndex];
            uint id = (uint)row.Tag;
            IdleSession session;
            bool lit = sessions.TryGetValue(id, out session) && session.Active;
            bool current = grid.Focused && grid.CurrentCell != null && grid.CurrentCell.RowIndex == e.RowIndex;
            Color back = lit ? Look.LampRow : e.RowIndex == hoverRow || current ? Look.Dusk : Look.Night;
            Fill(g, r, back);
            Fill(g, new Rectangle(r.X, r.Bottom - 1, r.Width, 1), Look.Rule);
            if (column == "check" && (lit || current)) Fill(g, new Rectangle(r.X, r.Y, Look.Px(3), r.Height - 1), lit ? Look.Lamp : Look.Mist);

            if (column == "check")
            {
                int box = Look.Px(18);
                Look.DrawTick(g, new Rectangle(inner.X, r.Y + (r.Height - box) / 2, box, box), selected.Contains(id), back);
            }
            else if (column == "name")
            {
                Size size = Cover.Size;
                Rectangle art = new Rectangle(new Point(inner.X, r.Y + (r.Height - size.Height) / 2), size);
                string name = (string)e.Value;
                Cover cover;
                if (covers.TryGetValue(id, out cover)) g.DrawImage(lit ? cover.Lit : cover.Dim, art);
                else
                {
                    Look.FillRound(g, art, Look.Px(5), Look.DuskHigh, Look.DuskHigh);
                    TextRenderer.DrawText(g, name.Substring(0, 1).ToUpper(), headline.Font, art, lit ? Look.Lamp : Look.Mist,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
                TextRenderer.DrawText(g, name, grid.Font, Rectangle.FromLTRB(art.Right + Look.Px(12), r.Top, r.Right, r.Bottom), Look.Text, OneLine);
            }
            else
            {
                string text = Convert.ToString(e.FormattedValue);
                Color ink = Look.Text;
                if (column == "total" && (int)row.Cells["total"].Value < 0) ink = Look.Mist;
                if (column == "session" && !lit) ink = Look.Mist;
                if (column == "status" && text != "")
                {
                    ink = text == "掛機中" ? Look.Lamp : text == "已停止" || text.EndsWith("…") ? Look.Mist : Look.Fault;
                    int dot = Look.Px(8);
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using (Brush b = new SolidBrush(ink)) g.FillEllipse(b, inner.X, r.Y + (r.Height - dot) / 2f, dot, dot);
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.Default;
                    inner = Rectangle.FromLTRB(inner.X + dot + Look.Px(4), r.Top, r.Right, r.Bottom);
                }
                TextRenderer.DrawText(g, text, grid.Font, inner, ink, OneLine | (right ? TextFormatFlags.Right : TextFormatFlags.Left));
            }
        }

        static void Fill(Graphics g, Rectangle r, Color c)
        {
            using (Brush b = new SolidBrush(c)) g.FillRectangle(b, r);
        }
        // ---------- library ----------

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Look.DarkScrollBars(grid);
            grid.Select();
            LoadLibrary();
        }

        void LoadLibrary()
        {
            if (loading) return;
            loading = true;
            reload.Enabled = false;
            notice = "正在讀取收藏庫…";
            UpdateStatus();
            Dictionary<uint, Cover> known = covers;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<GameInfo> games = null;
                string error = null;
                Dictionary<uint, Cover> pictures = new Dictionary<uint, Cover>();
                try
                {
                    games = FetchGames();
                    foreach (GameInfo g in games)
                    {
                        Cover c;
                        if (known.TryGetValue(g.AppId, out c) || (c = Cover.Load(g.AppId)) != null) pictures[g.AppId] = c;
                    }
                }
                catch (Exception ex) { error = ex.Message; }
                try { BeginInvoke((MethodInvoker)delegate { if (error == null) covers = pictures; ShowGames(games, error); }); }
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
            hoverRow = -1;
            grid.Rows.Clear();
            installed.Clear();
            HashSet<uint> listed = new HashSet<uint>();
            foreach (GameInfo g in games)
            {
                int i = grid.Rows.Add(selected.Contains(g.AppId), g.Name, g.PlaytimeMinutes, "", "");
                grid.Rows[i].Tag = g.AppId;
                grid.Rows[i].Height = Look.Px(56);
                listed.Add(g.AppId);
                if (g.Installed) installed.Add(g.AppId);
            }
            selected.IntersectWith(listed);   // settings may come from another account or computer
            grid.Sort(sortBy, descending ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending);
            notice = "共 " + games.Count + " 款遊戲，已安裝 " + installed.Count + " 款。";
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
            }
            UpdateStatus();
        }

        void UpdateStatus()
        {
            int active = 0, waiting = 0;
            TimeSpan sum = TimeSpan.Zero;
            foreach (IdleSession s in sessions.Values) if (s.Active) { active++; sum += s.Elapsed; }
            foreach (uint id in selected)
            {
                IdleSession s;
                if (!sessions.TryGetValue(id, out s) || !s.Active) waiting++;
            }
            SetThreadExecutionState(active > 0 && keepAwake.Checked ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED : ES_CONTINUOUS);
            stop.Enabled = active > 0;
            start.Enabled = waiting > 0 || active == 0;   // with nothing chosen, pressing it explains what to do

            headline.Text = active > 0 ? "正在掛 " + active + " 款遊戲" : selected.Count > 0 ? "已勾選 " + selected.Count + " 款，還沒開始掛" : "勾選想掛的遊戲";
            headline.ForeColor = active > 0 ? Look.Lamp : Look.Text;
            string total = active > 0 ? "這次合計 " + (sum.TotalHours >= 1 ? (int)sum.TotalHours + " 小時 " : "") + sum.Minutes + " 分鐘。" : "";
            if (active > 0 && waiting > 0) total += "另有 " + waiting + " 款已勾選，還沒開始。";
            status.Text = total + notice;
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
