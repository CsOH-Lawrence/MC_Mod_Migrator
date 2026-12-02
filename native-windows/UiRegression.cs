using System;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

// In-process layout tests: no desktop input, real mod files, or network requests.
class UiRegression {
  static int checks;
  static void Check(bool ok, string message) { checks++; if (!ok) throw new Exception(message); }
  static T Field<T>(object owner, string name) { return (T)owner.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(owner); }
  static void Layout(Control c) { c.PerformLayout(); foreach (Control child in c.Controls) Layout(child); }
  static void InParent(Control c, string context) {
    // WinForms percentage columns can round a trailing edge by one physical pixel.
    Check(c.Left >= 0 && c.Top >= 0 && c.Right <= c.Parent.ClientSize.Width + 1 && c.Bottom <= c.Parent.ClientSize.Height + 1,
      context + " clipped: " + c.Bounds + " in " + c.Parent.ClientSize);
  }
  // Render a reproducible preview without opening a window or fetching the manifest.
  static void CreateHandles(Control control) {
    IntPtr handle = control.Handle;
    foreach (Control child in control.Controls) CreateHandles(child);
  }
  static void FirstDisplay(MainForm form) {
    CreateHandles(form); Layout(form);
    // Exercise the same resize / Shown handlers as the visible window without
    // showing a desktop window or issuing a network request on the CI runner.
    typeof(Form).GetMethod("OnShown", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(form, new object[] { EventArgs.Empty });
    Layout(form);
  }
  static void Preview(string background, string output) {
    using (var form = new MainForm(false))
    using (var wallpaper = Image.FromFile(background)) {
      form.FormBorderStyle = FormBorderStyle.None;
      form.BackgroundImage = wallpaper; form.ClientSize = new Size(1120, 860); FirstDisplay(form);
      using (var bitmap = new Bitmap(form.Width, form.Height)) {
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
        bitmap.Save(output, System.Drawing.Imaging.ImageFormat.Png);
      }
    }
  }
  [STAThread] static int Main(string[] args) {
    try {
      Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
      if (args.Length == 3 && args[0] == "--preview") { Preview(args[1], args[2]); return 0; }
      foreach (float scale in new[] { 1f, 1.25f, 1.5f, 2f }) foreach (Size size in new[] { new Size(980, 760), new Size(1120, 860), new Size(1600, 1000) }) {
        using (var form = new MainForm(false)) {
          form.AutoScaleMode = AutoScaleMode.None;
          form.ClientSize = size; form.Scale(new SizeF(scale, scale)); FirstDisplay(form);
          string context = size + " scale=" + scale;
          foreach (string name in new[] { "source", "target" }) {
            var box = Field<TextBox>(form, name); InParent(box, context + " " + name); InParent(box.Parent, context + " path host");
            Check(box.Height >= box.PreferredHeight, context + " textbox text height");
            var row = (TableLayoutPanel)box.Parent.Parent;
            Check(row.RowCount == 2 && row.RowStyles[1].SizeType == SizeType.Percent, "path input and button share the flexible row");
            foreach (Control control in row.Controls) {
              InParent(control, context + " path row");
              Check(control.Height >= control.Font.Height + (control is Label ? 1 : 8), context + " row label/button height");
            }
            Check(row.GetPositionFromControl(box.Parent).Row == 1 && row.GetPositionFromControl(row.Controls.OfType<Button>().Single()).Row == 1, "path input is aligned with its browse action");
          }
          foreach (string name in new[] { "version", "loader" }) {
            var select = Field<DarkSelect>(form, name);
            Check(select.Text == "" && select.SelectedIndex == -1, "must not preselect " + name);
            InParent(select, context + " " + name);
            foreach (Control control in select.Controls) InParent(control, context + " select child");
            Check(select.Controls.OfType<TextBox>().Single().BorderStyle == BorderStyle.None, "editor must be borderless");
          }
          var log = Field<RichTextBox>(form, "log");
          Check(log.WordWrap && log.ScrollBars == RichTextBoxScrollBars.Vertical, "no forced horizontal scrollbar");
          InParent(log, context + " log");
          Check(log.IsHandleCreated && log.Height >= 3 * log.Font.Height, context + " log must show at least three lines");
          var panes = Field<SplitContainer>(form, "split");
          panes.SplitterDistance = panes.Height; Layout(form);
          Check(log.Height >= 3 * log.Font.Height, context + " dragging the divider must keep log readable");
          form.ClientSize = new Size(800, 540); Layout(form);
          InParent(log, context + " compact viewport log");
          Check(log.Height >= 3 * log.Font.Height, context + " compact viewport must scroll before clipping log");
        }
      }
      using (var select = new DarkSelect()) {
        select.Items.AddRange(new[] { "26.2", "26.1", "1.20.1" });
        int changes = 0; select.TextChanged += delegate { changes++; };
        select.Text = "26.1.999"; Check(select.Text == "26.1.999" && select.SelectedIndex == -1, "manual version must survive");
        select.SelectedIndex = 2; Check(select.Text == "1.20.1" && changes == 2, "selection must update text/events");
        select.SelectedIndex = -1; Check(select.Text == "", "clear selection");
        select.Editable = false; Check(select.Controls.OfType<TextBox>().Single().ReadOnly, "loader is select-only");
      }
      using (var form = new MainForm()) {
        var grid = Field<DataGridView>(form, "grid");
        for (int i = 0; i < 3; i++) {
          var row = grid.Rows[grid.Rows.Add(false, "mod", i < 2 ? "duplicate" : "unique", "v" + i, "ready")];
          row.Tag = new ModInfo { Id = i < 2 ? "duplicate" : "unique" };
        }
        typeof(MainForm).GetField("scanned", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(form, true);
        grid.Rows[0].Cells[0].Value = true; grid.Rows[2].Cells[0].Value = true; grid.Rows[1].Cells[0].Value = true;
        Check(!Convert.ToBoolean(grid.Rows[0].Cells[0].Value) && Convert.ToBoolean(grid.Rows[1].Cells[0].Value), "only one source with the same ID can be selected");
        Check(Convert.ToBoolean(grid.Rows[2].Cells[0].Value), "unrelated selections survive duplicate toggling");
      }
      Console.WriteLine("PASS: " + checks + " UI assertions, 12 size/scaling cases.");
      return 0;
    } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
  }
}
