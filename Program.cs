using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Diagnostics;

using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace StartupManager {
    internal static class Program {
        [STAThread]
        private static void Main() {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var form = new MainForm()) Application.Run(form);
        }
    }

    internal sealed class MainForm : Form {
        private static readonly Color Ink = Color.FromArgb(22, 32, 49);
        private static readonly Color Muted = Color.FromArgb(76, 91, 110);
        private static readonly Color Surface = Color.FromArgb(244, 247, 251);
        private static readonly Color Line = Color.FromArgb(221, 229, 240);
        private static readonly Color Accent = Color.FromArgb(29, 91, 197);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr option, string text);
        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();
        private static readonly double DpiScale = Math.Max(96u, GetDpiForSystem()) / 96.0;
        private static int D(int value) { return (int)Math.Round(value * DpiScale); }
        private static Padding Pad(int size) { return new Padding(D(size)); }
        private static Padding Pad(int left, int top, int right, int bottom) {
            return new Padding(D(left), D(top), D(right), D(bottom));
        }

        private readonly Dictionary<string, Bitmap> appIcons = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        private readonly Bitmap fallbackIcon = SystemIcons.Application.ToBitmap();
        private Bitmap brandImage;
        private bool iconsRunning;
        private readonly ToolTip detailsTooltip = new ToolTip();
        private readonly string data = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
        private readonly TextBox search = new TextBox();
        private readonly Button clearSearch;
        private readonly PictureBox selectedIcon = new PictureBox();
        private readonly Label currentState = new Label();
        private readonly Button windowsSettings;
        private enum View { Startup, Installed, Pending, Recovery, Diagnostics }
        private View view;
        private readonly List<Button> navigation = new List<Button>();
        private readonly ContextMenuStrip moreMenu = new ContextMenuStrip();
        private readonly Button moreButton;
        private readonly Button detailsToggle;
        private readonly TableLayoutPanel pane;
        private readonly Panel detailsHost;
        private const int PolicyAreaHeight = 216;
        private bool refreshOnReturn;
        private int orderColumn = 1;
        private bool descending;
        private int selectedMode, originalMode, originalSeconds;
        private string launchArguments = "", launchFolder = "", originalArguments = "", originalFolder = "";
        private static readonly string[] ModeNames = {
            "关闭自启动", "登录后立即启动", "登录后延迟启动", "电脑空闲时启动"
        };
        private static readonly string[] ModeHelp = {
            "需要使用时手动打开", "登录 Windows 后自动打开", "等待指定时间，然后自动打开", "等待 Windows 判断电脑进入空闲状态"
        };
        private readonly List<PolicyOption> modeButtons = new List<PolicyOption>();
        private readonly DataGridView grid = new DataGridView();
        private readonly Label totals = new Label();
        private readonly Label footer = new Label();
        private readonly Label title = new Label();

        private readonly Label detailHint = new Label();


        private readonly NumericUpDown duration = new NumericUpDown();
        private readonly ComboBox unit = new ComboBox();


        private readonly Button save;
        private readonly Button test;
        private readonly Button clear;
        private readonly Button restore;
        private readonly Button undo;
        private readonly Button refresh;
        private readonly Button add;
        private readonly Timer searchTimer = new Timer { Interval = 120 };
        private Inventory inventory = new Inventory();
        private readonly List<App> manual = new List<App>();
        private App selected;
        private bool busy, writing, filling;
        private bool loadingDetail;

        public MainForm() {
            Text = "启动管理器";
            Font = new Font("Microsoft YaHei UI", 9.5f);
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
                        var work = Screen.PrimaryScreen.WorkingArea;
            MinimumSize = new Size(Math.Min(D(890), work.Width - D(12)), Math.Min(D(610), work.Height - D(12)));
                        ClientSize = new Size(Math.Min(D(1120), work.Width - D(30)), Math.Min(D(700), work.Height - D(42)));
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            BackColor = Surface;
            ForeColor = Ink;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = Pad(21, 14, 21, 12), ColumnCount = 1, RowCount = 4 };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, D(68)));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, D(48)));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, D(32)));
            Controls.Add(layout);

            var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Pad(0) };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var heading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Pad(0) };
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, D(58)));
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            heading.RowStyles.Add(new RowStyle(SizeType.Absolute, D(38)));
            heading.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            brandImage = Icon == null ? SystemIcons.Application.ToBitmap() : Icon.ToBitmap();
            var brand = new PictureBox { Image = brandImage, SizeMode = PictureBoxSizeMode.Zoom, Dock = DockStyle.Fill, Margin = Pad(0, 4, 11, 15) };
            heading.Controls.Add(brand, 0, 0);
            heading.SetRowSpan(brand, 2);
            heading.Controls.Add(new Label {
                Dock = DockStyle.Fill, Text = "启动管理器", ForeColor = Ink, Font = new Font(Font.FontFamily, 21, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft, Margin = Pad(0)
            }, 1, 0);
            totals.Dock = DockStyle.Fill;
            totals.ForeColor = Muted;
            totals.Margin = Pad(1, 0, 0, 0);
            totals.Text = "正在读取本机启动设置";
            heading.Controls.Add(totals, 1, 1);
            header.Controls.Add(heading, 0, 0);
            var top = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Padding = Pad(0, 8, 0, 0) };
            undo = MakeButton("撤销上次修改", false, 112);
            refresh = MakeButton("刷新", false, 70);
            add = MakeButton("添加程序", true, 98);
            top.Controls.AddRange(new Control[] { undo, refresh, add });
            header.Controls.Add(top, 1, 0);
            layout.Controls.Add(header, 0, 0);

            var tools = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Pad(0, 3, 0, 8) };
            tools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var categories = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = Pad(0, 0, 16, 0) };
            foreach (string name in new[] { "启动应用", "已安装应用", "待处理" }) {
                var button = MakeButton(name, false, name == "已安装应用" ? 98 : 91);
                View target = (View)navigation.Count;
                button.Click += (s, e) => ChangeView(target);
                navigation.Add(button);
                categories.Controls.Add(button);
            }
            moreButton = MakeButton("更多 ▾", false, 78);
            moreButton.Click += (s, e) => moreMenu.Show(moreButton, new Point(0, moreButton.Height));
            moreMenu.Items.Add("恢复记录", null, (s, e) => ChangeView(View.Recovery));
            moreMenu.Items.Add("系统诊断", null, (s, e) => ChangeView(View.Diagnostics));
            categories.Controls.Add(moreButton);
            var searchHost = new TableLayoutPanel {
                Dock = DockStyle.Top, Height = D(33), ColumnCount = 2, RowCount = 1, Margin = Pad(0, 1, 0, 0),
                BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle, Padding = Pad(11, 0, 4, 0)
            };
            searchHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            searchHost.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, D(27)));
            searchHost.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            search.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            search.Margin = Pad(0);
            search.AccessibleName = "搜索所有应用和启动记录";
            search.BorderStyle = BorderStyle.None;
            search.HandleCreated += (s, e) => SendMessage(search.Handle, 0x1501, new IntPtr(1), "搜索所有应用和启动记录");
            clearSearch = new Button { Dock = DockStyle.Fill, Text = "×", AccessibleName = "清空搜索", Margin = Pad(0),
                FlatStyle = FlatStyle.Flat, ForeColor = Muted, BackColor = Color.White, TabStop = false, Visible = false };
            clearSearch.FlatAppearance.BorderSize = 0;
            clearSearch.Click += (s, e) => { search.Clear(); search.Focus(); };
            searchHost.Controls.Add(search, 0, 0);
            searchHost.Controls.Add(clearSearch, 1, 0);
            tools.Controls.Add(categories, 0, 0);
            tools.Controls.Add(searchHost, 1, 0);
            layout.Controls.Add(tools, 0, 1);

            var main = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Pad(0), ColumnCount = 2 };
            main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            main.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, D(390)));
            grid.Dock = DockStyle.Fill;
            grid.Margin = Pad(0, 0, 11, 0);
            grid.BackgroundColor = Color.White;
            grid.BorderStyle = BorderStyle.FixedSingle;
            grid.GridColor = Line;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(231, 238, 248);
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
            grid.DefaultCellStyle.ForeColor = Ink;
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(216, 231, 255);
            grid.DefaultCellStyle.SelectionForeColor = Ink;
            grid.DefaultCellStyle.Padding = Pad(7, 0, 6, 0);
            grid.RowTemplate.Height = D(32);
            grid.ColumnHeadersHeight = D(32);
            grid.RowHeadersVisible = false;
            grid.ReadOnly = true;
            grid.MultiSelect = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows = false;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.RowTemplate.Height = D(36);
            grid.Columns.Add(new DataGridViewImageColumn {
                HeaderText = "", Name = "AppIcon", AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Width = D(39), ImageLayout = DataGridViewImageCellLayout.Zoom,
                DefaultCellStyle = new DataGridViewCellStyle { Padding = Pad(8, 7, 6, 7), NullValue = fallbackIcon }
            });
            AddColumn("应用", 46);
            AddColumn("启动状态", 26);
            AddColumn("来源", 28);
            grid.Columns[3].Visible = false;
            main.Controls.Add(grid, 0, 0);

            pane = new TableLayoutPanel { Dock = DockStyle.Top, BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle,
                Margin = Pad(0), Padding = Pad(16, 15, 16, 13), ColumnCount = 1, RowCount = 7 };
            foreach (int size in new[] { 64, 45, 32, PolicyAreaHeight, 43, 52, 35 }) pane.RowStyles.Add(new RowStyle(SizeType.Absolute, D(size)));
            var appHeader = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Pad(0), ColumnCount = 2, RowCount = 2 };
            appHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, D(60)));
            appHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            appHeader.RowStyles.Add(new RowStyle(SizeType.Absolute, D(34)));
            appHeader.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            selectedIcon.Dock = DockStyle.Fill;
            selectedIcon.Margin = Pad(4, 2, 13, 13);
            selectedIcon.SizeMode = PictureBoxSizeMode.Zoom;
            selectedIcon.Image = fallbackIcon;
            appHeader.Controls.Add(selectedIcon, 0, 0);
            appHeader.SetRowSpan(selectedIcon, 2);
            title.Dock = DockStyle.Fill;
            title.Font = new Font(Font.FontFamily, 14, FontStyle.Bold);
            title.AutoEllipsis = true;
            title.Margin = Pad(0);
            currentState.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            currentState.AutoSize = true;
            currentState.Padding = Pad(7, 2, 7, 2);
            currentState.Margin = Pad(0);
            appHeader.Controls.Add(title, 1, 0);
            appHeader.Controls.Add(currentState, 1, 1);
            pane.Controls.Add(appHeader, 0, 0);
            detailHint.Dock = DockStyle.Fill;
            detailHint.ForeColor = Muted;
            detailHint.Margin = Pad(0, 4, 0, 3);
            pane.Controls.Add(detailHint, 0, 1);
            var modeLabel = Caption("自启动策略");
            modeLabel.Font = new Font(Font.FontFamily, 11, FontStyle.Bold);
            modeLabel.ForeColor = Ink;
            pane.Controls.Add(modeLabel, 0, 2);
            var modes = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Pad(0) };
            modes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < ModeNames.Length; i++) {
                int index = i;
                modes.RowStyles.Add(new RowStyle(SizeType.Percent, 25));
                var option = new PolicyOption(ModeNames[i], ModeHelp[i]) { Dock = DockStyle.Fill, Margin = Pad(0, 0, 0, 5) };
                option.Click += (s, e) => SetMode(index);
                modeButtons.Add(option);
                modes.Controls.Add(option, 0, i);
            }
            pane.Controls.Add(modes, 0, 3);
            var timing = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Pad(0), Padding = Pad(0, 5, 0, 3) };
            var wait = Caption("延迟时间");
            wait.Width = D(79);
            wait.Height = D(26);
            wait.Margin = Pad(0);
            timing.Controls.Add(wait);
            duration.Minimum = 1;
            duration.Maximum = 999999;
            duration.Value = 60;
            duration.Width = D(105);
            duration.Margin = Pad(0, 0, 8, 0);
            duration.AccessibleName = "延迟时间";
            unit.DropDownStyle = ComboBoxStyle.DropDownList;
            unit.Items.AddRange(new object[] { "秒", "分钟" });
            unit.SelectedIndex = 0;
            unit.Width = D(76);
            unit.Margin = Pad(0);
            timing.Controls.AddRange(new Control[] { duration, unit });
            pane.Controls.Add(timing, 0, 4);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true, Margin = Pad(0), Padding = Pad(0, 7, 0, 0) };
            save = MakeButton("保存自启动策略", true, 144);
            test = MakeButton("立即测试启动", false, 114);
            restore = MakeButton("恢复原设置", false, 110);
            clear = MakeButton("清理失效入口", true, 120);
            windowsSettings = MakeButton("打开 Windows 启动设置", true, 205);
            windowsSettings.Click += (s, e) => OpenWindowsSettings();
            actions.Controls.AddRange(new Control[] { save, test, clear, windowsSettings, restore });
            pane.Controls.Add(actions, 0, 5);
            var extra = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Pad(0) };
            detailsToggle = MakeButton("查看启动来源和参数", false, 159);
            detailsToggle.Click += (s, e) => ShowAdvanced();
            extra.Controls.Add(detailsToggle);
            pane.Controls.Add(extra, 0, 6);
            detailsHost = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Pad(0) };
            detailsHost.Controls.Add(pane);
            main.Controls.Add(detailsHost, 1, 0);
            layout.Controls.Add(main, 0, 2);

            footer.Dock = DockStyle.Fill;
            footer.Margin = Pad(0, 7, 0, 0);
            footer.ForeColor = Muted;
            footer.AutoEllipsis = true;
            footer.Text = "搜索支持应用名称、程序路径和启动来源";
            layout.Controls.Add(footer, 0, 3);
            search.TextChanged += (s, e) => { clearSearch.Visible = search.TextLength > 0; searchTimer.Stop(); searchTimer.Start(); };
            search.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape && search.TextLength > 0) { search.Clear(); e.Handled = true; } };
            searchTimer.Tick += (s, e) => { searchTimer.Stop(); Populate(false); };
            grid.SelectionChanged += (s, e) => { if (!filling) ShowSelection(); };
            duration.ValueChanged += (s, e) => { if (!loadingDetail) ControlsState(); };
            unit.SelectedIndexChanged += (s, e) => { if (!loadingDetail) ControlsState(); };
            grid.ColumnHeaderMouseClick += (s, e) => SortBy(e.ColumnIndex);
            Activated += async (s, e) => { if (refreshOnReturn && !busy) { refreshOnReturn = false; await RefreshData(); } };
            add.Click += (s, e) => AddProgram();
            refresh.Click += async (s, e) => await RefreshData();
            undo.Click += async (s, e) => await Undo();
            save.Click += async (s, e) => await SaveRule();
            test.Click += async (s, e) => await TestProgram();
            restore.Click += async (s, e) => await Restore();
            clear.Click += async (s, e) => await Cleanup();
            grid.Scroll += (s, e) => RequestIcons();
            grid.SizeChanged += (s, e) => RequestIcons();
            FormClosed += (s, e) => {
                foreach (var image in appIcons.Values) if (image != null) image.Dispose();
                fallbackIcon.Dispose();
                if (brandImage != null) brandImage.Dispose();
                detailsTooltip.Dispose();
                moreMenu.Dispose();
            };
            Shown += async (s, e) => await RefreshData();
            FormClosing += (s, e) => {
                if (writing) {
                    e.Cancel = true;
                    footer.Text = "正在完成当前操作，完成后可以关闭窗口";
                }
            };
            KeyPreview = true;
            KeyDown += async (s, e) => {
                if (e.KeyCode == Keys.F5 && !busy) { e.Handled = true; await RefreshData(); }
                if (e.Control && e.KeyCode == Keys.F) { e.Handled = true; search.Focus(); }
            };
            UpdateNavigation();
            ResetDetails();
            ControlsState();
        }

        private sealed class PolicyOption : RadioButton {
            private readonly string help;
            private bool hover;
            public PolicyOption(string caption, string description) {
                Text = caption;
                help = description;
                AccessibleName = caption;
                AccessibleDescription = description;
                AutoCheck = false;
                Cursor = Cursors.Hand;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                CheckedChanged += (s, e) => Invalidate();
                EnabledChanged += (s, e) => Invalidate();
            }
            protected override void OnMouseEnter(EventArgs e) {
                base.OnMouseEnter(e);
                hover = true;
                Invalidate();
            }
            protected override void OnMouseLeave(EventArgs e) {
                base.OnMouseLeave(e);
                hover = false;
                Invalidate();
            }
            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
            protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
            protected override void OnPaint(PaintEventArgs e) {
                e.Graphics.Clear(Color.White);
                if (Width <= D(12) || Height <= D(9)) return;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var card = new RectangleF(.5f, .5f, Width - 1f, Height - 1f);
                var radius = (float)D(7);
                Color fill = Checked ? Color.FromArgb(235, 242, 255)
                    : hover && Enabled ? Color.FromArgb(247, 249, 253) : Color.White;
                Color outline = Checked ? Color.FromArgb(127, 166, 233) : Line;
                using (var shape = new GraphicsPath())
                using (var background = new SolidBrush(fill))
                using (var border = new Pen(outline))
                using (var circle = new Pen(Checked ? Accent : Color.FromArgb(160, 176, 195), Math.Max(1f, (float)DpiScale)))
                using (var dot = new SolidBrush(Accent))
                using (var headingFont = new Font(Font.FontFamily, Font.Size, FontStyle.Bold)) {
                    shape.AddArc(card.X, card.Y, radius * 2, radius * 2, 180, 90);
                    shape.AddArc(card.Right - radius * 2, card.Y, radius * 2, radius * 2, 270, 90);
                    shape.AddArc(card.Right - radius * 2, card.Bottom - radius * 2, radius * 2, radius * 2, 0, 90);
                    shape.AddArc(card.X, card.Bottom - radius * 2, radius * 2, radius * 2, 90, 90);
                    shape.CloseFigure();
                    e.Graphics.FillPath(background, shape);
                    e.Graphics.DrawPath(border, shape);
                    int diameter = D(15), x = D(14), y = (Height - diameter) / 2;
                    e.Graphics.DrawEllipse(circle, x, y, diameter, diameter);
                    if (Checked) e.Graphics.FillEllipse(dot, x + D(4), y + D(4), diameter - D(8), diameter - D(8));
                    int textLeft = D(42), available = Math.Max(1, Width - textLeft - D(8));
                    var flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
                    TextRenderer.DrawText(e.Graphics, Text, headingFont, new Rectangle(textLeft, D(4), available, D(20)), Enabled ? Ink : Muted, flags);
                    TextRenderer.DrawText(e.Graphics, help, Font, new Rectangle(textLeft, D(24), available, D(18)), Muted, flags);
                }
                if (Focused && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -D(4), -D(3)), Accent, fill);
            }
        }

        private void AddColumn(string name, int weight) {
            bool sortable = grid.Columns.Count == 1 || grid.Columns.Count == 2;
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = name, FillWeight = weight,
                SortMode = sortable ? DataGridViewColumnSortMode.Programmatic : DataGridViewColumnSortMode.NotSortable });
            if (sortable) grid.Columns[grid.Columns.Count - 1].HeaderCell.ToolTipText = "点击排序，再点一次反转顺序";
        }
        private static Label Caption(string value) {
            return new Label { Text = value, ForeColor = Muted, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        }
        private Button MakeButton(string value, bool primary, int width) {
            var button = new Button {
                Text = value, Width = D(width), Height = D(33), Margin = Pad(0, 1, 7, 0),
                FlatStyle = FlatStyle.Flat, BackColor = primary ? Accent : Color.White,
                ForeColor = primary ? Color.White : Ink, UseVisualStyleBackColor = false, Cursor = Cursors.Hand
            };
            button.FlatAppearance.BorderColor = primary ? Accent : Line;
            return button;
        }
        private async Task RefreshData() {
            if (busy) return;
            foreach (var key in appIcons.Where(x => x.Value == null).Select(x => x.Key).ToArray()) appIcons.Remove(key);
            string keep = selected == null ? null : selected.Id;
            await Execute(null, "已刷新启动状态", keep);
        }
        private async Task Execute(Action<Engine> operation, string success, string keep) {
            busy = true;
            writing = operation != null;
            ControlsState();
            footer.Text = operation == null ? "正在读取 Windows 启动设置…" : "正在应用修改并复查…";
            try {
                inventory = await Task.Run(() => {
                    var engine = new Engine(data);
                    if (operation != null) operation(engine);
                    return engine.Scan();
                });
                if (keep != null && operation != null && inventory.Apps.Any(x => x.Id == keep))
                    manual.RemoveAll(x => x.Id == keep);
                if (keep == null) Populate(true);
                else Populate(true, keep);
                footer.Text = inventory.Warnings.Count == 0 ? success : success + "  ·  " + inventory.Warnings[0];
            } catch (Exception ex) {
                footer.Text = "未完成 · " + ex.Message.Replace(Environment.NewLine, " ");
                MessageBox.Show(this, ex.Message, "启动管理器", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            } finally {
                busy = false;
                writing = false;
                if (!IsDisposed) ControlsState();
            }
        }
        private static bool Sees(string value, string search) {
            return !String.IsNullOrEmpty(value) && value.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }
        private void ChangeView(View destination) {
            if (view == destination) return;
            view = destination;

            grid.Columns[3].Visible = destination == View.Diagnostics;
            UpdateNavigation();
            Populate(true);
        }
        private void UpdateNavigation() {
            for (int i = 0; i < navigation.Count; i++) StyleNavigation(navigation[i], i == (int)view);
            bool more = view == View.Recovery || view == View.Diagnostics;
            moreButton.Text = view == View.Recovery ? "恢复记录" : view == View.Diagnostics ? "系统诊断" : "更多 ▾";
            StyleNavigation(moreButton, more);
            undo.Visible = view == View.Recovery;
        }
        private static void StyleNavigation(Button button, bool active) {
            button.BackColor = active ? Color.FromArgb(223, 235, 255) : Color.White;
            button.ForeColor = active ? Accent : Ink;
            button.FlatAppearance.BorderColor = active ? Color.FromArgb(176, 204, 247) : Line;
        }
        private bool InView(App app, string query) {
            if (query.Length != 0)
                return Sees(app.Name, query) || Sees(app.Executable, query) || Sees(app.Status, query) ||
                    app.Entries.Any(x => Sees(x.Location, query) || Sees(x.Source, query) || Sees(x.Name, query));
            bool inView;
            switch (view) {
                case View.Startup:
                    inView = !app.NeedsAttention && (app.HasUserStartup || (app.CanRestore && app.ExecutableAvailable));
                    break;
                case View.Installed:
                    inView = !app.RecoveryOnly && !app.IsTechnical && !app.Missing &&
                        (app.OnlyCatalog || app.HasUserStartup || app.ExecutableAvailable);
                    break;
                case View.Pending: inView = app.NeedsAttention; break;
                case View.Recovery: inView = app.CanRestore; break;
                case View.Diagnostics: inView = app.Entries.Any(x => x.Technical); break;
                default: inView = false; break;
            }
            return inView;
        }
        private void Populate(bool fromRefresh, string keep = null) {
            if (keep == null && selected != null) keep = selected.Id;
            var all = inventory.Apps.Concat(manual.Where(m => !inventory.Apps.Any(x => x.Id == m.Id))).ToList();
            string query = search.Text.Trim();
            var visible = SortApps(all.Where(x => InView(x, query))).ToList();
            grid.Columns[1].HeaderCell.SortGlyphDirection = orderColumn == 1 ? (descending ? SortOrder.Descending : SortOrder.Ascending) : SortOrder.None;
            grid.Columns[2].HeaderCell.SortGlyphDirection = orderColumn == 2 ? (descending ? SortOrder.Descending : SortOrder.Ascending) : SortOrder.None;
            int pending = all.Count(x => x.NeedsAttention);
            navigation[(int)View.Pending].Text = pending == 0 ? "待处理" : "待处理 · " + pending;
            filling = true;
            grid.SuspendLayout();
            try {
                grid.Rows.Clear();
                DataGridViewRow found = null;
                foreach (var app in visible) {
                    var source = String.Join("、", app.Entries.Where(x => !x.Catalog).Select(x => x.Source).Distinct());
                                        Bitmap appImage;
                    if (String.IsNullOrEmpty(app.IconLocation) || !appIcons.TryGetValue(app.IconLocation, out appImage) || appImage == null)
                        appImage = fallbackIcon;
                                        string status = app.RecoveryOnly ? "已清理 · 可恢复" : app.Status;
                    int index = grid.Rows.Add(appImage, app.Name, status, source);
                    var row = grid.Rows[index];
                    row.Tag = app;
                    if (app.Id == keep) found = row;
                    if (app.Status == "重复启动" || app.Status == "目标丢失") row.Cells[2].Style.ForeColor = Color.FromArgb(153, 66, 20);
                }
                grid.ClearSelection();
                if (found != null) { grid.CurrentCell = found.Cells[1]; found.Selected = true; }
                else if (grid.Rows.Count > 0) { grid.CurrentCell = grid.Rows[0].Cells[1]; grid.Rows[0].Selected = true; }
                if (view == View.Startup) totals.Text = visible.Count + " 个应用，" + visible.Count(x => x.EnabledCount > 0) + " 个会随登录启动";
                if (view == View.Installed) totals.Text = visible.Count + " 个应用";
                if (view == View.Pending) totals.Text = visible.Count == 0 ? "没有待处理的应用启动项" : visible.Count + " 项待核对";
                if (view == View.Recovery) totals.Text = visible.Count + " 条可恢复的修改记录";
                if (view == View.Diagnostics) totals.Text = visible.Count + " 项系统诊断记录";
                if (query.Length != 0) totals.Text = "全局搜索 · " + visible.Count + " 项结果";
            } finally {
                grid.ResumeLayout();
                filling = false;
            }
            var rowApp = grid.CurrentRow == null ? null : grid.CurrentRow.Tag as App;
                        if (fromRefresh || rowApp == null || selected == null || selected.Id != rowApp.Id) ShowSelection();
            RequestIcons();
        }
        private async void RequestIcons() {
            if (iconsRunning || filling || IsDisposed || grid.Rows.Count == 0 || !IsHandleCreated) return;
            int first = Math.Max(0, grid.FirstDisplayedScrollingRowIndex);
            int count = Math.Min(grid.Rows.Count - first, Math.Max(14, grid.DisplayedRowCount(false) + 10));
            var candidates = grid.Rows.Cast<DataGridViewRow>().Skip(first).Take(count)
                .Select(row => ((App)row.Tag).IconLocation)
                .Where(path => !String.IsNullOrEmpty(path) && !appIcons.ContainsKey(path))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (candidates.Length == 0) return;
            iconsRunning = true;
            try {
                var images = await Task.Run(() => candidates.ToDictionary(path => path, path => AppImages.Load(path, D(43)), StringComparer.OrdinalIgnoreCase));
                if (IsDisposed || Disposing) {
                    foreach (var image in images.Values) if (image != null) image.Dispose();
                    return;
                }
                foreach (var image in images) appIcons[image.Key] = image.Value;
                foreach (DataGridViewRow row in grid.Rows) {
                    var app = row.Tag as App;
                    Bitmap image;
                    if (app != null && !String.IsNullOrEmpty(app.IconLocation) &&
                        images.TryGetValue(app.IconLocation, out image) && image != null) row.Cells[0].Value = image;
                }
                UpdateSelectedIcon();
            } finally { iconsRunning = false; }
            if (!IsDisposed && !Disposing) RequestIcons();
        }
        private void UpdateSelectedIcon() {
            Bitmap image;
            selectedIcon.Image = selected != null && !String.IsNullOrEmpty(selected.IconLocation) &&
                appIcons.TryGetValue(selected.IconLocation, out image) && image != null ? image : fallbackIcon;
        }
        private IEnumerable<App> SortApps(IEnumerable<App> apps) {
            if (orderColumn == 2) {
                return (descending ? apps.OrderByDescending(StatusRank) : apps.OrderBy(StatusRank))
                    .ThenBy(x => x.IsTechnical)
                    .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase);
            }
            return (descending ? apps.OrderByDescending(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                : apps.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)).ThenBy(x => x.IsTechnical);
        }
        private static int StatusRank(App app) {
            string value = app.Status;
            if (value == "登录时启动" || value == "开机时启动" || value == "登录时运行一次") return 0;
            if (value.StartsWith("延迟 ", StringComparison.Ordinal)) return 1;
            if (value == "空闲时启动") return 2;
            if (value == "已关闭") return 3;
            if (value == "未设置") return 4;
            if (value == "重复启动") return 5;
            if (value == "目标丢失") return 6;
            return value == "已清理" ? 8 : 7;
        }
        private void SortBy(int column) {
            if (column != 1 && column != 2) return;
            descending = orderColumn == column && !descending;
            orderColumn = column;
            Populate(false);
        }
        private void ResetDetails() {
            title.Text = view == View.Pending && search.TextLength == 0 ? "没有待处理的启动项" : "选择一个应用";
            currentState.Text = "";
            detailHint.Text = "";
            detailsTooltip.SetToolTip(title, null);
            launchArguments = launchFolder = originalArguments = originalFolder = "";
            selectedMode = originalMode = originalSeconds = 0;
            unit.SelectedIndex = 0;
            duration.Value = 60;
            UpdateSelectedIcon();
        }
        private void ShowSelection() {
            selected = grid.CurrentRow == null ? null : grid.CurrentRow.Tag as App;
            loadingDetail = true;
            try {
                if (selected == null) { ResetDetails(); return; }
                title.Text = selected.Name;
                detailsTooltip.SetToolTip(title, selected.Name);
                currentState.Text = selected.RecoveryOnly ? "已清理 · 可恢复" : selected.Status;
                bool warning = selected.Missing || selected.NeedsAttention;
                currentState.BackColor = warning ? Color.FromArgb(255, 240, 223)
                    : selected.EnabledCount != 0 ? Color.FromArgb(228, 243, 237) : Surface;
                currentState.ForeColor = warning ? Color.FromArgb(142, 75, 27)
                    : selected.EnabledCount != 0 ? Color.FromArgb(28, 104, 72) : Muted;
                detailHint.Text = DescribeSelection(selected);
                UpdateSelectedIcon();
                var active = selected.Entries.FirstOrDefault(x => x.Enabled && !x.Catalog);
                launchArguments = originalArguments = (active == null ? selected.Arguments : active.Arguments) ?? "";
                launchFolder = originalFolder = (active == null ? selected.WorkingDirectory : active.WorkingDirectory) ?? "";
                duration.Value = 60;
                unit.SelectedIndex = 0;
                selectedMode = 0;
                if (active != null) {
                    if (active.Status == "空闲时启动") selectedMode = 3;
                    else if (!String.IsNullOrEmpty(active.Status) && active.Status.StartsWith("延迟 ", StringComparison.Ordinal)) {
                        int delay;
                        Int32.TryParse(active.Status.Split(' ')[1], out delay);
                        if (delay >= 60 && delay % 60 == 0) {
                            unit.SelectedIndex = 1;
                            duration.Value = Math.Min(duration.Maximum, Math.Max(1, delay / 60));
                        } else duration.Value = Math.Min(duration.Maximum, Math.Max(1, delay));
                        selectedMode = 2;
                    } else selectedMode = 1;
                }
                originalMode = selectedMode;
                originalSeconds = DelaySeconds();
            } finally { loadingDetail = false; ControlsState(); }
        }
        private int DelaySeconds() {
            return selectedMode == 2 ? (int)duration.Value * (unit.SelectedIndex == 1 ? 60 : 1) : 0;
        }
        private void SetMode(int mode) {
            selectedMode = mode;
            ControlsState();
        }
        private bool Changed() {
            return selectedMode != originalMode || DelaySeconds() != originalSeconds ||
                (selectedMode != 0 && (launchArguments != originalArguments || launchFolder != originalFolder));
        }
        private static string SourceText(Entry x) {
            return x.Source + (x.Catalog ? "" : "  ·  " + (x.Missing ? "目标丢失" : x.Status)) +
                (x.System ? "  ·  只读" : "") + Environment.NewLine + (x.Location ?? "") +
                (String.IsNullOrEmpty(x.LastResult) ? "" : Environment.NewLine + "上次运行：" + x.LastResult);
        }
        private static string DescribeSelection(App app) {
            if (app.RecoveryOnly) return "启动入口已经移除。需要时可恢复原设置。";
            if (app.Missing) return app.Entries.Any(x => x.Cleanable)
                ? "找不到程序文件，可以清理这条启动记录。"
                : "找不到程序文件，此启动来源仅供查看。";
            if (app.EnabledCount > 1) return "检测到多个启动入口。可查看来源，避免重复启动。";
            if (app.IsTechnical) return "系统组件，仅供诊断。";
            if (app.HasWindowsStartupSwitch) return "此应用的启动开关由 Windows 管理。点击下方按钮前往设置。";
            if (app.Entries.Any(x => x.PolicyLocked)) return "此应用的启动状态由 Windows 策略管理。";
            if (app.Entries.Any(x => x.Enabled && !x.Writable && !x.Catalog)) return "此启动项由原应用管理。";
            if (!app.CanEdit) return "没有找到可直接管理的程序文件。";
            return "";
        }
        private void DetailRow(int row, bool visible, int height) {
            pane.RowStyles[row].Height = visible ? D(height) : 0;
            var control = pane.GetControlFromPosition(0, row);
            if (control != null) control.Visible = visible;
        }
        private void ControlsState() {
            bool has = selected != null;
            bool ruleArea = has && selected.CanEdit && !selected.Missing && (search.TextLength > 0 || (view != View.Recovery && view != View.Diagnostics));
            bool editable = !busy && ruleArea;
            bool canClean = has && selected.Entries.Any(x => x.Cleanable);
            bool canRestore = has && selected.CanRestore && (view == View.Recovery || selected.RecoveryOnly);
            bool packaged = has && selected.HasWindowsStartupSwitch;
            bool showRule = ruleArea || canClean || canRestore || packaged;
            pane.SuspendLayout();
            try {
                currentState.Visible = has;
                selectedIcon.Visible = has;
                DetailRow(1, has && detailHint.Text.Length != 0, 45);
                DetailRow(2, ruleArea, 32);
                DetailRow(3, ruleArea, PolicyAreaHeight);
                DetailRow(4, ruleArea && selectedMode == 2, 43);
                DetailRow(5, showRule, 52);
                DetailRow(6, has, 35);
                for (int i = 0; i < modeButtons.Count; i++) {
                    modeButtons[i].Checked = i == selectedMode;
                    modeButtons[i].Enabled = editable;
                }
                duration.Enabled = unit.Enabled = editable;
                save.Visible = ruleArea;
                save.Enabled = editable && Changed();
                save.BackColor = save.Enabled ? Accent : Surface;
                test.Visible = ruleArea;
                test.Enabled = editable;
                restore.Visible = canRestore;
                restore.Enabled = !busy && canRestore;
                clear.Visible = canClean;
                clear.Enabled = !busy && canClean;
                windowsSettings.Visible = packaged;
                windowsSettings.Enabled = !busy && packaged;
                windowsSettings.Text = has && selected.EnabledCount == 0 ? "去 Windows 开启" : "打开 Windows 启动设置";
                detailsToggle.Enabled = !busy && has;
                pane.Height = pane.Padding.Vertical + D(2) + pane.RowStyles.Cast<RowStyle>().Sum(row => (int)row.Height);
                detailsHost.AutoScrollMinSize = new Size(0, pane.Height);
            } finally { pane.ResumeLayout(true); }
            undo.Enabled = !busy && !String.IsNullOrEmpty(inventory.LastEdit);
            refresh.Enabled = add.Enabled = !busy;
            UseWaitCursor = busy;
        }
        private void OpenWindowsSettings() {
            try {
                refreshOnReturn = true;
                Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true });
            } catch (Exception ex) {
                refreshOnReturn = false;
                MessageBox.Show(this, ex.Message, "无法打开 Windows 启动设置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        private void ShowAdvanced() {
            var app = selected;
            if (app == null) return;
            bool editable = app.CanEdit && !app.Missing && view != View.Recovery;
            using (var dialog = new Form { Text = app.Name + " · 启动来源与参数", Font = Font, StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(D(610), D(editable ? 430 : 340)), MinimumSize = new Size(D(420), D(275)),
                AutoScaleMode = AutoScaleMode.None, BackColor = Surface, ShowIcon = false, ShowInTaskbar = false }) {
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = Pad(17), ColumnCount = 1 };
                dialog.Controls.Add(layout);
                int row = 0;
                Action<string, string, bool> addField = (label, value, readOnly) => {
                    layout.RowStyles.Add(new RowStyle(SizeType.Absolute, D(22)));
                    layout.Controls.Add(Caption(label), 0, row++);
                    layout.RowStyles.Add(new RowStyle(SizeType.Absolute, D(31)));
                    layout.Controls.Add(new TextBox { Text = value ?? "", ReadOnly = readOnly, Dock = DockStyle.Fill, Margin = Pad(0) }, 0, row++);
                };
                addField("程序路径", app.Executable, true);
                TextBox parameters = null, work = null;
                if (editable) {
                    addField("启动参数", launchArguments, false);
                    parameters = (TextBox)layout.GetControlFromPosition(0, row - 1);
                    addField("工作目录", launchFolder, false);
                    work = (TextBox)layout.GetControlFromPosition(0, row - 1);
                }
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, D(24)));
                layout.Controls.Add(Caption("启动来源"), 0, row++);
                string information = app.Entries.Count == 0 ? "Windows 当前没有此应用的启动入口。"
                    : String.Join(Environment.NewLine + Environment.NewLine, app.Entries.Select(SourceText));
                if (!String.IsNullOrEmpty(app.LastChange)) information = "最近修改：" + app.LastChange + Environment.NewLine + Environment.NewLine + information;
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                layout.Controls.Add(new TextBox { Text = information, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
                    Dock = DockStyle.Fill, BackColor = Color.White, Margin = Pad(0), AccessibleName = "启动来源详情" }, 0, row++);
                var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Padding = Pad(0, 7, 0, 0), Margin = Pad(0) };
                var close = MakeButton("关闭", false, 72);
                close.DialogResult = DialogResult.Cancel;
                dialog.CancelButton = close;
                actions.Controls.Add(close);
                if (editable) {
                    var apply = MakeButton("应用到表单", true, 108);
                    apply.DialogResult = DialogResult.OK;
                    dialog.AcceptButton = apply;
                    actions.Controls.Add(apply);
                }
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, D(44)));
                layout.Controls.Add(actions, 0, row);
                if (dialog.ShowDialog(this) == DialogResult.OK && parameters != null && work != null) {
                    launchArguments = parameters.Text;
                    launchFolder = work.Text.Trim();
                    ControlsState();
                }
            }
        }
        private void AddProgram() {
            using (var picker = new OpenFileDialog { Title = "选择要管理的程序", Filter = "Windows 程序 (*.exe)|*.exe", CheckFileExists = true }) {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                string exe = picker.FileName, id = Engine.AppId(exe);
                if (!inventory.Apps.Any(x => x.Id == id) && !manual.Any(x => x.Id == id))
                    manual.Add(new App { Id = id, Name = Path.GetFileNameWithoutExtension(exe), Executable = exe });
                search.Clear();
                ChangeView(View.Installed);
                Populate(true, id);
                if (selected != null && selected.Id == id && selected.EnabledCount == 0) SetMode(1);
                footer.Text = "选择自启动策略，再点击「保存自启动策略」";
            }
        }
        private Rule InputRule() {
            return new Rule {
                Executable = selected.Executable, Arguments = launchArguments, WorkingDirectory = launchFolder,
                Mode = new[] { "off", "now", "delay", "idle" }[selectedMode],
                Seconds = DelaySeconds()
            };
        }
        private async Task SaveRule() {
            if (!save.Enabled) return;
            var app = selected;
            var rule = InputRule();
            await Execute(engine => engine.SetRule(app, rule), app.Name + " 的启动规则已保存", app.Id);
        }
        private async Task Undo() {
            if (!undo.Enabled) return;
            var id = selected == null ? null : selected.Id;
            if (MessageBox.Show(this, "撤销这次修改？" + Environment.NewLine + inventory.LastEdit,
                "撤销修改", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            await Execute(engine => engine.Undo(), "已撤销上次修改", id);
        }
        private async Task Restore() {
            if (!restore.Enabled) return;
            var app = selected;
            string message = app.RecoveryOnly
                ? app.Name + " 的程序文件已找不到。恢复会重新加入原来的失效启动入口。继续吗？"
                : "恢复 " + app.Name + " 首次修改前的启动设置？";
            if (MessageBox.Show(this, message,
                "恢复原设置", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            await Execute(engine => engine.Restore(app), app.Name + " 的原启动设置已恢复", app.Id);
        }
        private async Task Cleanup() {
            if (!clear.Enabled) return;
            var app = selected;
            var broken = app.Entries.Where(x => x.Cleanable).Select(x => x.Source + " · " + x.Location);
            if (MessageBox.Show(this, "清理以下失效启动入口？" + Environment.NewLine + String.Join(Environment.NewLine, broken),
                "清理失效入口", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            await Execute(engine => engine.Cleanup(app), "已清理 " + app.Name + " 的失效入口", app.Id);
        }
        private async Task TestProgram() {
            if (!test.Enabled) return;
            var config = InputRule();
            try {
                await Task.Run(() => new Engine(data).TestLaunch(config));
                footer.Text = "已请求启动 " + Path.GetFileName(config.Executable);
            } catch (Exception ex) {
                MessageBox.Show(this, ex.Message, "测试启动失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
