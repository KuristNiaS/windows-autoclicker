using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace DesktopAutoClicker
{
    internal sealed class Marker : Form
    {
        private readonly ClickPoint point;
        private Point dragOffset;
        internal int Number { get; set; }
        internal bool Selected { get; set; }
        internal event Action<ClickPoint> Picked;
        internal event Action<ClickPoint, Point> Moved;

        internal Marker(ClickPoint point)
        {
            this.point = point;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(44, 44);
            Cursor = Cursors.SizeAll;
            using (var circle = new GraphicsPath())
            {
                circle.AddEllipse(ClientRectangle);
                Region = new Region(circle);
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams settings = base.CreateParams;
                settings.ExStyle |= 0x00000080;
                return settings;
            }
        }

        internal void Place(Point screenPosition)
        {
            Point location = KeepOnScreen(screenPosition);
            Location = new Point(location.X - Width / 2, location.Y - Height / 2);
            Text = "点位 " + Number;
            Invalidate();
        }

        internal static Point KeepOnScreen(Point point)
        {
            Rectangle bounds = Screen.FromPoint(point).Bounds;
            return new Point(Math.Max(bounds.Left, Math.Min(bounds.Right - 1, point.X)),
                Math.Max(bounds.Top, Math.Min(bounds.Bottom - 1, point.Y)));
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var fill = new SolidBrush(Selected ? Color.FromArgb(96, 49, 171) : Color.FromArgb(51, 68, 162)))
            using (var ring = new Pen(Color.White, 2))
            {
                args.Graphics.FillEllipse(fill, ClientRectangle);
                args.Graphics.DrawEllipse(ring, 2, 2, Width - 5, Height - 5);
            }
            TextRenderer.DrawText(args.Graphics, Number.ToString(CultureInfo.InvariantCulture), SystemFonts.MessageBoxFont,
                ClientRectangle, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        protected override void OnMouseDown(MouseEventArgs args)
        {
            base.OnMouseDown(args);
            if (args.Button != MouseButtons.Left)
                return;

            dragOffset = new Point(args.X - Width / 2, args.Y - Height / 2);
            Capture = true;
            if (Picked != null)
                Picked(point);
        }

        protected override void OnMouseMove(MouseEventArgs args)
        {
            base.OnMouseMove(args);
            if (!Capture || (args.Button & MouseButtons.Left) == 0 || Moved == null)
                return;

            Point cursor = PointToScreen(args.Location);
            Moved(point, KeepOnScreen(new Point(cursor.X - dragOffset.X, cursor.Y - dragOffset.Y)));
        }

        protected override void OnMouseUp(MouseEventArgs args)
        {
            base.OnMouseUp(args);
            if (args.Button == MouseButtons.Left)
                Capture = false;
        }
    }

    internal sealed class RunControls : Form
    {
        internal RunControls(Action stop)
        {
            Text = "连点器";
            Font = SystemFonts.MessageBoxFont;
            ClientSize = new Size(142, 42);
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            ControlBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;

            var button = new Button { Text = "停止  (Esc)", Dock = DockStyle.Fill };
            button.Click += delegate { stop(); };
            Controls.Add(button);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        internal bool TryPlace(IEnumerable<Screen> screens, List<ClickPoint> points)
        {
            foreach (Screen screen in screens)
            {
                Rectangle area = screen.WorkingArea;
                area.Inflate(-8, -8);
                for (int y = area.Bottom - Height; y >= area.Top; y -= Height)
                {
                    for (int x = area.Right - Width; x >= area.Left; x -= Width)
                    {
                        var bounds = new Rectangle(x, y, Width, Height);
                        if (points.Exists(point => bounds.Contains(point.X, point.Y)))
                            continue;

                        Location = bounds.Location;
                        return true;
                    }
                }
            }
            return false;
        }
    }

    public sealed class ClickerWindow : Form
    {
        private const string LeftName = "左键";
        private const string RightName = "右键";
        private const string ProfileFolder = "profiles";
        private const string ProfileFile = "default.json";
        private readonly List<ClickPoint> points = new List<ClickPoint>();
        private readonly Dictionary<ClickPoint, Marker> markers = new Dictionary<ClickPoint, Marker>();
        private readonly Playback playback;
        private readonly string profileDirectory;
        private readonly string defaultProfilePath;
        private readonly Timer escapeTimer = new Timer { Interval = 35 };
        private readonly Timer windowTracker = new Timer { Interval = 175 };
        private readonly DataGridView grid = new DataGridView();
        private readonly Label status = new Label();
        private readonly Label shortcutHelp = new Label();
        private readonly CheckBox repeat = new CheckBox { Text = "循环", Checked = true, AutoSize = true };
        private readonly CheckBox showMarkers = new CheckBox { Text = "显示点位", Checked = true, AutoSize = true };
        private readonly FlowLayoutPanel tools;
        private readonly FlowLayoutPanel targetTools;
        private readonly Button screenModeButton;
        private readonly Label targetLabel = new Label { Width = 395, Height = 30, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly Button removeButton;
        private readonly Button upButton;
        private readonly Button downButton;
        private readonly Button startButton;
        private readonly Button stopButton;
        private string toggleKey;
        private string stopKey;
        private HotkeyWindow hotkeys;
        private RunControls runControls;
        private BackgroundTarget windowTarget;
        private Point? lastWindowOrigin;
        private bool windowRelative;
        private FormWindowState editorWindowState;
        private bool editorMinimized;
        private bool updatingRows;
        private bool profileDialogOpen;
        private bool disposed;

        public ClickerWindow() : this(NativeInput.Move, NativeInput.Send) { }

        internal ClickerWindow(Action<Point> move, Action<ClickButton, bool> send, string programDirectory = null)
        {
            programDirectory = programDirectory ?? AppDomain.CurrentDomain.BaseDirectory;
            profileDirectory = Path.Combine(programDirectory, ProfileFolder);
            defaultProfilePath = Path.Combine(profileDirectory, ProfileFile);
            playback = new Playback(position =>
            {
                if (windowRelative) windowTarget.Prepare(position);
                else move(position);
            }, (button, down) =>
            {
                if (windowRelative) windowTarget.Send(button, down);
                else send(button, down);
            });
            playback.Completed += delegate { ReturnToEditor("已完成一轮。"); };
            playback.Failed += delegate(Exception error) { ReturnToEditor("已停止。" + error.Message); };
            escapeTimer.Tick += delegate
            {
                if (NativeInput.EscapeIsDown())
                    StopPlayback();
            };
            windowTracker.Tick += delegate { TrackTargetWindow(); };

            Text = "多点连点器";
            StartPosition = FormStartPosition.CenterScreen;
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(770, 470);
            MinimumSize = new Size(710, 425);
            BackColor = Color.White;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18, 12, 18, 12), ColumnCount = 1, RowCount = 6 };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            Controls.Add(root);

            var guide = new Label { Text = "拖动屏幕上的编号圆点设置位置。等待时间从松开按键后开始计算。", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
            root.Controls.Add(guide, 0, 0);

            tools = ButtonRow();
            MakeButton(tools, "+ 添加点位", 92, AddPoint);
            removeButton = MakeButton(tools, "删除", 57, DeletePoint);
            upButton = MakeButton(tools, "上移", 57, delegate { ShiftPoint(-1); });
            downButton = MakeButton(tools, "下移", 57, delegate { ShiftPoint(1); });
            Button open = MakeButton(tools, "打开配置", 82, OpenProfile);
            open.Margin = new Padding(16, 5, 6, 3);
            MakeButton(tools, "保存配置", 82, SaveProfile);
            showMarkers.Margin = new Padding(16, 11, 3, 3);
            showMarkers.CheckedChanged += delegate { RefreshMarkers(); };
            tools.Controls.Add(showMarkers);
            root.Controls.Add(tools, 0, 1);

            targetTools = ButtonRow();
            MakeButton(targetTools, "选择目标窗口…", 112, PickTargetWindow);
            screenModeButton = MakeButton(targetTools, "切回屏幕点击", 104, SwitchToScreen);
            targetLabel.Margin = new Padding(8, 5, 0, 0);
            targetTools.Controls.Add(targetLabel);
            root.Controls.Add(targetTools, 0, 2);

            BuildGrid();
            root.Controls.Add(grid, 0, 3);

            var actions = ButtonRow();
            actions.Padding = new Padding(0, 5, 0, 0);
            startButton = MakeButton(actions, "开始", 105, delegate
            {
                if (!playback.Running)
                    TogglePlayback();
            });
            startButton.FlatStyle = FlatStyle.Flat;
            startButton.FlatAppearance.BorderSize = 0;
            startButton.BackColor = Color.FromArgb(51, 68, 162);
            startButton.ForeColor = Color.White;
            stopButton = MakeButton(actions, "停止", 70, StopPlayback);
            repeat.Margin = new Padding(12, 11, 0, 0);
            actions.Controls.Add(repeat);
            shortcutHelp.AutoSize = true;
            shortcutHelp.Margin = new Padding(16, 11, 0, 0);
            actions.Controls.Add(shortcutHelp);
            root.Controls.Add(actions, 0, 4);

            status.Dock = DockStyle.Fill;
            status.TextAlign = ContentAlignment.MiddleLeft;
            status.ForeColor = Color.FromArgb(66, 74, 92);
            status.AutoEllipsis = true;
            status.Text = "添加第一个点位，或打开已保存的配置。";
            root.Controls.Add(status, 0, 5);

            VisibleChanged += delegate { RefreshMarkers(); };
            Resize += delegate
            {
                if (editorMinimized && playback.Running && WindowState != FormWindowState.Minimized)
                    StopPlayback();
                else
                    RefreshMarkers();
            };
            UpdateControls();
        }

        private static FlowLayoutPanel ButtonRow()
        {
            return new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
        }

        private static Button MakeButton(Control parent, string text, int width, Action action)
        {
            var button = new Button
            {
                Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(width, 34), Margin = new Padding(0, 5, 6, 3)
            };
            button.Click += delegate { action(); };
            parent.Controls.Add(button);
            return button;
        }

        private void BuildGrid()
        {
            grid.Dock = DockStyle.Fill;
            grid.Margin = new Padding(0);
            grid.BackgroundColor = Color.White;
            grid.BorderStyle = BorderStyle.FixedSingle;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false;
            grid.RowHeadersVisible = false;
            grid.MultiSelect = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.ColumnHeadersHeight = 34;
            grid.RowTemplate.Height = 30;
            grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(245, 247, 252);
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(225, 231, 254);
            grid.DefaultCellStyle.SelectionForeColor = Color.FromArgb(25, 35, 66);

            AddTextColumn("顺序", 60, true);
            AddTextColumn("X", 85, false);
            AddTextColumn("Y", 85, false);
            var buttonColumn = new DataGridViewComboBoxColumn
            {
                HeaderText = "按键", FillWeight = 110, FlatStyle = FlatStyle.Flat,
                SortMode = DataGridViewColumnSortMode.NotSortable
            };
            buttonColumn.Items.AddRange(LeftName, RightName);
            grid.Columns.Add(buttonColumn);
            AddTextColumn("长按 (ms)", 110, false);
            AddTextColumn("等待 (ms)", 110, false);

            grid.CellValidating += ValidateCell;
            grid.CellParsing += ParseCell;
            grid.CellValueChanged += ApplyCell;
            grid.CellEndEdit += delegate(object sender, DataGridViewCellEventArgs args)
            {
                if (args.RowIndex >= 0)
                {
                    DataGridViewRow row = grid.Rows[args.RowIndex];
                    if (row.ErrorText.Length > 0 && status.Text == row.ErrorText)
                        status.Text = "长按设为 0 时执行普通点击。";
                    row.ErrorText = "";
                }
            };
            grid.CurrentCellDirtyStateChanged += delegate
            {
                if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewComboBoxCell)
                    grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            grid.SelectionChanged += delegate
            {
                if (!updatingRows)
                {
                    UpdateControls();
                    RefreshMarkers();
                }
            };
        }

        private void AddTextColumn(string header, int weight, bool readOnly)
        {
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = header, FillWeight = weight, ReadOnly = readOnly, ValueType = typeof(int),
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
        }

        private void ParseCell(object sender, DataGridViewCellParsingEventArgs args)
        {
            if (!IsNumberColumn(args.ColumnIndex))
                return;

            int value;
            if (CheckNumber(args.RowIndex, args.ColumnIndex, args.Value, out value))
                args.Value = value;
            else
                args.Value = grid.Rows[args.RowIndex].Cells[args.ColumnIndex].Value;
            args.ParsingApplied = true;
        }

        private void ValidateCell(object sender, DataGridViewCellValidatingEventArgs args)
        {
            int value;
            if (!updatingRows && grid.IsCurrentCellInEditMode && IsNumberColumn(args.ColumnIndex))
                args.Cancel = !CheckNumber(args.RowIndex, args.ColumnIndex, args.FormattedValue, out value);
        }

        private static bool IsNumberColumn(int column)
        {
            return column > 0 && column != 3;
        }

        private bool CheckNumber(int row, int column, object input, out int value)
        {
            if (int.TryParse(Convert.ToString(input), out value) && (column < 4 || value >= 0))
                return true;

            string reason = column >= 4 ? "请输入 0 或正整数。" : "请输入整数坐标。";
            grid.Rows[row].ErrorText = reason;
            status.Text = reason;
            return false;
        }

        private bool CommitSettings()
        {
            DataGridViewCell cell = grid.CurrentCell;
            int value;
            if (grid.EditingControl != null && cell != null && IsNumberColumn(cell.ColumnIndex) &&
                !CheckNumber(cell.RowIndex, cell.ColumnIndex, grid.EditingControl.Text, out value))
                return false;

            return grid.EndEdit();
        }

        private void ApplyCell(object sender, DataGridViewCellEventArgs args)
        {
            if (updatingRows || args.RowIndex < 0 || args.ColumnIndex < 1)
                return;

            var row = grid.Rows[args.RowIndex];
            var point = row.Tag as ClickPoint;
            if (point == null)
                return;

            string text = Convert.ToString(row.Cells[args.ColumnIndex].Value);
            if (args.ColumnIndex == 3)
            {
                point.Button = text == RightName ? ClickButton.Right : ClickButton.Left;
                return;
            }

            int value;
            if (!int.TryParse(text, out value))
                return;

            switch (args.ColumnIndex)
            {
                case 1: point.X = value; break;
                case 2: point.Y = value; break;
                case 4: point.HoldMs = value; break;
                case 5: point.IntervalMs = value; break;
            }
            if (args.ColumnIndex <= 2)
                RefreshMarkers();
            if (args.ColumnIndex == 4)
                UpdateControls();
        }

        private ClickPoint SelectedPoint
        {
            get { return grid.CurrentRow == null ? null : grid.CurrentRow.Tag as ClickPoint; }
        }

        private void UpdateControls()
        {
            if (startButton == null)
                return;

            int selected = points.IndexOf(SelectedPoint);
            bool editing = !playback.Started;
            bool separatePause = IsBackgroundHoldSequence();
            string shortcut = toggleKey == null ? "点击开始" : toggleKey + (separatePause ? " 开始 / 继续" : " 开始 / 暂停");
            string pauseKey = hotkeys == null ? null : hotkeys.PauseKey;
            if (separatePause && pauseKey != null)
                shortcut += "    " + pauseKey + " 暂停";
            string stopHint = stopKey == null ? "Esc 或从任务栏恢复以停止" :
                stopKey + (windowRelative ? " 停止" : " / Esc 停止");
            shortcutHelp.Text = shortcut + "    " + stopHint;

            tools.Enabled = editing;
            targetTools.Enabled = editing;
            screenModeButton.Enabled = windowRelative;
            targetLabel.Text = !windowRelative ? "屏幕坐标 · 使用鼠标" : windowTarget == null ?
                "窗口坐标 · 请选择目标窗口" : "窗口坐标 · " + windowTarget.Title;
            grid.Enabled = editing;
            repeat.Enabled = editing;
            removeButton.Enabled = selected >= 0;
            upButton.Enabled = selected > 0;
            downButton.Enabled = selected >= 0 && selected < points.Count - 1;
            startButton.Enabled = points.Count > 0 && !playback.Running;
            startButton.Text = playback.Started ? "继续" : "开始";
            stopButton.Enabled = playback.Started;
        }

        private void RebuildRows(ClickPoint selected)
        {
            updatingRows = true;
            try
            {
                grid.Rows.Clear();
                for (int i = 0; i < points.Count; i++)
                {
                    ClickPoint point = points[i];
                    int row = grid.Rows.Add(i + 1, point.X, point.Y, point.Button == ClickButton.Right ? RightName : LeftName,
                        point.HoldMs, point.IntervalMs);
                    grid.Rows[row].Tag = point;
                }
                SelectPoint(selected);
            }
            finally { updatingRows = false; }

            var deleted = new List<ClickPoint>(markers.Keys);
            foreach (ClickPoint point in deleted)
            {
                if (!points.Contains(point))
                {
                    markers[point].Dispose();
                    markers.Remove(point);
                }
            }
            UpdateControls();
            RefreshMarkers();
        }

        private void SelectPoint(ClickPoint point)
        {
            int index = points.IndexOf(point);
            if (index >= 0 && !ReferenceEquals(SelectedPoint, point))
                grid.CurrentCell = grid.Rows[index].Cells[0];
        }

        private void RefreshMarkers()
        {
            bool show = Visible && !disposed && !profileDialogOpen && WindowState != FormWindowState.Minimized &&
                !playback.Started && showMarkers.Checked;
            Rectangle bounds = Rectangle.Empty;
            if (show && windowRelative)
                show = TryGetTargetBounds(out bounds);
            for (int i = 0; i < points.Count; i++)
            {
                ClickPoint point = points[i];
                Marker marker;
                if (!markers.TryGetValue(point, out marker))
                {
                    if (!show)
                        continue;
                    marker = new Marker(point);
                    marker.Picked += delegate(ClickPoint selected)
                    {
                        if (CommitSettings())
                            SelectPoint(selected);
                    };
                    marker.Moved += MovePoint;
                    markers.Add(point, marker);
                }
                if (show)
                {
                    marker.Number = i + 1;
                    marker.Selected = ReferenceEquals(SelectedPoint, point);
                    marker.Place(new Point(point.X + bounds.X, point.Y + bounds.Y));
                    if (!marker.Visible)
                        marker.Show(this);
                }
                else if (marker.Visible)
                    marker.Hide();
            }
        }

        private void MovePoint(ClickPoint point, Point location)
        {
            Rectangle bounds = Rectangle.Empty;
            if (windowRelative && !TryGetTargetBounds(out bounds))
                return;
            int index = points.IndexOf(point);
            point.X = location.X - bounds.X;
            point.Y = location.Y - bounds.Y;
            updatingRows = true;
            try
            {
                grid.Rows[index].Cells[1].Value = point.X;
                grid.Rows[index].Cells[2].Value = point.Y;
            }
            finally { updatingRows = false; }

            markers[point].Place(location);
        }

        private void AddPoint()
        {
            if (!CommitSettings())
                return;

            Rectangle desktop = Screen.FromControl(this).WorkingArea;
            int offset = points.Count % 8 * 48;
            int x = Right + 42 < desktop.Right ? Right + 34 : Math.Max(desktop.Left + 24, Left - 34);
            int y = Math.Min(desktop.Bottom - 25, desktop.Top + 55 + offset);
            if (windowRelative)
            {
                Rectangle bounds;
                if (!TryGetTargetBounds(out bounds))
                {
                    status.Text = "请选择一个已打开且未最小化的目标窗口。";
                    return;
                }
                x = Math.Min(bounds.Width - 1, bounds.Width / 2 + offset);
                y = bounds.Height / 2;
            }
            var point = new ClickPoint { X = x, Y = y, IntervalMs = 100 };
            points.Add(point);
            showMarkers.Checked = true;
            RebuildRows(point);
            status.Text = "拖动编号圆点设置位置。长按设为 0 时执行普通点击。";
        }

        private bool TryGetTargetBounds(out Rectangle bounds)
        {
            bounds = Rectangle.Empty;
            if (windowTarget == null || !windowTarget.TryGetBounds(out bounds))
                return false;
            lastWindowOrigin = bounds.Location;
            return true;
        }

        private void TrackTargetWindow()
        {
            Rectangle bounds;
            if (playback.Running && !TryGetTargetBounds(out bounds))
                StopPlayback("已停止。目标窗口已关闭、隐藏或最小化。");
            else if (!playback.Started)
                RefreshMarkers();
        }

        private void PickTargetWindow()
        {
            if (!CommitSettings())
                return;

            var windows = BackgroundTarget.ListWindows();
            if (windows.Count == 0)
            {
                status.Text = "未找到可选择的窗口。请先打开目标程序。";
                return;
            }
            windows.Sort((left, right) => StringComparer.CurrentCultureIgnoreCase.Compare(left.Title, right.Title));

            using (var dialog = new Form
            {
                Text = "选择目标窗口", ClientSize = new Size(508, 314), StartPosition = FormStartPosition.CenterParent,
                ShowInTaskbar = false, MinimizeBox = false, MaximizeBox = false, Font = Font, Padding = new Padding(12)
            })
            {
                var list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
                foreach (BackgroundTarget window in windows)
                    list.Items.Add(window);
                var buttons = ButtonRow();
                buttons.Dock = DockStyle.Bottom;
                buttons.Height = 46;
                Button choose = MakeButton(buttons, "绑定窗口", 88, delegate { dialog.DialogResult = DialogResult.OK; });
                Button cancel = MakeButton(buttons, "取消", 68, delegate { dialog.DialogResult = DialogResult.Cancel; });
                choose.Enabled = false;
                list.SelectedIndexChanged += delegate { choose.Enabled = list.SelectedItem != null; };
                list.DoubleClick += delegate { if (list.SelectedItem != null) dialog.DialogResult = DialogResult.OK; };
                dialog.AcceptButton = choose;
                dialog.CancelButton = cancel;
                dialog.Controls.Add(list);
                dialog.Controls.Add(buttons);

                profileDialogOpen = true;
                RefreshMarkers();
                try
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK)
                        return;
                    BindTargetWindow(list.SelectedItem as BackgroundTarget);
                }
                finally
                {
                    profileDialogOpen = false;
                    RefreshMarkers();
                }
            }
        }

        private void BindTargetWindow(BackgroundTarget target)
        {
            Rectangle bounds;
            if (target == null || !target.TryGetBounds(out bounds))
            {
                status.Text = "目标窗口不可用。请先恢复窗口，再重新选择。";
                return;
            }

            if (!windowRelative && !OffsetPoints(-bounds.X, -bounds.Y))
                return;
            windowRelative = true;
            windowTarget = target;
            lastWindowOrigin = bounds.Location;
            windowTracker.Start();
            RebuildRows(SelectedPoint);
            status.Text = "已绑定窗口。将圆点拖到窗口内容区域；运行时鼠标保持原位。";
        }

        private void SwitchToScreen()
        {
            if (!CommitSettings())
                return;

            Rectangle bounds;
            TryGetTargetBounds(out bounds);
            if (!lastWindowOrigin.HasValue && points.Count > 0)
            {
                status.Text = "请先绑定目标窗口，再把窗口坐标转换成屏幕坐标。";
                return;
            }

            Point origin = lastWindowOrigin.GetValueOrDefault();
            if (!OffsetPoints(origin.X, origin.Y))
                return;
            windowRelative = false;
            windowTarget = null;
            lastWindowOrigin = null;
            windowTracker.Stop();
            RebuildRows(SelectedPoint);
            status.Text = "已切回屏幕点击。";
        }

        private bool OffsetPoints(int x, int y)
        {
            if (points.Exists(point => (long)point.X + x < int.MinValue || (long)point.X + x > int.MaxValue ||
                (long)point.Y + y < int.MinValue || (long)point.Y + y > int.MaxValue))
            {
                status.Text = "点位坐标超出范围，请修正坐标后再切换模式。";
                return false;
            }

            foreach (ClickPoint point in points)
            {
                point.X += x;
                point.Y += y;
            }
            return true;
        }

        private void DeletePoint()
        {
            if (!CommitSettings() || SelectedPoint == null)
                return;

            int index = points.IndexOf(SelectedPoint);
            points.RemoveAt(index);
            RebuildRows(points.Count == 0 ? null : points[Math.Min(index, points.Count - 1)]);
        }

        private void ShiftPoint(int direction)
        {
            if (!CommitSettings() || SelectedPoint == null)
                return;

            ClickPoint point = SelectedPoint;
            int index = points.IndexOf(point);
            int target = index + direction;
            if (target < 0 || target >= points.Count)
                return;

            points.RemoveAt(index);
            points.Insert(target, point);
            RebuildRows(point);
        }

        private void OpenProfile()
        {
            if (!CommitSettings())
                return;

            using (var dialog = new OpenFileDialog
            {
                Filter = "连点配置 (*.json)|*.json",
                InitialDirectory = Directory.Exists(profileDirectory) ? profileDirectory : Path.GetDirectoryName(profileDirectory),
                FileName = File.Exists(defaultProfilePath) ? ProfileFile : "",
                RestoreDirectory = true
            })
            {
                if (!ChooseProfile(dialog))
                    return;

                try
                {
                    ClickProfile profile = ClickProfile.Load(dialog.FileName);
                    points.Clear();
                    points.AddRange(profile.Points);
                    windowRelative = profile.WindowRelative;
                    windowTarget = null;
                    lastWindowOrigin = null;
                    windowTracker.Stop();
                    repeat.Checked = profile.Repeat;
                    RebuildRows(points.Count > 0 ? points[0] : null);
                    status.Text = "已打开 " + Path.GetFileName(dialog.FileName) +
                        (windowRelative ? "。请选择目标窗口。" : "");
                }
                catch (Exception error)
                {
                    MessageBox.Show(this, error.Message, "无法打开配置", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void SaveProfile()
        {
            if (!CommitSettings())
                return;

            try
            {
                Directory.CreateDirectory(profileDirectory);
                new ClickProfile
                {
                    Version = windowRelative ? 2 : 1,
                    Points = points,
                    Repeat = repeat.Checked,
                    WindowRelative = windowRelative
                }.Save(defaultProfilePath);
                status.Text = "已保存到 " + Path.Combine(ProfileFolder, ProfileFile);
            }
            catch (Exception error)
            {
                status.Text = "无法保存配置。";
                MessageBox.Show(this, defaultProfilePath + Environment.NewLine + error.Message,
                    "无法保存配置", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private bool ChooseProfile(FileDialog dialog)
        {
            profileDialogOpen = true;
            RefreshMarkers();
            try { return dialog.ShowDialog(this) == DialogResult.OK; }
            finally
            {
                profileDialogOpen = false;
                RefreshMarkers();
            }
        }

        private void TogglePlayback()
        {
            if (profileDialogOpen || disposed)
                return;

            if (playback.Running)
            {
                if (!IsBackgroundHoldSequence())
                    PausePlayback();
                return;
            }

            if (points.Count == 0 || !CommitSettings())
                return;

            Rectangle bounds = Rectangle.Empty;
            if (windowRelative && !TryGetTargetBounds(out bounds))
            {
                status.Text = "请选择一个已打开且未最小化的目标窗口。";
                return;
            }
            var clientArea = new Rectangle(Point.Empty, bounds.Size);
            for (int i = 0; i < points.Count; i++)
            {
                var position = new Point(points[i].X, points[i].Y);
                bool valid = windowRelative ? clientArea.Contains(position) : Marker.KeepOnScreen(position) == position;
                if (!valid)
                {
                    string area = windowRelative ? "目标窗口的内容区域" : "当前屏幕范围";
                    status.Text = "点位 " + (i + 1) + " 不在" + area + "内，请拖动圆点或修改坐标。";
                    SelectPoint(points[i]);
                    return;
                }
            }

            try
            {
                if (playback.Started)
                    playback.Resume();
                else
                    playback.Start(points, repeat.Checked);

                MinimizeForPlayback();
                UpdateControls();
            }
            catch (Exception error)
            {
                try { playback.Stop(); }
                catch (Exception releaseError) { error = releaseError; }
                ReturnToEditor(error.Message);
            }
        }

        private bool IsBackgroundHoldSequence()
        {
            return windowRelative && points.Exists(point => point.HoldMs > 0);
        }

        private void PausePlayback()
        {
            if (!playback.Running)
                return;

            try
            {
                playback.Pause();
                ReturnToEditor("已暂停。继续时从暂停的位置恢复。");
            }
            catch (Exception error) { ReturnToEditor(error.Message); }
        }

        private void MinimizeForPlayback()
        {
            Screen preferred = Screen.FromControl(this);
            editorWindowState = WindowState == FormWindowState.Minimized ? FormWindowState.Normal : WindowState;
            WindowState = FormWindowState.Minimized;
            editorMinimized = true;
            if (!windowRelative || stopKey == null)
                escapeTimer.Start();

            if (stopKey != null)
                return;

            var screens = new List<Screen> { preferred };
            foreach (Screen screen in Screen.AllScreens)
            {
                if (!screen.Equals(preferred))
                    screens.Add(screen);
            }

            if (runControls == null)
                runControls = new RunControls(StopPlayback);
            if (runControls.TryPlace(screens, windowRelative ? new List<ClickPoint>() : points))
                runControls.Show();
        }

        private void StopPlayback()
        {
            StopPlayback("已停止。下次从点位 1 开始。");
        }

        private void StopPlayback(string message)
        {
            if (!playback.Started)
                return;

            try { playback.Stop(); }
            catch (Exception error) { message = error.Message; }
            ReturnToEditor(message);
        }

        private void ReturnToEditor(string message)
        {
            bool restore = editorMinimized && !windowRelative && WindowState == FormWindowState.Minimized;
            editorMinimized = false;
            escapeTimer.Stop();
            if (runControls != null)
                runControls.Hide();
            status.Text = message;
            UpdateControls();
            if (restore)
                WindowState = editorWindowState;
            RefreshMarkers();
        }

        protected override void OnLoad(EventArgs args)
        {
            base.OnLoad(args);
            hotkeys = new HotkeyWindow(TogglePlayback, StopPlayback, PausePlayback);
            toggleKey = hotkeys.ToggleKey;
            stopKey = hotkeys.StopKey;
            UpdateControls();
            if (stopKey == null)
                status.Text = "F7 不可用。运行时可以按 Esc 或点击浮动停止按钮。";
        }

        protected override void Dispose(bool disposing)
        {
            try
            {
                if (disposing && !disposed)
                {
                    disposed = true;
                    editorMinimized = false;
                    escapeTimer.Dispose();
                    windowTracker.Dispose();
                    if (hotkeys != null)
                        hotkeys.Dispose();
                    if (runControls != null)
                        runControls.Dispose();
                    foreach (Marker marker in markers.Values)
                        marker.Dispose();
                    markers.Clear();
                    playback.Dispose();
                }
            }
            finally { base.Dispose(disposing); }
        }

        public static void Run()
        {
            Run(AppDomain.CurrentDomain.BaseDirectory);
        }

        public static void Run(string programDirectory)
        {
            using (var instance = new System.Threading.Mutex(false, @"Local\WindowsAutoClicker-KuristNiaS"))
            {
                bool entered;
                try { entered = instance.WaitOne(0); }
                catch (System.Threading.AbandonedMutexException) { entered = true; }
                if (!entered)
                    return;

                IntPtr oldDpi = IntPtr.Zero;
                try
                {
                    oldDpi = NativeInput.SetThreadDpiAwarenessContext(new IntPtr(-4));
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    using (var window = new ClickerWindow(NativeInput.Move, NativeInput.Send, programDirectory))
                        Application.Run(window);
                }
                finally
                {
                    if (oldDpi != IntPtr.Zero)
                        NativeInput.SetThreadDpiAwarenessContext(oldDpi);
                    instance.ReleaseMutex();
                }
            }
        }
    }
}
