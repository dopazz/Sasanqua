// The emulator in a window. The mouse is the finger; the column on the left holds the unit's own buttons, the strip below the car's switches and steering wheel.
// Built as Sasanqua.exe. The unit's software is <folder>\firmware\SwUpdate.mef; without a folder, the one this program lies in.
// usage: Sasanqua [folder] [notice] [blank] [factory] [usb=<folder>|usbrw=<folder>] [serial[=<port>]] [wifi]      wifi = pretend that the Wi-Fi driver is there (no real network); notice = stop at the safety notice instead of pressing OK; blank = forget all saved settings; factory = show the factory self-check, on an empty unit that saves nothing; usb = that folder is a USB stick from the start (otherwise the one that was in last time), usbrw = the same, and the unit may write to it;
// serial = show the unit's debug serial port in a second window, with a number: also let a terminal program connect to that port on this PC
// The unit's own memory is kept in emu_data\unit.zip. Closing the window turns the ignition off: the unit saves its settings and switches itself off first.
// Right-click, or drop a folder on the window, to plug a folder or drive in as a USB stick. The unit can only read it, unless "Let the unit write to this stick" is ticked (folders only, not whole drives).
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

static class WindowProgram {
    public static readonly Icon Icon = new(typeof(WindowProgram).Assembly.GetManifestResourceStream("icon"));      // drawn by make_icon.py
    public static bool Wifi;
    [STAThread]
    static void Main(string[] a) {
        Wifi = a.Contains("wifi");
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); Application.EnableVisualStyles();
        string root = a.FirstOrDefault(x => x is not ("notice" or "blank" or "factory" or "serial" or "wifi") && !x.StartsWith("usb=") && !x.StartsWith("usbrw=") && !x.StartsWith("serial=")) ?? Path.GetDirectoryName(Environment.ProcessPath);
        string mef = Path.Combine(root, "firmware", Firmware.FileName); Firmware fw; if (!File.Exists(mef)) { MessageBox.Show($"The unit's software is missing. Put the update file here:\n\n{mef}", "Sasanqua"); return; }
        try { fw = new Firmware(mef); } catch (Exception x) when (x is IOException or UnauthorizedAccessException or InvalidDataException) { MessageBox.Show($"The update file cannot be used: {x.Message}.\n\n{mef}", "Sasanqua"); return; }
        string unit = Path.Combine(root, "emu_data", "unit.zip"); bool factory = a.Contains("factory"), blank = a.Contains("blank") && !factory, saves;
        if (blank && File.Exists(unit)) File.Copy(unit, Path.Combine(root, "emu_data", "unit_before_blank.zip"), true);
        try { saves = !factory && Store.Use(unit, blank); } catch (Exception x) { MessageBox.Show($"The saved settings cannot be read ({x.Message}).\nStart with the option \"blank\" to begin with an empty unit.\n\n{unit}", "Sasanqua"); return; }
        Application.Run(new Screen800(root, fw, a.Contains("notice"), factory, saves, a.FirstOrDefault(x => x.StartsWith("usb=") || x.StartsWith("usbrw=")), a.FirstOrDefault(x => x == "serial" || x.StartsWith("serial="))));
    }
}

sealed class Screen800 : Form {
    const string Apps = "Startup.exe,HMIManager.exe,NEventWatcher.exe,AV.exe,Communication.exe,Misc.exe,Diag.exe,Player.exe,Tuner.exe,MirrorLink.exe,CarPlay.exe";
    const double Boot = 5000;                                  // virtual time at power-on
    readonly Firmware fw; readonly double fastUntil; readonly string root, shots; readonly bool notice, factory; readonly Thread worker; volatile Kernel kernel; volatile string failed;
    readonly Bitmap picture = new(800, 480, PixelFormat.Format24bppRgb); byte[] newest; bool starting = true;
    readonly System.Windows.Forms.Timer clock = new() { Interval = 15 };

    // touches on their way from the window to the emulator thread
    readonly ConcurrentQueue<(int x, int y, int state)> touches = new(); readonly AutoResetEvent touched = new(false); volatile int at = -1;      // at: y * 800 + x while the button is held
    volatile bool live; double shownNow, speed = 1;

