// Shows what the unit sends on its debug serial port, like a terminal program. Text that is not being followed can be scrolled, selected and copied.
using System;
using System.Drawing;
using System.Windows.Forms;

sealed class SerialWindow : Form {
    const int Most = 2_000_000;      // characters kept in the window; the file has everything
    readonly TextBox text = new() { Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Both, Dock = DockStyle.Fill, MaxLength = 0, BackColor = Color.FromArgb(16, 18, 20), ForeColor = Color.FromArgb(200, 214, 200), Font = new Font("Consolas", 9.5f), BorderStyle = BorderStyle.None };
    readonly CheckBox follow = new() { Text = "Follow", Checked = true, AutoSize = true, Margin = new Padding(8, 6, 8, 4) }; readonly Timer clock = new() { Interval = 200 }; readonly Serial port; long seen;
    public SerialWindow(Serial port) {
        this.port = port; Icon = WindowProgram.Icon; Text = "Debug serial port (57600 baud, 8N1)"; ClientSize = new Size(980, 520); StartPosition = FormStartPosition.WindowsDefaultLocation;
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true }; var clear = new Button { Text = "Clear", AutoSize = true }; clear.Click += (_, _) => text.Clear(); bar.Controls.Add(follow); bar.Controls.Add(clear); Controls.Add(text); Controls.Add(bar);
        clock.Tick += (_, _) => More(); Shown += (_, _) => { More(); clock.Start(); }; FormClosed += (_, _) => clock.Dispose(); follow.CheckedChanged += (_, _) => More();
    }
    void More() {
        if (!follow.Checked) return; string s = port.Since(ref seen); if (s.Length == 0) return; s = s.Replace("\r\n", "\n").Replace("\r", "").Replace("\0", "").Replace("\n", "\r\n");
        if (text.TextLength + s.Length > Most) { string t = text.Text + s; t = t[^(Most / 2)..]; text.Text = t[(t.IndexOf('\n') + 1)..]; text.SelectionStart = text.TextLength; text.ScrollToCaret(); } else text.AppendText(s);
    }
}
