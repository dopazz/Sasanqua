// Shows what the unit sends on its debug serial port, like a terminal program. Text that is not being followed can be scrolled, selected and copied.
// The buttons F1-F4 give the unit the service codes of its second processor for as long as they are held down. They do not go over the serial port.
using System;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

sealed class SerialWindow : Form {
    const int Most = 2_000_000;      // characters kept in the window; the file has everything
    readonly TextBox text = new() { Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Both, Dock = DockStyle.Fill, MaxLength = 0, BackColor = Color.FromArgb(16, 18, 20), ForeColor = Color.FromArgb(200, 214, 200), Font = new Font("Consolas", 9.5f), BorderStyle = BorderStyle.None };
    static string BuildTime => typeof(SerialWindow).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(x => x.Key == "BuildTime").Value;
    readonly CheckBox follow = new() { Text = "Follow", Checked = true, AutoSize = true, Margin = new Padding(8, 6, 8, 4) }; readonly Timer clock = new() { Interval = 200 }; readonly Serial port; long seen;
    public SerialWindow(Serial port, Action<byte> service) {
        this.port = port; Icon = WindowProgram.Icon; Text = "Debug serial port (57600 baud, 8N1) - Sasanqua Build " + BuildTime; ClientSize = new Size(980, 520); StartPosition = FormStartPosition.WindowsDefaultLocation;
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true }; var clear = new Button { Text = "Clear", AutoSize = true }; clear.Click += (_, _) => text.Clear(); bar.Controls.Add(follow); bar.Controls.Add(clear);
        var tips = new ToolTip(); FormClosed += (_, _) => tips.Dispose(); bar.Controls.Add(new Label { Text = "Service code:", AutoSize = true, Margin = new Padding(24, 8, 4, 4) });
        foreach (var (code, keys) in new[] { (0xf1, "service menu. On the unit: hold EJECT + POWER + HOME for 1 s"), (0xf2, "on the unit: DISPLAY + HOME"), (0xf3, "on the unit: hold POWER + HOME for 1 s"), (0xf4, "on the unit: hold DISPLAY + MENU for 1 s") }) {
            var b = new Button { Text = $"0x{code:X2}", AutoSize = true, TabStop = false }; b.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) service((byte)code); }; b.MouseUp += (_, e) => { if (e.Button == MouseButtons.Left) service(0); }; tips.SetToolTip(b, $"0x{code:X2}: {keys}"); bar.Controls.Add(b);
        }
        Controls.Add(text); Controls.Add(bar);
        clock.Tick += (_, _) => More(); Shown += (_, _) => { More(); clock.Start(); }; FormClosed += (_, _) => clock.Dispose(); follow.CheckedChanged += (_, _) => More();
    }
    void More() {
        if (!follow.Checked) return; string s = port.Since(ref seen); if (s.Length == 0) return; s = s.Replace("\r\n", "\n").Replace("\r", "").Replace("\0", "").Replace("\n", "\r\n");
        if (text.TextLength + s.Length > Most) { string t = text.Text + s; t = t[^(Most / 2)..]; text.Text = t[(t.IndexOf('\n') + 1)..]; text.SelectionStart = text.TextLength; text.ScrollToCaret(); } else text.AppendText(s);
    }
}