    public Screen800(string root, Firmware fw, bool notice, bool factory, bool saves, string usb, string serial) {
        this.root = root; this.fw = fw; this.notice = notice; this.factory = factory; this.saves = saves; fastUntil = Boot + (factory || notice ? 32400 : 38500); shots = Free(Path.Combine(root, "emu_out", "window"));
        ClientSize = new Size(Wide, High); BackColor = Color.Black; DoubleBuffered = true; ResizeRedraw = true; KeyPreview = true; StartPosition = FormStartPosition.CenterScreen; Text = "Sasanqua - starting"; Icon = WindowProgram.Icon;
        worker = new Thread(Emulate, 64 << 20) { IsBackground = true }; clock.Tick += (_, _) => Refresh15(); Shown += (_, _) => { worker.Start(); clock.Start(); };
        AllowDrop = true; DragEnter += (_, e) => e.Effect = Dropped(e) != null ? DragDropEffects.Copy : DragDropEffects.None; DragDrop += (_, e) => { if (Dropped(e) is string d) Plug(d); };
        if (usb != null) Plug(usb[(usb.IndexOf('=') + 1)..], usb.StartsWith("usbrw=")); else if (!factory && Remembered() is (string last, bool mayWrite) && Directory.Exists(last)) Plug(last, mayWrite);
        Directory.CreateDirectory(shots); port = new Serial(Path.Combine(shots, "serial.log")); if (serial != null) { Shown += (_, _) => ShowSerial(); if (serial.Length > 7) try { port.Listen(int.Parse(serial[7..])); } catch (Exception x) when (x is FormatException or OverflowException or ArgumentException or System.Net.Sockets.SocketException) { MessageBox.Show("The debug serial port cannot be offered at " + serial[7..] + ": " + x.Message, "Sasanqua"); } }
        FormClosed += (_, _) => port.Close();
        FormClosing += (_, e) => {
            if (done) return; bool again = closing, rush = e.CloseReason == CloseReason.WindowsShutDown; if (!again) closeBy = Environment.TickCount64 + (rush ? 3000 : 5000); closing = true; ignition = false; touched.Set();
            if (rush) { worker.Join(4500); return; }      // Windows itself is stopping: no time to come back later
            e.Cancel = true; if (again && kernel is Kernel k) k.Quit = true; slow = 32;      // closing a second time does not wait for the unit
        };
    }

