using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

// Keep the hint separate from Text so empty forms remain unselected.
class HintTextBox : TextBox {
  string hint = "";
  public string Hint {
    get { return hint; }
    set { hint = value ?? ""; Invalidate(); }
  }
  protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
  protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
  protected override void WndProc(ref Message m) {
    const int Paint = 15, PrintClient = 0x318;
    base.WndProc(ref m);
    if ((m.Msg != Paint && m.Msg != PrintClient) || String.IsNullOrEmpty(hint) || TextLength != 0 || (Focused && !ReadOnly)) return;
    using (var g = m.Msg == PrintClient && m.WParam != IntPtr.Zero ? Graphics.FromHdc(m.WParam) : CreateGraphics()) {
      TextRenderer.DrawText(g, hint, Font, ClientRectangle, Color.FromArgb(194, 184, 202), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
    }
  }
}

// Native ComboBox always paints a system-coloured arrow/non-client border.
// This keeps a real text editor, with a painted, keyboard-accessible popup.
class DarkSelect : UserControl {
  readonly HintTextBox editor = new HintTextBox();
  readonly Button arrow = new ArrowButton();
  readonly ToolStripDropDown popup = new ToolStripDropDown();
  readonly ChoiceList list;
  readonly ToolStripControlHost host;
  readonly Timer animation = new Timer { Interval = 15 };
  int targetHeight, anchor;
  bool opensAbove;
  readonly System.Diagnostics.Stopwatch elapsed = new System.Diagnostics.Stopwatch();
  bool editable = true;
  public readonly List<string> Items = new List<string>();
  public event EventHandler SelectedIndexChanged;
  public string Hint { get { return editor.Hint; } set { editor.Hint = value; } }
  public bool Editable { get { return editable; } set { editable = value; editor.ReadOnly = !value; editor.Cursor = value ? Cursors.IBeam : Cursors.Hand; } }
  public int SelectedIndex {
    get { return Items.IndexOf(Text); }
    set { Text = value >= 0 && value < Items.Count ? Items[value] : ""; }
  }
  public override string Text {
    get { return editor == null ? base.Text : editor.Text; }
    set { if (editor != null) editor.Text = value ?? ""; else base.Text = value; }
  }
  public DarkSelect() {
    SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    BackColor = Color.FromArgb(57, 53, 72); ForeColor = Color.FromArgb(247, 243, 250);
    Height = 38; MinimumSize = new Size(100, 32); AccessibleRole = AccessibleRole.ComboBox;
    editor.BorderStyle = BorderStyle.None; editor.BackColor = BackColor; editor.ForeColor = ForeColor;
    editor.TabStop = true; editor.GotFocus += delegate { Invalidate(); }; editor.LostFocus += delegate { Invalidate(); };
    editor.TextChanged += delegate {
      base.OnTextChanged(EventArgs.Empty);
      if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
    };
    editor.Click += delegate { if (!Editable) Toggle(); };
    editor.KeyDown += EditorKeyDown;
    arrow.FlatStyle = FlatStyle.Flat; arrow.FlatAppearance.BorderSize = 0;
    arrow.BackColor = BackColor; arrow.ForeColor = ForeColor; arrow.Cursor = Cursors.Hand;
    arrow.TabStop = false; arrow.AccessibleName = "展开选项"; arrow.Click += delegate { Toggle(); };
    Controls.Add(editor); Controls.Add(arrow);
    list = new ChoiceList(this);
    host = new ToolStripControlHost(list) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false };
    popup.AutoSize = false; popup.Padding = Padding.Empty; popup.Margin = Padding.Empty;
    popup.BackColor = list.BackColor; popup.DropShadowEnabled = false;
    popup.Renderer = new FlatPopupRenderer(); popup.Items.Add(host);
    popup.SizeChanged += delegate {
      if (popup.Width > 20 && popup.Height > 20) using (var p = Rounded(new Rectangle(0, 0, popup.Width, popup.Height), 10)) {
        Region old = popup.Region; popup.Region = new Region(p); if (old != null) old.Dispose();
      }
    };
    popup.Closed += delegate { animation.Stop(); Invalidate(); };
    animation.Tick += delegate {
      double t = Math.Min(1, elapsed.Elapsed.TotalMilliseconds / 150.0);
      int height = Math.Max(1, (int)(targetHeight * (1 - Math.Pow(1 - t, 3))));
      popup.SetBounds(popup.Left, opensAbove ? anchor - height : anchor, popup.Width, height);
      if (t >= 1) animation.Stop();
    };
    EnabledChanged += delegate { if (!Enabled) popup.Close(); Invalidate(); };
  }
  public void BeginUpdate() { SuspendLayout(); }
  public void EndUpdate() { ResumeLayout(); Invalidate(); }
  protected override void OnFontChanged(EventArgs e) {
    base.OnFontChanged(e);
    if (editor != null) editor.Font = Font;
    if (arrow != null) arrow.Font = Font;
    PerformLayout();
  }
  protected override void OnCreateControl() {
    base.OnCreateControl(); editor.AccessibleName = AccessibleName;
  }
  protected override void OnLayout(LayoutEventArgs e) {
    base.OnLayout(e);
    if (editor == null || arrow == null) return;
    int inset = Math.Max(10, Font.Height / 2), arrowWidth = Math.Max(32, Font.Height * 2);
    editor.SetBounds(inset, Math.Max(0, (Height - editor.PreferredHeight) / 2), Math.Max(1, Width - inset - arrowWidth), editor.PreferredHeight);
    arrow.SetBounds(Width - arrowWidth - 3, 3, arrowWidth, Math.Max(1, Height - 6));
    using (var p = Rounded(new Rectangle(0, 0, Width, Height), 10)) {
      Region old = Region; Region = new Region(p); if (old != null) old.Dispose();
    }
  }
  protected override void OnPaint(PaintEventArgs e) {
    base.OnPaint(e);
    if (ContainsFocus) {
      e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
      using (var p = Rounded(new Rectangle(1, 1, Width - 3, Height - 3), 9))
      using (var pen = new Pen(Color.FromArgb(246, 177, 139))) e.Graphics.DrawPath(pen, p);
    }
  }
  internal static GraphicsPath Rounded(Rectangle bounds, int radius) {
    int d = Math.Max(1, Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height)));
    var p = new GraphicsPath();
    p.AddArc(bounds.X, bounds.Y, d, d, 180, 90); p.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
    p.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90); p.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p;
  }
  void EditorKeyDown(object sender, KeyEventArgs e) {
    if ((e.KeyCode == Keys.F4 && !e.Alt) || e.KeyCode == Keys.Down || (!Editable && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter))) {
      Open(); e.SuppressKeyPress = true;
    } else if (e.KeyCode == Keys.Escape) { popup.Close(); e.SuppressKeyPress = true; }
  }
  void Toggle() { if (popup.Visible) popup.Close(); else Open(); }
  void Open() {
    if (!Enabled || Items.Count == 0 || popup.Visible) return;
    list.Font = Font; list.Reset(SelectedIndex);
    Point below = PointToScreen(new Point(0, Height + 5)), top = PointToScreen(new Point(0, -5));
    Rectangle work = Screen.FromControl(this).WorkingArea;
    int desired = Math.Min(9, Items.Count) * list.RowHeight + 12;
    int spaceBelow = work.Bottom - below.Y, spaceAbove = top.Y - work.Top;
    opensAbove = desired > spaceBelow && spaceAbove > spaceBelow;
    int available = opensAbove ? spaceAbove : spaceBelow;
    int rows = Math.Max(1, (available - 12) / list.RowHeight);
    targetHeight = Math.Min(desired, rows * list.RowHeight + 12);
    host.Size = new Size(Width, targetHeight); list.Size = host.Size;
    bool animate = SystemInformation.IsMenuAnimationEnabled;
    popup.Size = new Size(Width, animate ? 2 : targetHeight);
    anchor = opensAbove ? top.Y : below.Y;
    Point location = new Point(Math.Max(work.Left, Math.Min(below.X, work.Right - Width)), opensAbove ? anchor - popup.Height : anchor);
    popup.Show(location); list.Focus();
    if (animate) { elapsed.Restart(); animation.Start(); }
    Invalidate();
  }
  void Commit(int index) {
    if (index >= 0 && index < Items.Count) SelectedIndex = index;
    popup.Close(); editor.Focus(); if (Editable) editor.SelectAll(); Invalidate();
  }
  protected override void Dispose(bool disposing) {
    if (disposing) { animation.Dispose(); popup.Dispose(); }
    base.Dispose(disposing);
  }
  class FlatPopupRenderer : ToolStripProfessionalRenderer {
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }
  }
  class ArrowButton : Button {
    protected override void OnPaint(PaintEventArgs e) {
      e.Graphics.Clear(BackColor); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
      float x = Width / 2f, y = Height / 2f;
      using (var pen = new Pen(Enabled ? ForeColor : Color.FromArgb(123, 136, 156), 1.6f)) {
        pen.StartCap = pen.EndCap = LineCap.Round;
        e.Graphics.DrawLines(pen, new[] { new PointF(x - 4, y - 2), new PointF(x, y + 2), new PointF(x + 4, y - 2) });
      }
    }
  }
  class ChoiceList : Control {
    readonly DarkSelect owner;
    int first, active;
    public int RowHeight { get { return Math.Max(34, Font.Height + 14); } }
    int VisibleRows { get { return Math.Max(1, (Height - 12) / RowHeight); } }
    public ChoiceList(DarkSelect owner) {
      this.owner = owner; DoubleBuffered = true; TabStop = true;
      BackColor = Color.FromArgb(43, 40, 56); ForeColor = Color.FromArgb(247, 243, 250);
      AccessibleRole = AccessibleRole.List; AccessibleName = "选项列表（方向键选择，回车确认，Esc 关闭）";
    }
    public void Reset(int selected) { active = Math.Max(0, selected); first = Math.Min(Math.Max(0, owner.Items.Count - 9), Math.Max(0, active - 3)); Invalidate(); }
    protected override AccessibleObject CreateAccessibilityInstance() { return new ChoiceAccessible(this); }
    class ChoiceAccessible : ControlAccessibleObject {
      readonly ChoiceList list;
      public ChoiceAccessible(ChoiceList list) : base(list) { this.list = list; }
      public override int GetChildCount() { return list.owner.Items.Count; }
      public override AccessibleObject GetChild(int index) { return index >= 0 && index < GetChildCount() ? new ItemAccessible(list, this, index) : null; }
      public override AccessibleObject GetFocused() { return GetChild(list.active); }
      public override AccessibleObject GetSelected() { return GetChild(list.active); }
    }
    class ItemAccessible : AccessibleObject {
      readonly ChoiceList list; readonly AccessibleObject parent; readonly int index;
      public ItemAccessible(ChoiceList list, AccessibleObject parent, int index) { this.list = list; this.parent = parent; this.index = index; }
      public override string Name { get { return list.owner.Items[index]; } }
      public override AccessibleRole Role { get { return AccessibleRole.ListItem; } }
      public override AccessibleObject Parent { get { return parent; } }
      public override string DefaultAction { get { return "选择"; } }
      public override AccessibleStates State { get { return AccessibleStates.Selectable | (index == list.active ? AccessibleStates.Selected | AccessibleStates.Focused : AccessibleStates.None); } }
      public override Rectangle Bounds { get {
        return list.RectangleToScreen(Rectangle.Intersect(list.ClientRectangle, new Rectangle(6, 6 + (index - list.first) * list.RowHeight, list.Width - 22, list.RowHeight)));
      } }
      public override void DoDefaultAction() { list.owner.Commit(index); }
    }
    protected override bool IsInputKey(Keys keyData) { return true; }
    protected override void OnKeyDown(KeyEventArgs e) {
      base.OnKeyDown(e);
      if (e.KeyCode == Keys.Escape) { owner.popup.Close(); owner.editor.Focus(); return; }
      if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { owner.Commit(active); return; }
      if (e.KeyCode == Keys.Tab) { owner.popup.Close(); owner.Parent.SelectNextControl(owner, !e.Shift, true, true, true); return; }
      if (e.KeyCode == Keys.Down) active++;
      else if (e.KeyCode == Keys.Up) active--;
      else if (e.KeyCode == Keys.Home) active = 0;
      else if (e.KeyCode == Keys.End) active = owner.Items.Count - 1;
      else if (e.KeyCode == Keys.PageDown) active += VisibleRows;
      else if (e.KeyCode == Keys.PageUp) active -= VisibleRows;
      else return;
      active = Math.Max(0, Math.Min(owner.Items.Count - 1, active));
      if (active < first) first = active;
      if (active >= first + VisibleRows) first = active - VisibleRows + 1;
      e.Handled = true; Invalidate();
    }
    protected override void OnMouseWheel(MouseEventArgs e) {
      base.OnMouseWheel(e);
      first = Math.Max(0, Math.Min(Math.Max(0, owner.Items.Count - VisibleRows), first - Math.Sign(e.Delta) * 3)); Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e) {
      base.OnMouseMove(e);
      int row = first + (e.Y - 6) / RowHeight;
      if (e.Y >= 6 && row >= 0 && row < owner.Items.Count && active != row) { active = row; Invalidate(); }
    }
    protected override void OnMouseDown(MouseEventArgs e) {
      base.OnMouseDown(e);
      if (e.Button == MouseButtons.Left && e.Y >= 6) {
        if (e.X >= Width - 16 && owner.Items.Count > VisibleRows) {
          first = Math.Max(0, Math.Min(owner.Items.Count - VisibleRows, (int)((double)e.Y / Height * owner.Items.Count))); Invalidate();
        } else owner.Commit(first + (e.Y - 6) / RowHeight);
      }
    }
    protected override void OnPaint(PaintEventArgs e) {
      base.OnPaint(e);
      for (int i = first; i < Math.Min(owner.Items.Count, first + VisibleRows); i++) {
        var bounds = new Rectangle(6, 6 + (i - first) * RowHeight, Width - 22, RowHeight);
        if (i == active) {
          e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
          using (var p = Rounded(bounds, 7))
          using (var b = new SolidBrush(Color.FromArgb(77, 64, 86))) e.Graphics.FillPath(b, p);
        }
        TextRenderer.DrawText(e.Graphics, owner.Items[i], Font, new Rectangle(bounds.X + 10, bounds.Y, bounds.Width - 15, bounds.Height), ForeColor,
          TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
      }
      if (owner.Items.Count > VisibleRows) {
        int h = Math.Max(18, (Height - 12) * VisibleRows / owner.Items.Count);
        int y = 6 + (Height - 12 - h) * first / Math.Max(1, owner.Items.Count - VisibleRows);
        using (var b = new SolidBrush(Color.FromArgb(170, 147, 167))) e.Graphics.FillRectangle(b, Width - 9, y, 3, h);
      }
    }
  }
}
