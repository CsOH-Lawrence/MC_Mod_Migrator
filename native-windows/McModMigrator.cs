using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Drawing;
using System.Drawing.Drawing2D;

[assembly: System.Reflection.AssemblyVersion("0.2.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("0.2.0.0")]

class BufferedPanel : TableLayoutPanel {
  public BufferedPanel() { DoubleBuffered = true; BackColor = Color.Transparent; }
}
class GlassCard : BufferedPanel {
  protected override void OnPaintBackground(PaintEventArgs e) {
    base.OnPaintBackground(e);
    if (Width < 3 || Height < 3) return;
    var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
    using (var shape = DarkSelect.Rounded(bounds, 14))
    using (var fill = new LinearGradientBrush(bounds, Color.FromArgb(230, 54, 47, 64), Color.FromArgb(238, 35, 32, 47), 12f))
    using (var rim = new Pen(Color.FromArgb(68, 225, 205, 221))) {
      e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
      e.Graphics.FillPath(fill, shape); e.Graphics.DrawPath(rim, shape);
    }
  }
}
class GlassProgressBar : Control {
  public int Value;
  public GlassProgressBar() { DoubleBuffered = true; }
  protected override void OnPaint(PaintEventArgs e) {
    e.Graphics.Clear(Color.FromArgb(67, 62, 79));
    using (var b = new SolidBrush(Color.FromArgb(255, 188, 146))) e.Graphics.FillRectangle(b, 0, 0, Width * Value / 100, Height);
  }
}
class MainForm : Form {
  readonly HintTextBox source = new HintTextBox(), target = new HintTextBox();
  readonly RichTextBox log = new RichTextBox();
  readonly DarkSelect version = new DarkSelect(), loader = new DarkSelect();
  readonly CheckBox risk = new CheckBox { Text = "允许同分支补丁版（有兼容风险）", AutoSize = true };
  readonly CheckBox configs = new CheckBox { Text = "保留配置 / 快捷键（先备份）", AutoSize = true, Checked = true };
  readonly DataGridView grid = new DataGridView();
  readonly Label emptyState = new Label();
  readonly Button scan = new Button(), migrate = new Button();
  readonly Label status = new Label(), count = new Label(), logPathLabel = new Label();
  readonly GlassProgressBar progress = new GlassProgressBar();
  readonly SplitContainer split = new SplitContainer();
  readonly MigrationCore core = new MigrationCore();
  readonly List<Control> inputs = new List<Control>();
  readonly ToolTip tips = new ToolTip();
  List<ModInfo> mods = new List<ModInfo>();
  bool busy, scanned;
  StreamWriter journal;
  string logPath = "";
  Bitmap backdrop;
  static readonly Color Surface = Color.FromArgb(35, 33, 47), Muted = Color.FromArgb(207, 201, 220), Accent = Color.FromArgb(255, 188, 146);
  static readonly Color FieldColor = Color.FromArgb(57, 53, 72);

  public MainForm() : this(true) { }
  internal MainForm(bool refreshVersionsOnShown) {
    SuspendLayout();
    Text = "MC Mod Migrator · v0.2.0";
    AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
    ClientSize = new Size(1120, 860); MinimumSize = new Size(720, 520);
    AutoScroll = true;
    Font = new Font("Microsoft YaHei UI", 10); ForeColor = Color.FromArgb(240, 244, 255); BackColor = Color.FromArgb(18, 25, 41);
    DoubleBuffered = true; SetStyle(ControlStyles.ResizeRedraw, true);
    string background = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Background.jpg");
    try { if (File.Exists(background)) using (var original = Image.FromFile(background)) BackgroundImage = new Bitmap(original); }
    catch { /* A bad custom background must not prevent starting. */ }
    var root = new BufferedPanel { Dock = DockStyle.Fill, Padding = new Padding(28, 18, 28, 18), ColumnCount = 1, RowCount = 5, BackColor = Color.Transparent };
    // Keep the workspace usable at high DPI on small displays. The outer
    // form scrolls whenever the scaled content cannot fit in its viewport.
    root.MinimumSize = new Size(900, 690);
    root.SizeChanged += delegate { if (AutoScrollMinSize != root.MinimumSize) AutoScrollMinSize = root.MinimumSize; };
    AutoScrollMinSize = root.MinimumSize;
    foreach (int h in new[] { 94, 98, 122 }) root.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
    root.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 60)); Controls.Add(root);
    var heading = new BufferedPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
    heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 48)); heading.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
    heading.Controls.Add(new Label { Text = "模组迁移", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.Transparent, Font = new Font(Font.FontFamily, 23, FontStyle.Bold), Margin = Padding.Empty }, 0, 0);
    heading.Controls.Add(new Label { Text = "选择两个实例的 mods 文件夹，再指定目标版本。", AutoSize = true, BackColor = Color.Transparent, ForeColor = Color.FromArgb(238,232,243), Margin = new Padding(1, 2, 0, 0) }, 0, 1);
    root.Controls.Add(heading, 0, 0);
    var paths = new BufferedPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
    paths.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); paths.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
    paths.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
    paths.Controls.Add(PathRow("来源 mods 文件夹", source, true), 0, 0);
    paths.Controls.Add(PathRow("目标 mods 文件夹", target, false), 1, 0); root.Controls.Add(paths, 0, 1);

    var options = new GlassCard { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2, Margin = new Padding(0, 2, 0, 12), Padding = new Padding(16, 8, 16, 6) };
    options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 53)); options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 47)); options.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 116));
    options.RowStyles.Add(new RowStyle(SizeType.Absolute, 64)); options.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
    version.Items.AddRange(MigrationCore.BundledReleases());
    version.AccessibleName = "目标 Minecraft 版本（可手动输入）";
    version.Hint = "选择或输入版本号";
    loader.Editable = false; loader.Items.AddRange(new string[] { "fabric", "forge", "neoforge", "quilt" }); loader.SelectedIndex = -1;
    loader.AccessibleName = "目标加载器";
    loader.Hint = "选择加载器";
    options.Controls.Add(Field("目标版本（也可以自己输入版本号）", version), 0, 0);
    options.Controls.Add(Field("目标加载器", loader), 1, 0);
    StyleButton(scan, "重新读取", false); scan.Dock = DockStyle.Fill; scan.Margin = new Padding(0, 25, 0, 2); scan.Click += async delegate { await Scan(); }; options.Controls.Add(scan, 2, 0);
    risk.ForeColor = Muted; configs.ForeColor = Muted; risk.BackColor = configs.BackColor = Color.Transparent;
    risk.Margin = configs.Margin = new Padding(1, 3, 0, 0); risk.Anchor = configs.Anchor = AnchorStyles.Left;
    options.Controls.Add(risk, 0, 1); options.Controls.Add(configs, 1, 1); options.SetColumnSpan(configs, 2);
    inputs.AddRange(new Control[] { version, loader, risk, configs, scan }); root.Controls.Add(options, 0, 2);
    split.Dock = DockStyle.Fill; split.Orientation = Orientation.Horizontal; split.BackColor = Color.FromArgb(63, 57, 76);
    split.SplitterWidth = 8; split.Margin = Padding.Empty; Round(split, 14);
    split.Paint += delegate(object sender, PaintEventArgs e) {
      var grip = split.SplitterRectangle;
      using (var pen = new Pen(Muted, 2)) { pen.StartCap = pen.EndCap = LineCap.Round; e.Graphics.DrawLine(pen, grip.Width / 2 - 13, grip.Top + grip.Height / 2, grip.Width / 2 + 13, grip.Top + grip.Height / 2); }
    };
    var top = new BufferedPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Surface, Padding = new Padding(10, 0, 10, 4) };
    top.RowStyles.Add(new RowStyle(SizeType.Absolute, 39)); top.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
    count.Text = "模组清单"; count.Dock = DockStyle.Fill; count.TextAlign = ContentAlignment.MiddleLeft; count.Padding = new Padding(2, 0, 0, 0); count.ForeColor = ForeColor; count.Font = new Font(Font, FontStyle.Bold); top.Controls.Add(count, 0, 0); top.Controls.Add(BuildGrid(), 0, 1); split.Panel1.Controls.Add(top);
    var bottom = new BufferedPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Surface, Padding = new Padding(12, 7, 12, 8) };
    bottom.RowStyles.Add(new RowStyle(SizeType.Absolute, 38)); bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
    var logHeading = new BufferedPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
    logHeading.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
    logHeading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); logHeading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 98));
    logPathLabel.Text = "运行日志"; logPathLabel.Dock = DockStyle.Fill; logPathLabel.AutoEllipsis = true; logPathLabel.ForeColor = ForeColor; logPathLabel.Font = new Font(Font, FontStyle.Bold); logPathLabel.TextAlign = ContentAlignment.MiddleLeft;
    tips.SetToolTip(logPathLabel, "拖动上方分隔条可调整日志高度");
    var copy = new Button(); StyleButton(copy, "复制日志", false); copy.Dock = DockStyle.Fill; copy.Margin = Padding.Empty;
    copy.Click += delegate { if (log.TextLength > 0) { try { Clipboard.SetText(log.Text); } catch (Exception ex) { Notice(ex.Message); } } };
    logHeading.Controls.Add(logPathLabel, 0, 0); logHeading.Controls.Add(copy, 1, 0); bottom.Controls.Add(logHeading, 0, 0);
    log.Multiline = true; log.ReadOnly = true; log.ScrollBars = RichTextBoxScrollBars.Vertical; log.WordWrap = true; log.DetectUrls = false; log.BorderStyle = BorderStyle.None; log.Dock = DockStyle.Fill; log.BackColor = Surface; log.ForeColor = Muted; log.Font = new Font("Microsoft YaHei UI", 9); log.Margin = new Padding(4, 6, 4, 2);
    bottom.Controls.Add(log, 0, 1); split.Panel2.Controls.Add(bottom); root.Controls.Add(split, 0, 3);
    var footer = new BufferedPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = new Padding(0, 12, 0, 0) };
    footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 154));
    footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 5));
    status.Text = "准备就绪 · 请选择来源、目标、版本和加载器"; status.Dock = DockStyle.Fill; status.AutoEllipsis = true; status.ForeColor = Muted; status.TextAlign = ContentAlignment.MiddleLeft;
    progress.Dock = DockStyle.Fill; progress.Margin = new Padding(0, 0, 18, 0);
    StyleButton(migrate, "开始迁移  →", true); migrate.Dock = DockStyle.Fill; migrate.Margin = Padding.Empty; migrate.Enabled = false; migrate.Click += async delegate { await Migrate(); };
    footer.Controls.Add(status, 0, 0); footer.Controls.Add(progress, 0, 1); footer.Controls.Add(migrate, 1, 0); footer.SetRowSpan(migrate, 2); root.Controls.Add(footer, 0, 4);
    version.TextChanged += delegate { UpdateAction(); }; loader.SelectedIndexChanged += delegate { UpdateAction(); };
    source.TextChanged += delegate { if (!busy) { scanned = false; mods.Clear(); grid.Rows.Clear(); emptyState.Text = String.IsNullOrWhiteSpace(source.Text) ? "选择来源文件夹后，在这里勾选要迁移的模组。" : "点击「重新读取」加载此路径中的模组。"; count.Text = "模组清单"; UpdateAction(); } };
    target.TextChanged += delegate { UpdateAction(); };
    bool positioning = false, positioned = false;
    Action arrangePanes = delegate {
      if (positioning) return;
      int usable = split.ClientSize.Height - split.SplitterWidth;
      int listMin = (int)Math.Ceiling(top.RowStyles[0].Height) + grid.ColumnHeadersHeight + grid.RowTemplate.Height + top.Padding.Vertical + grid.Margin.Vertical;
      int logMin = (int)Math.Ceiling(bottom.RowStyles[0].Height) + bottom.Padding.Vertical + log.Margin.Vertical + 3 * log.Font.Height;
      // During autoscaling, parent and child sizes may arrive in different passes.
      if (usable < listMin + logMin) return;
      positioning = true;
      try {
        if (split.Panel1MinSize != listMin) split.Panel1MinSize = listMin;
        if (split.Panel2MinSize != logMin) split.Panel2MinSize = logMin;
        int desired = positioned ? split.SplitterDistance : usable * 55 / 100;
        int distance = Math.Max(listMin, Math.Min(usable - logMin, desired));
        if (split.SplitterDistance != distance) split.SplitterDistance = distance;
        positioned = true;
      } finally { positioning = false; }
    };
    split.Layout += delegate { arrangePanes(); };
    Shown += async delegate {
      positioned = false; arrangePanes();
      if (!refreshVersionsOnShown) return;
      try { var values = await core.Releases(); if (IsDisposed) return; string text = version.Text; version.BeginUpdate(); version.Items.Clear(); version.Items.AddRange(values.ToArray()); version.Text = text; version.EndUpdate(); Write("已更新正式版清单；未自动选择版本或加载器。"); }
      catch (Exception ex) { if (!IsDisposed) Write("版本清单更新失败，仍可手动输入。原因：" + ex.Message); }
    };
    FormClosing += delegate(object sender, FormClosingEventArgs e) { if (busy) { e.Cancel = true; Notice("迁移或扫描正在进行，请等待结束后关闭，避免写入中断。"); } };
    FormClosed += delegate { if (journal != null) journal.Dispose(); core.Dispose(); tips.Dispose(); if (backdrop != null) backdrop.Dispose(); if (BackgroundImage != null) BackgroundImage.Dispose(); };
    ResumeLayout(true);
  }
  protected override void OnPaintBackground(PaintEventArgs e) {
    if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
    if (backdrop == null || backdrop.Size != ClientSize) {
      if (backdrop != null) backdrop.Dispose();
      backdrop = new Bitmap(ClientSize.Width, ClientSize.Height);
      using (var g = Graphics.FromImage(backdrop)) {
        g.Clear(BackColor);
        if (BackgroundImage != null) {
          float scale = Math.Max((float)Width / BackgroundImage.Width, (float)Height / BackgroundImage.Height);
          float w = BackgroundImage.Width * scale, h = BackgroundImage.Height * scale;
          g.InterpolationMode = InterpolationMode.HighQualityBicubic;
          g.DrawImage(BackgroundImage, (ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, w, h);
        }
        using (var shade = new LinearGradientBrush(ClientRectangle, Color.FromArgb(178, 23, 19, 34), Color.FromArgb(100, 23, 19, 34), 26f)) g.FillRectangle(shade, ClientRectangle);
      }
    }
    e.Graphics.DrawImageUnscaled(backdrop, 0, 0);
  }
  Control Field(string title, DarkSelect box) {
    var panel = new BufferedPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Margin = new Padding(0, 0, 16, 0) };
    panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
    panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 25)); panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
    panel.Controls.Add(new Label { Text = title, Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = Muted, Font = new Font(Font.FontFamily, 9), Margin = Padding.Empty }, 0, 0);
    box.Dock = DockStyle.Fill; box.ForeColor = ForeColor; box.Margin = new Padding(0, 0, 4, 2);
    panel.Controls.Add(box, 0, 1); return panel;
  }
  Control PathRow(string title, HintTextBox box, bool isSource) {
    var row = new GlassCard { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = new Padding(16, 9, 16, 12), Margin = isSource ? new Padding(0, 0, 5, 6) : new Padding(5, 0, 0, 6) };
    row.RowStyles.Add(new RowStyle(SizeType.Absolute, 29)); row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
    row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 94));
    var caption = new Label { Text = title, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty, Font = new Font(Font, FontStyle.Bold) };
    row.Controls.Add(caption, 0, 0); row.SetColumnSpan(caption, 2);
    var host = new Panel { Dock = DockStyle.Fill, BackColor = FieldColor, Margin = new Padding(0, 2, 8, 0) };
    Round(host, 9); box.BorderStyle = BorderStyle.None; box.BackColor = host.BackColor; box.ForeColor = ForeColor; host.Controls.Add(box);
    host.Layout += delegate { int inset = Math.Max(10, box.Font.Height / 2); box.SetBounds(inset, Math.Max(0, (host.Height - box.PreferredHeight) / 2), Math.Max(1, host.Width - inset * 2), box.PreferredHeight); };
    box.AccessibleName = title; box.Hint = isSource ? "选择来源文件夹，或粘贴路径" : "选择目标文件夹，或粘贴路径"; row.Controls.Add(host, 0, 1);
    var browse = new Button(); StyleButton(browse, "浏览…", false); browse.Dock = DockStyle.Fill; browse.Margin = new Padding(0, 2, 0, 0); browse.AccessibleName = "浏览" + title;
    browse.Click += async delegate {
      using (var dialog = new FolderBrowserDialog { Description = isSource ? "选择来源 mods 文件夹" : "选择目标 mods 文件夹", ShowNewFolderButton = true, SelectedPath = Directory.Exists(box.Text) ? box.Text : "" }) {
        if (dialog.ShowDialog(this) != DialogResult.OK) return; box.Text = dialog.SelectedPath;
      }
      if (isSource) await Scan();
    };
    tips.SetToolTip(box, "选择 Minecraft 实例中的 mods 文件夹，也可以粘贴完整路径");
    row.Controls.Add(browse, 1, 1); inputs.Add(box); inputs.Add(browse); return row;
  }
  Control BuildGrid() {
    grid.Dock = DockStyle.Fill; grid.BackgroundColor = Surface; grid.BorderStyle = BorderStyle.None; grid.AutoGenerateColumns = false;
    grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows = false; grid.RowHeadersVisible = false;
    grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal; grid.GridColor = Color.FromArgb(55, 51, 68); grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
    grid.EnableHeadersVisualStyles = false; grid.ColumnHeadersHeight = 36; grid.RowTemplate.Height = 34; grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
    grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Color.FromArgb(47, 44, 60), ForeColor = Muted, Padding = new Padding(5, 0, 0, 0), WrapMode = DataGridViewTriState.False };
    grid.DefaultCellStyle = new DataGridViewCellStyle { BackColor = Surface, ForeColor = ForeColor, SelectionBackColor = Color.FromArgb(75, 60, 83), SelectionForeColor = Color.White, Padding = new Padding(5, 0, 5, 0) };
    grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(39, 37, 52);
    grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Move", HeaderText = "迁移", Width = 64, Resizable = DataGridViewTriState.False });
    foreach (string title in new[] { "模组", "内部 ID", "原版本", "状态" }) grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 95, FillWeight = title == "状态" ? 130 : 100 });
    grid.CurrentCellDirtyStateChanged += delegate { if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
    grid.CellValueChanged += delegate(object sender, DataGridViewCellEventArgs e) {
      if (e.ColumnIndex == 0 && e.RowIndex >= 0 && scanned && !busy) {
        var row = grid.Rows[e.RowIndex]; var selected = row.Tag as ModInfo;
        if (selected != null && Convert.ToBoolean(row.Cells[0].Value)) {
          foreach (DataGridViewRow other in grid.Rows) {
            var peer = other.Tag as ModInfo;
            if (other != row && peer != null && peer.Id == selected.Id && Convert.ToBoolean(other.Cells[0].Value)) other.Cells[0].Value = false;
          }
        }
      }
      UpdateAction();
    };
    var content = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Margin = Padding.Empty };
    emptyState.Text = "选择来源文件夹后，在这里勾选要迁移的模组。";
    emptyState.Dock = DockStyle.Fill; emptyState.TextAlign = ContentAlignment.MiddleCenter;
    emptyState.ForeColor = Muted; emptyState.BackColor = Surface;
    content.Controls.Add(grid); content.Controls.Add(emptyState); emptyState.BringToFront();
    grid.RowsAdded += delegate { emptyState.Visible = grid.Rows.Count == 0; };
    grid.RowsRemoved += delegate { emptyState.Visible = grid.Rows.Count == 0; };
    return content;
  }
  void StyleButton(Button b, string text, bool primary) {
    b.Text = text; b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0; b.BackColor = primary ? Accent : Color.FromArgb(76, 68, 88); b.ForeColor = primary ? Color.FromArgb(33, 26, 31) : Color.White;
    b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(255, 205, 174) : Color.FromArgb(93, 81, 103);
    b.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(241, 165, 118) : Color.FromArgb(64, 57, 77);
    b.Cursor = Cursors.Hand; Round(b, 10);
    if (primary) b.EnabledChanged += delegate { b.BackColor = b.Enabled ? Accent : Color.FromArgb(81, 73, 84); };
  }
  void Round(Control c, int radius) {
    c.Resize += delegate {
      int d = Math.Min(radius * 2, Math.Min(c.Width, c.Height)); if (d < 2) return;
      using (var p = new GraphicsPath()) {
        p.AddArc(0, 0, d, d, 180, 90); p.AddArc(c.Width - d, 0, d, d, 270, 90); p.AddArc(c.Width - d, c.Height - d, d, d, 0, 90); p.AddArc(0, c.Height - d, d, d, 90, 90); p.CloseFigure();
        var previous = c.Region; c.Region = new Region(p); if (previous != null) previous.Dispose();
      }
    };
  }
  void Notice(string message) { MessageBox.Show(this, message, "MC Mod Migrator", MessageBoxButtons.OK, MessageBoxIcon.Information); }
  void SetBusy(bool value) { busy = value; foreach (var input in inputs) input.Enabled = !value; grid.Enabled = !value; UpdateAction(); }
  void UpdateAction() {
    migrate.Enabled = !busy && scanned && Directory.Exists(source.Text) && Directory.Exists(target.Text) && version.Text.Trim().Length > 0 && loader.SelectedIndex >= 0
      && grid.Rows.Cast<DataGridViewRow>().Any(r => Convert.ToBoolean(r.Cells[0].Value));
  }
  void Write(string message) {
    string line = DateTime.Now.ToString("HH:mm:ss") + "  " + message;
    log.AppendText(line + Environment.NewLine);
    if (journal != null) try { journal.WriteLine(line); } catch (Exception ex) { journal.Dispose(); journal = null; log.AppendText("日志写入失败：" + ex.Message + Environment.NewLine); }
  }
  void BeginLog() {
    if (journal != null) journal.Dispose(); journal = null;
    string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
    try { Directory.CreateDirectory(folder); journal = new StreamWriter(Path.Combine(folder, "migration-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".log"), false, new UTF8Encoding(true)); }
    catch { folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MC Mod Migrator", "logs"); Directory.CreateDirectory(folder); journal = new StreamWriter(Path.Combine(folder, "migration-" + Guid.NewGuid().ToString("N") + ".log"), false, new UTF8Encoding(true)); }
    journal.AutoFlush = true; logPath = ((FileStream)journal.BaseStream).Name; logPathLabel.Text = "日志 · " + logPath; tips.SetToolTip(logPathLabel, logPath); Write("日志实时保存到：" + logPath);
  }
  async Task Scan() {
    if (busy) return;
    if (!Directory.Exists(source.Text)) { Notice("请选择有效的来源 mods 文件夹。"); return; }
    SetBusy(true); scanned = false; status.Text = "正在读取 JAR 元数据…";
    string folder = Path.GetFullPath(source.Text);
    try {
      mods = await Task.Run(() => MigrationCore.Scan(folder)); grid.Rows.Clear();
      var duplicateIds = new HashSet<string>(mods.Where(m => !m.Unknown).GroupBy(m => m.Id).Where(g => g.Count() > 1).Select(g => g.Key));
      foreach (var mod in mods) {
        string note = mod.Unknown ? "未识别，已锁定" : mod.Locked ? (mod.Id == "fabric-api" ? "Fabric API · 按设置锁定" : "核心加载器 · 已锁定") : duplicateIds.Contains(mod.Id) ? "重复 ID · 请仅勾选一个" : "等待迁移";
        string displayVersion = mod.Version.Contains("${") || mod.Version.Length == 0 ? "版本未声明" : mod.Version;
        int row = grid.Rows.Add(!mod.Locked && !mod.Unknown && !duplicateIds.Contains(mod.Id), mod.Name, mod.Id, displayVersion, note); grid.Rows[row].Tag = mod; grid.Rows[row].Cells[0].ReadOnly = mod.Locked || mod.Unknown;
        foreach (DataGridViewCell cell in grid.Rows[row].Cells) cell.ToolTipText = mod.File + (mod.Unknown ? "\n" + mod.Version : "");
      }
      scanned = true; emptyState.Text = mods.Count == 0 ? "此文件夹中没有 JAR 文件。请选择含模组的 mods 文件夹。" : "选择来源文件夹后，在这里勾选要迁移的模组。";
      count.Text = "迁移清单  ·  " + mods.Count + " 个 JAR  ·  取消勾选可排除";
      Write("已读取 " + mods.Count + " 个 JAR。加载器、Fabric API 和未识别文件不自动迁移。");
      foreach (string id in duplicateIds) Write("重复 ID：" + id + "，已取消默认勾选，请只选一个来源版本；不会删除原文件。");
      Write("请在目标实例先安装匹配的加载器及 Fabric API；文件存在不代表能正常启动。"); status.Text = "读取完成 · 选择目标版本和加载器后开始";
    } catch (Exception ex) { Write("读取失败：" + ex.Message); status.Text = "读取失败"; }
    finally { SetBusy(false); }
  }
  void RowStatus(ModInfo mod, string message) {
    foreach (DataGridViewRow row in grid.Rows) if (row.Tag == mod) { row.Cells[4].Value = message; row.Cells[4].ToolTipText = message; break; }
  }
  void Step(int done, int total, string message) { progress.Value = total == 0 ? 0 : done * 100 / total; progress.Invalidate(); status.Text = message; tips.SetToolTip(status, message); }
  async Task Migrate() {
    if (busy) return; grid.EndEdit();
    string from = Path.GetFullPath(source.Text.Trim()), to = Path.GetFullPath(target.Text.Trim()), game = version.Text.Trim(), targetLoader = loader.Text;
    bool allowRisk = risk.Checked, copyConfigs = configs.Checked;
    if (MigrationCore.SamePath(from, to)) { Notice("来源与目标不能是同一个文件夹。"); return; }
    if (MigrationCore.HasLink(from) || MigrationCore.HasLink(to)) { Notice("为避免写入错误位置，请使用实际文件夹，不要使用符号链接或目录联接。"); return; }
    var selected = grid.Rows.Cast<DataGridViewRow>().Where(r => Convert.ToBoolean(r.Cells[0].Value)).Select(r => (ModInfo)r.Tag).Where(m => !m.Locked && !m.Unknown).ToList();
    if (selected.Count == 0) return;
    SetBusy(true); int done = 0, total = selected.Count * 2 + 1, downloaded = 0, reused = 0;
    string staging = Path.Combine(to, ".migrator-" + Guid.NewGuid().ToString("N"));
    var staged = new Dictionary<ModInfo, ModInfo>(); var found = new Dictionary<ModInfo, Candidate>(); var skipped = new HashSet<ModInfo>(); var temp = new Dictionary<ModInfo, string>(); var moved = new List<ModInfo>();
    var committed = new List<string>();
    try {
      BeginLog(); Write("开始迁移：" + from + " → " + to + " | " + game + " / " + targetLoader + " | 补丁风险=" + allowRisk);
      Directory.CreateDirectory(staging);
      var existing = await Task.Run(() => MigrationCore.Scan(to, targetLoader));
      foreach (var duplicate in selected.GroupBy(m => m.Id).Where(g => g.Count() > 1)) foreach (var m in duplicate) { skipped.Add(m); RowStatus(m, "来源存在重复 ID，请先清理"); Write("跳过 " + m.Name + "：来源重复 ID " + m.Id); }
      foreach (var mod in selected) {
        Step(done, total, "匹配 · " + mod.Name); RowStatus(mod, "正在匹配…");
        try {
          if (skipped.Contains(mod)) continue;
          if (MigrationCore.HashFile(Path.Combine(from, mod.File), "sha512") != mod.Hash) throw new InvalidDataException("来源文件已改变，请重新读取");
          var c = await core.Find(mod, game, targetLoader, allowRisk);
          if (c == null) throw new InvalidDataException("Modrinth 未找到已确认身份的 " + game + " / " + targetLoader + " 文件；不代表其他平台也没有");
          found[mod] = c; Write("匹配 " + mod.Name + " → " + c.Project + " " + c.Version + (c.Risk ? "【补丁风险：未声明支持精确目标版本】" : "【精确目标版本】"));
        } catch (Exception ex) { skipped.Add(mod); RowStatus(mod, "未迁移：" + ex.Message); Write("未迁移 " + mod.Name + "：" + ex.Message); }
        finally { done++; Step(done, total, "匹配 · " + mod.Name); }
      }
      foreach (var mod in selected) {
        try {
          if (skipped.Contains(mod)) continue;
          var c = found[mod]; Step(done, total, "下载并校验 · " + mod.Name); RowStatus(mod, "下载并校验…");
          var same = existing.Where(m => m.Provides.ContainsKey(mod.Id) || m.Id == mod.Id).ToList();
          if (same.Count == 1 && same[0].Hash == c.Hash) {
            reused++; moved.Add(mod); RowStatus(mod, "已存在 · 校验一致"); Write("保留已存在文件：" + same[0].File); continue;
          }
          if (same.Count > 0 || File.Exists(Path.Combine(to, c.File))) throw new IOException("目标已有同 ID 或同名文件，保留原文件；请先处理冲突");
          string stagedFile = Path.Combine(staging, Guid.NewGuid().ToString("N") + ".jar");
          await core.Download(c, stagedFile); temp[mod] = stagedFile;
          var parsed = await Task.Run(() => MigrationCore.ReadJar(stagedFile, targetLoader));
          if (!parsed.Provides.ContainsKey(mod.Id)) throw new InvalidDataException("下载文件内部 ID 与来源不符，已拒绝");
          if (parsed.Loader != targetLoader && !(targetLoader == "quilt" && parsed.Loader == "fabric")) throw new InvalidDataException("下载文件加载器不符");
          object mc; if (!c.Risk && parsed.Requires.TryGetValue("minecraft", out mc) && !MigrationCore.Satisfies(game, mc)) throw new InvalidDataException("JAR 内 Minecraft 版本约束不满足或无法安全解析");
          staged[mod] = parsed; RowStatus(mod, "校验通过 · 等待依赖检查");
        } catch (Exception ex) { skipped.Add(mod); RowStatus(mod, "未迁移：" + ex.Message); Write("未迁移 " + mod.Name + "：" + ex.Message); }
        finally { done++; Step(done, total, "校验 · " + mod.Name); }
      }
      var available = existing.Where(m => !m.Unknown && (m.Loader == targetLoader || (targetLoader == "quilt" && m.Loader == "fabric"))
        && (!m.Requires.ContainsKey("minecraft") || MigrationCore.Satisfies(game, m.Requires["minecraft"]))).ToList();
      // Compare NEW downloaded metadata, not dependencies from the source version.
      var blocked = MigrationCore.Blocked(staged.Values.ToList(), available);
      foreach (var item in staged) {
        if (blocked.ContainsKey(item.Value.Id)) { skipped.Add(item.Key); RowStatus(item.Key, "依赖不满足"); Write("跳过 " + item.Key.Name + "：" + blocked[item.Value.Id]); }
      }
      var ready = staged.Keys.Where(m => !skipped.Contains(m)).ToList();
      if (ready.GroupBy(m => found[m].File, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1)) throw new InvalidDataException("多个模组指向同一文件名，已停止写入");
      foreach (var mod in ready) {
        string destination = Path.Combine(to, found[mod].File);
        File.Move(temp[mod], destination); committed.Add(destination); moved.Add(mod); downloaded++;
        RowStatus(mod, found[mod].Risk ? "已迁移 · 补丁风险" : "已迁移 · 校验通过"); Write("已迁移 " + mod.Name + " → " + found[mod].File);
      }
      // Config failure must not roll back successfully committed JARs.
      committed.Clear();
      if (copyConfigs) try { int count = await Task.Run(() => MigrationCore.CopyConfigs(from, to, moved)); Write("配置 / 快捷键：复制 " + count + " 个文件；原配置保存在 *.migrator-backup。"); }
      catch (Exception ex) { Write("模组已写入，但配置迁移失败：" + ex.Message); }
      string summary = "完成 · 新增 " + downloaded + " · 已存在 " + reused + " · 未迁移 " + skipped.Count;
      Write(summary); Write("尚未验证游戏启动、Java / 加载器版本、冲突关系和配置格式兼容性。首次运行前请备份实例。");
      Step(total, total, summary);
      Notice(summary + "\n\n完整原因可在下方日志查看。\n日志：" + logPath);
    } catch (Exception ex) {
      foreach (string file in committed) try { File.Delete(file); } catch (Exception rollback) { Write("回滚失败，请检查 " + file + "：" + rollback.Message); }
      Write("迁移中止，当前批次新增文件已尝试回滚：" + ex.Message); status.Text = "迁移中止 · 请查看日志"; Notice(ex.Message + "\n日志：" + logPath);
    } finally {
      // This directory has a generated per-job name and contains only our staged downloads.
      try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (Exception ex) { Write("临时目录未清理：" + staging + "：" + ex.Message); }
      if (journal != null) { journal.Dispose(); journal = null; } SetBusy(false);
    }
  }
  [STAThread] static void Main() { Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false); Application.Run(new MainForm()); }
}