    // ---- the car's switches ----
    const int Row = 56, Strip = 108; const double Patience = 30000;      // Row: height of the row of switches below the screen; Strip: that and the row of steering wheel buttons; Patience: unit time after which the battery is taken away from a unit that does not switch itself off
    volatile bool ignition = true, reverse, closing, off, done; long closeBy; readonly bool saves; int hover = -1; volatile int signal;      // off: the unit has no power; signal: -1 left, 1 right
    static readonly (int x, int w, int label, string name, string a, string b)[] Switches = { (Side, 178, 84, "IGNITION", "ON", "OFF"), (Side + 190, 180, 52, "GEAR", "PARK", "REVERSE"), (Side + 382, 184, 66, "SIGNAL", "LEFT", "RIGHT"), (Side + 578, 212, 84, "STEERING", "", "") };      // label: width of the name
    // steering wheel: drag the knob; it stays where it is left, near the middle it snaps to straight ahead
    const int Turn = 2, Wheel = 3, FullLock = 5000; volatile int steer; bool steering;      // tenths of a degree, as the car reports it
    void Steer(MouseEventArgs e) { var r = Whole(); var b = Switches[Wheel]; float s = r.Height / 480, x = (e.X - r.X) / s, w = b.w - b.label - 20, v = Math.Clamp(((x - b.x - b.label - 10) / w - 0.5f) * 2, -1, 1); steer = Math.Abs(v) < 0.06f ? 0 : (int)(v * FullLock); touched.Set(); Invalidate(); }
    int SwitchAt(MouseEventArgs e) { var r = Whole(); float s = r.Height / 480, x = (e.X - r.X) / s, y = (e.Y - r.Y) / s; return y < 484 || y >= 480 + Row ? -1 : Array.FindIndex(Switches, b => x >= b.x && x < b.x + b.w); }
    void Flip(int i) { if (closing || i == Wheel) return; if (i == 0) ignition = !ignition; else reverse = !reverse; touched.Set(); slow = 32; Invalidate(); }
    // turn signal: a click on its lit side switches it off again
    void Blink(MouseEventArgs e) { if (closing) return; var r = Whole(); var b = Switches[Turn]; int side = (e.X - r.X) / (r.Height / 480) < b.x + (b.w + b.label) / 2f ? -1 : 1; signal = signal == side ? 0 : side; touched.Set(); Invalidate(); }
    void PaintSwitches(Graphics g) {
        var r = Whole(); var saved = g.Save(); g.TranslateTransform(r.X, r.Y); g.ScaleTransform(r.Height / 480, r.Height / 480); g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        using var back = new SolidBrush(Color.FromArgb(44, 46, 52)); using var well = new SolidBrush(Color.FromArgb(26, 27, 31)); using var ink = new SolidBrush(Color.FromArgb(214, 218, 224)); using var dim = new SolidBrush(Color.FromArgb(128, 132, 140)); using var edge = new Pen(Color.FromArgb(96, 100, 110));
        using var font = new Font("Segoe UI", 13, FontStyle.Bold, GraphicsUnit.Pixel); using var mid = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }; using var right = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
        g.FillRectangle(back, 0, 480, Side + 800, Strip); g.DrawLine(edge, 0, 480.5f, Side + 800, 480.5f); g.DrawString("CAR", font, dim, new RectangleF(0, 481, Side, Row - 1), mid);
        for (int i = 0; i < Switches.Length; i++) {
            var (x, w, Name, name, a, b) = Switches[i]; bool first = i == 0 ? ignition : !reverse; float half = (w - Name) / 2f;
            g.DrawString(name, font, ink, new RectangleF(x, 481, Name - 12, Row - 1), right); var box = new RectangleF(x + Name, 491, w - Name, Row - 21); g.FillRectangle(well, box);
            if (i == Wheel) {      // a slider
                float c = box.X + box.Width / 2, run = box.Width / 2 - 10, knob = c + run * steer / FullLock, y = box.Y + box.Height / 2; g.DrawLine(edge, c - run, y, c + run, y); g.DrawLine(edge, c, box.Y + 6, c, box.Bottom - 6);
                using var grip = new SolidBrush(steering || hover == i ? Color.White : Color.FromArgb(190, 194, 202)); g.FillEllipse(grip, knob - 8, y - 8, 16, 16); g.DrawRectangle(hover == i ? Pens.White : edge, box.X, box.Y, box.Width, box.Height); continue;
            }
            if (i == Turn) {
                using var on = new SolidBrush(Color.FromArgb(38, 132, 66)); if (signal != 0) g.FillRectangle(on, box.X + (signal < 0 ? 0 : half), box.Y, half, box.Height);
                g.DrawString(a, font, signal < 0 ? Brushes.White : dim, new RectangleF(box.X, box.Y, half, box.Height), mid); g.DrawString(b, font, signal > 0 ? Brushes.White : dim, new RectangleF(box.X + half, box.Y, half, box.Height), mid);
                g.DrawLine(edge, box.X + half, box.Y, box.X + half, box.Bottom); g.DrawRectangle(hover == i ? Pens.White : edge, box.X, box.Y, box.Width, box.Height); continue;
            }
            using var lit = new SolidBrush(i == 0 ? first ? Color.FromArgb(38, 132, 66) : Color.FromArgb(150, 52, 48) : first ? Color.FromArgb(48, 88, 150) : Color.FromArgb(186, 110, 24));
            g.FillRectangle(lit, box.X + (first ? 0 : half), box.Y, half, box.Height); g.DrawString(a, font, first ? Brushes.White : dim, new RectangleF(box.X, box.Y, half, box.Height), mid); g.DrawString(b, font, first ? dim : Brushes.White, new RectangleF(box.X + half, box.Y, half, box.Height), mid);
            g.DrawRectangle(hover == i ? Pens.White : edge, box.X, box.Y, box.Width, box.Height);
        }
        using var icons = new Font("Segoe MDL2 Assets", 17, FontStyle.Regular, GraphicsUnit.Pixel); using var small = new Font("Segoe UI", 10.5f, FontStyle.Bold, GraphicsUnit.Pixel); using var down = new SolidBrush(Color.FromArgb(30, 84, 150)); g.DrawString("STEERING\nWHEEL", font, dim, new RectangleF(0, WheelTop, Side, WheelHigh), mid);
        for (int i = 0; i < WheelKeys.Length; i++) {
            var (name, icon, x, _) = WheelKeys[i]; int n = Buttons.Length + i; var box = new RectangleF(x, WheelTop, WideOf(WheelKeys[i].press), WheelHigh); g.FillRectangle(n == held ? down : well, box); g.DrawRectangle(n == over && live ? Pens.White : edge, box.X, box.Y, box.Width, box.Height);
            g.DrawString(icon, icons, ink, new RectangleF(box.X, box.Y + 4, box.Width, 24), mid); g.DrawString(name, small, ink, new RectangleF(box.X - 4, box.Y + 28, box.Width + 8, 18), mid);
        }
        g.Restore(saved);
    }

    // ---- the unit's buttons ----
    // Each has a code for pressed and one for let go; the unit itself times long presses.
    const int Side = 100, Key = 9;                             // Side: width of the column; Key: state that marks a button code in the touch queue
    static readonly (string name, int y, int h, byte press, byte release)[] Buttons = {
        ("POWER", 0, 44, 0x36, 0x37), ("HOME", 76, 66, 0x12, 0x13), ("VOL+", 142, 50, 0x21, 0x23), ("VOL-", 192, 50, 0x22, 0x23), ("MENU", 242, 66, 0x04, 0x05),      // 44-76 and 416-444 are blank, as on the unit
        ("BACK", 308, 66, 0x5a, 0x5b), ("DISPLAY", 374, 42, 0x09, 0x0b), ("EJECT", 444, 36, 0x3a, 0x3b) };
    // On the steering wheel. Codes found on the unit's own self-check screen, where each one turns its icon green.
    // Volume, track and source also exist as 61, 62, 67, 68, 79 at another input of the second processor, with the same effect.
    const int WheelTop = 480 + Row - 6, WheelHigh = Strip - Row - 2, WheelWide = 66, Lane = 0xff;      // Lane: not a code of the unit's buttons, but the LaneWatch button at the end of the turn signal lever
    static readonly (string name, string icon, int x, byte press)[] WheelKeys = {
        ("VOL -", "\uE738", Side, 0x82), ("VOL +", "\uE710", Side + 70, 0x81), ("PREVIOUS", "\uE892", Side + 140, 0x84), ("NEXT", "\uE893", Side + 210, 0x83), ("SOURCE", "\uE8D6", Side + 280, 0x85), ("MENU", "\uE700", Side + 350, 0x7c), ("DISPLAY", "\uE7C4", Side + 420, 0x77),
        ("TALK", "\uE720", Side + 502, 0x91), ("PHONE", "\uE717", Side + 572, 0x93), ("HANG UP", "\uE778", Side + 642, 0x92), ("LANEWATCH", "\uE722", Side + 716, Lane) };
    static int WideOf(byte press) => press == Lane ? 74 : WheelWide;
    int held = -1, over = -1;      // numbers in Buttons, and after them in WheelKeys
    int ButtonAt(MouseEventArgs e) { var r = Whole(); float s = r.Height / 480, x = (e.X - r.X) / s, y = (e.Y - r.Y) / s; if (y >= WheelTop && y < WheelTop + WheelHigh) { int k = Array.FindIndex(WheelKeys, b => x >= b.x && x < b.x + WideOf(b.press)); return k < 0 ? -1 : Buttons.Length + k; } return x < 0 || x >= Side ? -1 : Array.FindIndex(Buttons, b => y >= b.y && y < b.y + b.h); }
    void Press(int i) { held = i; if (i >= Buttons.Length && WheelKeys[i - Buttons.Length].press == Lane) { jobs.Enqueue(k => Device.Second.LaneWatchButton(k)); touched.Set(); Invalidate(); return; } touches.Enqueue((i < Buttons.Length ? Buttons[i].press : WheelKeys[i - Buttons.Length].press, 0, Key)); touched.Set(); Invalidate(); }
    void Release() { if (held < 0) return; if (held >= Buttons.Length && WheelKeys[held - Buttons.Length].press == Lane) { held = -1; Invalidate(); return; } touches.Enqueue((held < Buttons.Length ? Buttons[held].release : (byte)0, 0, Key)); touched.Set(); held = -1; Invalidate(); }
    void PaintButtons(Graphics g) {
        var r = Whole(); var saved = g.Save(); g.TranslateTransform(r.X, r.Y); g.ScaleTransform(r.Height / 480, r.Height / 480); g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        using var back = new SolidBrush(Color.FromArgb(12, 12, 14)); using var edge = new Pen(Color.FromArgb(62, 62, 68)); using var hot = new SolidBrush(Color.FromArgb(34, 34, 40)); using var down = new SolidBrush(Color.FromArgb(30, 84, 150));
        var white = Color.FromArgb(222, 226, 232); using var ink = new SolidBrush(white); using var pen = new Pen(white, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round }; using var font = new Font("Segoe UI", 13, FontStyle.Regular, GraphicsUnit.Pixel); using var mid = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.FillRectangle(back, 0, 0, Side, 480);
        for (int i = 0; i < Buttons.Length; i++) if (i == held || i == over && live) g.FillRectangle(i == held ? down : hot, 0, Buttons[i].y, Side, Buttons[i].h);
        foreach (int y in new[] { 44, 76, 142, 242, 308, 374, 416, 444 }) g.DrawLine(edge, 0, y, Side, y); g.DrawLine(edge, Side - 0.5f, 0, Side - 0.5f, 480);
        const float c = Side / 2f; void Label(string t, float y) => g.DrawString(t, font, ink, new RectangleF(0, y - 12, Side, 24), mid);
        using (var green = new Pen(Color.FromArgb(70, 205, 90), 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) { g.DrawArc(green, c - 9, 14, 18, 18, -55, 290); g.DrawLine(green, c, 10, c, 21); }
        for (int i = 0; i < 6; i++) g.FillRectangle(ink, c - 15 + i % 3 * 11, 89 + i / 3 * 10, 8, 7); Label("HOME", 125);
        g.DrawLine(pen, c - 8, 164, c + 8, 164); g.DrawLine(pen, c, 156, c, 172); Label("VOL", 192); g.DrawLine(pen, c - 8, 220, c + 8, 220);
        using (var thin = new Pen(white, 1.6f)) { g.DrawRectangle(thin, c - 4, 260, 18, 13); g.FillRectangle(held == 4 ? down : over == 4 && live ? hot : back, c - 14, 254, 20, 14); g.DrawRectangle(thin, c - 14, 254, 20, 14); g.DrawLine(thin, c - 10, 259, c + 2, 259); g.DrawLine(thin, c - 10, 263, c + 2, 263); } Label("MENU", 291);
        g.DrawLines(pen, new[] { new PointF(c - 12, 326), new PointF(c + 7, 326) }); g.DrawArc(pen, c + 1, 326, 11, 11, -90, 180); g.DrawLine(pen, c + 6, 337, c - 7, 337); g.FillPolygon(ink, new[] { new PointF(c - 18, 326), new PointF(c - 9, 320), new PointF(c - 9, 332) }); Label("BACK", 357);
        g.FillEllipse(ink, c - 18, 390, 10, 10); for (int i = 0; i < 8; i++) { double a = i * Math.PI / 4; g.DrawLine(Pens.White, c - 13 + (float)Math.Cos(a) * 8, 395 + (float)Math.Sin(a) * 8, c - 13 + (float)Math.Cos(a) * 11, 395 + (float)Math.Sin(a) * 11); }
        using (var moon = new GraphicsPath()) { moon.AddArc(c + 2, 385, 20, 20, -110, 220); moon.AddArc(c - 1, 387, 16, 16, 62, -124); moon.CloseFigure(); g.FillPath(ink, moon); }
        g.FillPolygon(ink, new[] { new PointF(c, 453), new PointF(c + 10, 464), new PointF(c - 10, 464) }); g.FillRectangle(ink, c - 10, 467, 20, 3);
        g.Restore(saved);
    }

    // ---- debug serial port ----
    readonly Serial port; SerialWindow terminal;      // one port for all rounds, like a terminal that stays connected
    void ShowSerial() { if (terminal == null || terminal.IsDisposed) { terminal = new SerialWindow(port, ServiceCode); terminal.Show(); } else terminal.Activate(); }
    void ServiceCode(byte code) { if (!live || closing) return; jobs.Enqueue(k => Device.Second.ServiceCode(k, code)); touched.Set(); }      // ignored while the unit starts or is off

    // ---- USB stick ----
    readonly ConcurrentQueue<Action<Kernel>> jobs = new(); volatile string stick; volatile bool stickWrite; readonly System.Collections.Generic.List<string> recent = new();      // jobs: work for the emulator thread
    static string Dropped(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } f && Directory.Exists(f[0]) ? f[0] : null;
    void Plug(string dir, bool write = false) {
        if (!Directory.Exists(dir)) { MessageBox.Show(this, "There is no folder " + dir, "Sasanqua"); return; }
        if (write && !Kernel.MayWrite(dir)) { write = false; MessageBox.Show(this, dir + " is a whole drive. The unit can only read it; for writing, plug in a folder.", "Sasanqua"); }
        stick = dir; stickWrite = write; Remember(dir); recent.Remove(dir); recent.Insert(0, dir); if (recent.Count > 5) recent.RemoveAt(5); jobs.Enqueue(k => { if (k.UsbRoot == null) { k.PlugUsb(dir, write); return; } k.UnplugUsb(); Device.Later(k.Now + 3000, () => { if (stick == dir) k.PlugUsb(dir, stickWrite); }); }); touched.Set();      // one stick for another: give the unit time to notice
    }
    void Unplug() { stick = null; stickWrite = false; Remember(""); jobs.Enqueue(k => k.UnplugUsb()); touched.Set(); }
    // The stick stays in the port when the emulator is closed: its folder is noted in emu_data\usb.txt until it is taken out. A folder that is missing at the start is skipped, not forgotten. A second line "write" = the unit may write to it.
    string UsbNote => Path.Combine(root, "emu_data", "usb.txt");
    (string, bool)? Remembered() { try { var l = File.ReadAllLines(UsbNote); return l.Length > 0 && l[0].Trim() is { Length: > 0 } d ? (d, l.Length > 1 && l[1].Trim() == "write") : null; } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return null; } }
    void Remember(string dir) { if (!saves) return; try { Directory.CreateDirectory(Path.GetDirectoryName(UsbNote)); File.WriteAllText(UsbNote, dir == "" ? "" : Path.GetFullPath(dir) + (stickWrite ? "\nwrite" : "")); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { } }
    void Menu(Point p) {
        var m = new ContextMenuStrip(); m.Closed += (_, _) => BeginInvoke(m.Dispose); void Item(string t, Action a, bool on = false) { var i = new ToolStripMenuItem(t.Replace("&", "&&")) { Checked = on }; i.Click += (_, _) => a(); m.Items.Add(i); }
        m.Items.Add(new ToolStripMenuItem(stick == null ? "USB port: empty" : "USB port: " + stick.Replace("&", "&&")) { Enabled = false });
        if (stick is string now) { if (Kernel.MayWrite(now)) Item("Let the unit write to this stick", () => Plug(now, !stickWrite), stickWrite); Item("Take the USB stick out", Unplug); }
        Item("Plug in a folder as USB stick...", () => { using var d = new FolderBrowserDialog { Description = "Folder to show to the unit as a USB stick (read only)", UseDescriptionForTitle = true, ShowNewFolderButton = false }; if (stick != null) d.SelectedPath = stick; if (d.ShowDialog(this) == DialogResult.OK) Plug(d.SelectedPath); });
        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Removable && d.IsReady).Select(d => d.Name).ToList(); var old = recent.Where(r => !drives.Contains(r)).ToList();
        if (drives.Count + old.Count > 0) m.Items.Add(new ToolStripSeparator()); foreach (string d in drives) Item("Plug in drive " + d, () => Plug(d), d == stick); foreach (string d in old) Item("Plug in " + d, () => Plug(d), d == stick);
        m.Items.Add(new ToolStripSeparator()); Item("Take screenshot", Screenshot); ((ToolStripMenuItem)m.Items[^1]).ShortcutKeyDisplayString = "S"; Item("Debug serial port...", ShowSerial); m.Show(this, p);
    }

    // a second window gets a folder of its own
    static string Free(string dir) { for (int i = 1; ; i++) { string d = i == 1 ? dir : dir + "_" + i, f = Path.Combine(d, "trace.log"); try { if (File.Exists(f)) using (File.Open(f, FileMode.Open, FileAccess.Write, FileShare.None)) { } return d; } catch (IOException) when (i < 20) { } } }

    // ---- emulator thread ----
    // One round per turn of the key: the unit starts, runs until it switches itself off, and waits for the ignition.
    void Emulate() {
        for (bool first = true; !closing; first = false) {
            shownNow = Boot; live = false; failed = null; off = false; if (!first) { jobs.Clear(); if (stick is string s) jobs.Enqueue(k => k.PlugUsb(s, stickWrite)); try { File.Move(Path.Combine(shots, "trace.log"), Path.Combine(shots, "trace_before.log"), true); } catch (IOException) { } }
            var end = Run(); live = false; off = true; newest = new byte[800 * 480 * 3]; if (closing) break; if (end == Sys.End.Restart && ignition) continue;
            if (end != Sys.End.Off) while (ignition && !closing) touched.WaitOne(200);      // stopped by a fault: the key has to be turned off first
            while (!ignition && !closing) touched.WaitOne(200);
        }
        done = true; try { BeginInvoke(Close); } catch (InvalidOperationException) { }
    }
    volatile bool listening; sealed class Ending(Action a) : IDisposable { public void Dispose() => a(); }      // listening: the PC's microphone is open
    Sys.End Run() {
        Kernel k = null; Sys power = null;
        try {
            k = new Kernel(fw, shots, port) { PcClock = true }; if (factory) k.Opts.Add("factory"); if (WindowProgram.Wifi) k.Opts.Add("wifi"); power = Device.Power;
            var set = Apps.Split(',').ToHashSet(StringComparer.OrdinalIgnoreCase); k.NoStart = n => !set.Contains(n);
            var wall = Stopwatch.StartNew(); double offset = 0, next = 0, keyOff = 0; bool down = false, hurry = false; lifted = false;      // offset: virtual minus real time
            using var speaker = new Speaker(); speaker.Gain = w => ((WaveOut)w).Dev is 1 or 2 ? Device.Second.Loudness : 0.5f;      // the volume keys act on music; voices keep a fixed level
            k.OnSound = (w, b) => speaker.Add(w, b, w.Rate, w.Channels, w.Bits); k.OnSilence = w => speaker.Drop(w); k.OnPause = (w, hold) => speaker.Pause(w, hold); Device.Second.OnBeep = b => speaker.Beep(60, b.Length > 5 ? b[5] : 2);      // sixth byte: Beep Volume setting, 0 (off) to 3
            Listener ear = null; string said = null; void Deaf() { ear?.Dispose(); ear = null; listening = false; } using var hush = new Ending(Deaf);
            k.OnMicUse = rate => { Deaf(); said = null; if (rate > 0) { ear = new Listener(rate); listening = true; } };
            k.OnMic = (rate, n) => { if (ear?.Problem is string p && p != said) { said = p; listening = false; k.Log("microphone: " + p); } return ear?.Take(n) ?? new short[n]; };
            Device.Display.OnFrame = f => Interlocked.Exchange(ref newest, f);
            k.OnEnd = (exe, code) => { if (power.Ignition && exe.Equals("HMIManager.exe", StringComparison.OrdinalIgnoreCase)) failed = "its screen program crashed, see trace.log in " + shots; }; double flushed = 0;
            k.Pump = () => {
                if (k.Now - flushed > 1000) { flushed = k.Now; k.LogW.Flush(); port.Flush(); }      // so that trace.log can be followed while the unit runs
                if (power.Ignition != ignition) { power.SetIgnition(k, ignition); keyOff = k.Now; } if (Device.Second.Reverse != reverse) Device.Second.SetReverse(k, reverse); if (Device.Second.Signal != signal) Device.Second.SetSignal(k, signal); Device.Second.Steer(k, steer);
                if (!power.Ignition && k.Now - keyOff > Patience || closing && Environment.TickCount64 > closeBy) { k.Log("== the unit did not switch itself off"); k.Quit = true; return; }
                shownNow = k.Now; if (closing) { hurry = true; return; } if (!live) { if (k.Now < fastUntil) return; offset = k.Now - wall.Elapsed.TotalMilliseconds; touches.Clear(); live = true; }
                while (jobs.TryDequeue(out var job)) job(k); if (k.Now < next) return;
                if (lifted) { lifted = false; Device.Second.Touch(k, 0, 0, 0); next = k.Now + 30; }      // always before the next press: "no finger" while one is down crashes the unit's HMIManager.exe
                else if (touches.TryDequeue(out var t)) { if (t.state == Key) { Device.Second.Message(k, 0x11, 0x00, 0x44, (byte)t.x); next = k.Now + 30; return; } Device.Second.Touch(k, t.x, t.y, t.state); down = t.state == 1; next = k.Now + 30; if (t.state == 3) { lifted = true; } }
                else if (down && at is int p && p >= 0) { Device.Second.Touch(k, p % 800, p / 800, 2); next = k.Now + 30; }
            };
            k.Pace = soon => {
                if (!live || hurry) return double.IsInfinity(soon) ? k.Now + 10 : soon;
                double to = Math.Min(soon, k.Now + 10), real = wall.Elapsed.TotalMilliseconds + offset; if (k.Now < real - 1000) offset -= real - 1000 - k.Now;      // far behind: slow down instead of rushing later
                int early = (int)(to - wall.Elapsed.TotalMilliseconds - offset); if (early > 0) touched.WaitOne(Math.Min(early, 15)); return to;
            };
            if (k.CreateProcess("ssbmode.exe", "888") == null) throw new Exception("ssbmode.exe not found");
            kernel = k; k.RunAll(1e12, 1e9); if (!k.Quit) failed = "the unit stopped running";
        } catch (Exception x) { failed = x.Message; try { File.WriteAllText(Path.Combine(shots, "error.txt"), x.ToString()); } catch { } }
        finally { kernel = null; if (k != null) { try { Device.Second.Settle(); Store.Save(); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { failed = "the settings could not be saved: " + x.Message; k.Log("== " + failed); } k.Free(); } }
        return power?.Ended ?? Sys.End.None;
    }
    bool lifted;

    // ---- fixed shape ----
    // The inside of the window always keeps the proportions of the layout, however it is resized: dragged, snapped, maximized or moved to a screen with another scale.
    const int Wide = Side + 800, High = 480 + Strip;
    [StructLayout(LayoutKind.Sequential)] struct Edges { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct Placing { public IntPtr Window, After; public int X, Y, W, H; public uint Flags; }
    [DllImport("user32.dll")] static extern bool AdjustWindowRectExForDpi(ref Edges r, int style, bool menu, int ex, uint dpi);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr h, int i);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
    Size Frame() { var r = new Edges(); AdjustWindowRectExForDpi(ref r, GetWindowLongW(Handle, -16), false, GetWindowLongW(Handle, -20), GetDpiForWindow(Handle)); return new(r.R - r.L, r.B - r.T); }      // title bar and borders
    static Size Shape(Size frame, double scale) { scale = Math.Max(scale, 0.5); return new(frame.Width + (int)Math.Round(Wide * scale), frame.Height + (int)Math.Round(High * scale)); }
    protected override void WndProc(ref Message m) {
        if (m.Msg == 0x214) {      // WM_SIZING: an edge or corner is dragged; the opposite one stays where it is
            var r = Marshal.PtrToStructure<Edges>(m.LParam); var f = Frame(); int side = (int)m.WParam; double w = (r.R - r.L - f.Width) / (double)Wide, h = (r.B - r.T - f.Height) / (double)High;      // 1 left, 2 right, 3 top, 6 bottom; corners are sums of these
            var n = Shape(f, side is 1 or 2 ? w : side is 3 or 6 ? h : Math.Max(w, h)); if (side is 1 or 4 or 7) r.L = r.R - n.Width; else r.R = r.L + n.Width; if (side is 3 or 4 or 5) r.T = r.B - n.Height; else r.B = r.T + n.Height;
            Marshal.StructureToPtr(r, m.LParam, false); m.Result = 1; return;
        }
        if (m.Msg == 0x46 && !IsIconic(Handle)) {      // WM_WINDOWPOSCHANGING: any other change of size; the largest fitting shape inside the space offered
            var p = Marshal.PtrToStructure<Placing>(m.LParam);
            if ((p.Flags & 1) == 0 && p.W > 0 && p.H > 0) {
                var f = Frame(); double w = (p.W - f.Width) / (double)Wide, h = (p.H - f.Height) / (double)High; var n = Shape(f, Math.Min(w, h));
                if (Math.Abs(n.Width - p.W) > 1 || Math.Abs(n.Height - p.H) > 1) { if (IsZoomed(Handle)) { p.X += (p.W - n.Width) / 2; p.Y += (p.H - n.Height) / 2; } p.W = n.Width; p.H = n.Height; Marshal.StructureToPtr(p, m.LParam, false); }
            }
        }
        base.WndProc(ref m);
    }

    // ---- window thread ----
    int slow; bool dark; double lastNow; long lastTick;
    void Refresh15() {
        var f = Interlocked.Exchange(ref newest, null);
        if (f != null) {
            var d = picture.LockBits(new Rectangle(0, 0, 800, 480), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            for (int i = 0; i < f.Length; i += 3) (f[i], f[i + 2]) = (f[i + 2], f[i]); for (int y = 0; y < 480; y++) Marshal.Copy(f, y * 2400, d.Scan0 + y * d.Stride, 2400);
            picture.UnlockBits(d); Invalidate();
        }
        if (++slow % 33 != 0) return;
        long now = Environment.TickCount64; speed = lastTick == 0 ? 1 : (shownNow - lastNow) / Math.Max(1, now - lastTick); lastNow = shownNow; lastTick = now; bool was = starting, wasOff = dark; starting = !live && !off; dark = off; string state = closing ? "saving and switching off" : failed != null ? "stopped (" + failed + ")" : off ? "ignition off" : !ignition ? "ignition off, the unit is shutting down" : starting ? $"starting {Math.Clamp((shownNow - Boot) / (fastUntil - Boot) * 100, 0, 99):f0}%" : listening ? "LISTENING to this PC's microphone" : $"{speed * 100:f0}% (right click for options)";
        Text = (factory ? "Sasanqua - factory self-check, nothing is saved - " : "Sasanqua - ") + state + (saves || factory ? "" : "   - settings are not saved, another window is open"); if (dark != wasOff) Invalidate();
        if (starting || was) Invalidate();
    }
    RectangleF Whole() { float s = Math.Min(ClientSize.Width / (Side + 800f), ClientSize.Height / (480f + Strip)); return new((ClientSize.Width - (Side + 800) * s) / 2, (ClientSize.Height - (480 + Strip) * s) / 2, (Side + 800) * s, 480 * s); }      // buttons and screen, without the strip
    RectangleF Area() { var w = Whole(); float s = w.Height / 480; return new(w.X + Side * s, w.Y, 800 * s, 480 * s); }      // the screen without the buttons
    protected override void OnPaint(PaintEventArgs e) {
        var g = e.Graphics; var r = Area(); PaintButtons(g); PaintSwitches(g); g.InterpolationMode = r.Width == 800 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear; g.PixelOffsetMode = PixelOffsetMode.Half; g.DrawImage(picture, r);
        if (starting) { float part = (float)Math.Clamp((shownNow - Boot) / (fastUntil - Boot), 0, 1); g.FillRectangle(Brushes.DimGray, r.X, r.Bottom - 6, r.Width, 6); g.FillRectangle(Brushes.DodgerBlue, r.X, r.Bottom - 6, r.Width * part, 6); }
        if (dark) { using var big = new Font("Segoe UI", Math.Max(8, r.Height / 24), FontStyle.Regular, GraphicsUnit.Pixel); TextRenderer.DrawText(g, "Ignition off", big, Rectangle.Round(r), Color.FromArgb(90, 94, 102), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter); }
    }
    (int x, int y) Point800(MouseEventArgs e) { var r = Area(); return (Math.Clamp((int)((e.X - r.X) * 800 / r.Width), 0, 799), Math.Clamp((int)((e.Y - r.Y) * 480 / r.Height), 0, 479)); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button != MouseButtons.Left) return; if (SwitchAt(e) is int c && c >= 0) { if (c == Wheel) { steering = true; Steer(e); } else if (c == Turn) Blink(e); else Flip(c); return; } if (!live) return; if (ButtonAt(e) is int b && b >= 0) { Press(b); return; } if (!Area().Contains(e.X, e.Y)) return; var (x, y) = Point800(e); at = y * 800 + x; touches.Enqueue((x, y, 1)); touched.Set(); }
    protected override void OnMouseMove(MouseEventArgs e) { if (steering) { if ((e.Button & MouseButtons.Left) != 0) { Steer(e); return; } steering = false; Invalidate(); } int o = at < 0 && held < 0 ? ButtonAt(e) : -1, h = at < 0 && held < 0 ? SwitchAt(e) : -1; if (o != over || h != hover) { over = o; hover = h; Invalidate(); } if (at < 0) return; var (x, y) = Point800(e); at = y * 800 + x; }
    protected override void OnMouseLeave(EventArgs e) { if (over >= 0 || hover >= 0) { over = hover = -1; Invalidate(); } }
    protected override void OnMouseUp(MouseEventArgs e) { if (e.Button == MouseButtons.Right) Menu(e.Location); if (e.Button != MouseButtons.Left) return; if (steering) { steering = false; Invalidate(); return; } Release(); if (at < 0) return; var (x, y) = Point800(e); at = -1; touches.Enqueue((x, y, 3)); touched.Set(); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.S) Screenshot(); }
    void Screenshot() { string f = Path.Combine(shots, $"picture_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png"); picture.Save(f, ImageFormat.Png); Text = "Sasanqua - saved " + f; slow = 0; }
}
