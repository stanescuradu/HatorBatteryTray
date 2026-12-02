// HatorBatteryTray - battery percentage of a HATOR wireless mouse in the Windows tray.
// Supported: HATOR Pulsar 3 Wireless, HATOR Quasar 3 Wireless (receiver or cable).
//
// Protocol (Compx-based receivers, VID 379A, HID interface 1, collection 5, usage page FF02):
//   17-byte output/input reports, report ID 0x08:
//     [08][cmd][00][addr hi][addr lo][len][data...][checksum = 0x55 - sum(bytes 0..15)]
//   cmd 0x03 -> data[0] = 1 when the mouse is linked to the receiver (0 while the mouse sleeps)
//   cmd 0x04 -> data[0] = battery %, data[1] = 1 while charging
//   cmd 0x08 -> read config memory, cmd 0x07 -> write config memory (Quasar 3 lighting, see Hid.LightsOff)
//
// Quasar 3 only: turns the mouse lighting off before sleep / shutdown and restores it after
// wake / at startup (otherwise the mouse keeps its lights on, or flickers on the cable, while the PC is off).
using System;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

class Model {
    public string Pid, Name;
    public bool Wired, Lights;
    public Model(string pid, string name, bool wired, bool lights) { Pid = pid; Name = name; Wired = wired; Lights = lights; }
}

static class Hid {
    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll")] static extern bool HidD_SetOutputReport(SafeFileHandle h, byte[] b, int len);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr h, int f);
    [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref SP_DID d2);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref SP_DID d, IntPtr det, int sz, out int req, IntPtr di);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFile(string n, uint a, uint s, IntPtr sa, uint c, uint f, IntPtr t);
    [StructLayout(LayoutKind.Sequential)] struct SP_DID { public int cbSize; public Guid g; public int f; public IntPtr r; }

    // On the cable the Quasar 3 is its own USB device; it is preferred over the receiver.
    static readonly Model[] Models = {
        new Model("0cef", "Quasar 3 Wireless", true,  true),
        new Model("0ceb", "Quasar 3 Wireless", true,  true),
        new Model("0cf0", "Quasar 3 Wireless", false, true),
        new Model("3907", "Pulsar 3 Wireless", false, false),
    };

    public static volatile Model Current;   // model of the device last found

    static string FindPath(out Model model) {
        string best = null; model = null; int bestRank = int.MaxValue;
        Guid g; HidD_GetHidGuid(out g);
        IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12);
        try {
            for (int i = 0; ; i++) {
                var did = new SP_DID(); did.cbSize = Marshal.SizeOf(did);
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref did)) return best;
                int req; SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out req, IntPtr.Zero);
                IntPtr det = Marshal.AllocHGlobal(req);
                Marshal.WriteInt32(det, IntPtr.Size == 8 ? 8 : 6);
                SetupDiGetDeviceInterfaceDetail(set, ref did, det, req, out req, IntPtr.Zero);
                string p = Marshal.PtrToStringUni(new IntPtr(det.ToInt64() + 4));
                Marshal.FreeHGlobal(det);
                string l = p.ToLowerInvariant();
                if (!l.Contains("vid_379a") || !l.Contains("mi_01&col05")) continue;
                for (int m = 0; m < Models.Length && m < bestRank; m++) {
                    if (l.Contains("pid_" + Models[m].Pid)) { best = p; model = Models[m]; bestRank = m; break; }
                }
            }
        } finally { SetupDiDestroyDeviceInfoList(set); }
    }

    static string FindPath() {
        Model m; string p = FindPath(out m);
        Current = m;
        return p;
    }

    static readonly object io = new object();
    // Enumerating all HID devices is slow (~0.1-0.3 s), and before sleep there is little time,
    // so the path is remembered and looked up again when it can no longer be opened.
    public static string cachedPath;

    static bool CanOpen(string path) {
        using (var h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero)) return !h.IsInvalid;
    }

    // Sends one 17-byte report (checksum added here) and waits for the reply with the same cmd.
    // Reads and writes use separate handles; the read handle is overlapped so a read can time out.
    static byte[] Transact(byte[] pkt, int timeoutMs) {
        lock (io) {
            bool fresh = cachedPath == null;
            string path = cachedPath ?? (cachedPath = FindPath());
            if (path == null) return null;
            if (!fresh && !CanOpen(path)) { path = cachedPath = FindPath(); if (path == null) return null; }
            using (var wr = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            using (var rh = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero)) {
                if (wr.IsInvalid || rh.IsInvalid) { cachedPath = null; return null; }
                using (var rd = new FileStream(rh, FileAccess.Read, 17, true)) {
                    var r = new byte[17]; Array.Copy(pkt, r, Math.Min(16, pkt.Length));
                    int s = 0; for (int i = 0; i < 16; i++) s += r[i];
                    r[16] = (byte)(0x55 - s);
                    if (!HidD_SetOutputReport(wr, r, 17)) return null;
                    var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                    while (true) {
                        int left = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                        if (left <= 0) return null;
                        var b = new byte[17];
                        var t = rd.ReadAsync(b, 0, 17);
                        if (!t.Wait(left)) return null;  // disposing the stream cancels the read
                        if (t.Result >= 17 && b[0] == 0x08 && b[1] == r[1]) return b;
                    }
                }
            }
        }
    }

    // ---- Battery ----

    public enum State { Ok, Asleep, NoReceiver }

    public static State Read(out int pct, out bool charging) {
        pct = 0; charging = false;
        // refresh the remembered device on every poll: catches receiver <-> cable switches
        string found = FindPath();
        lock (io) cachedPath = found;
        if (found == null) return State.NoReceiver;
        var bat = Transact(new byte[] { 0x08, 0x04 }, 800);
        if (bat == null || bat[5] < 2 || bat[6] == 0 || bat[6] > 100) return State.Asleep;
        pct = bat[6];
        charging = bat[7] == 1;
        return State.Ok;
    }

    // ---- Lighting (Quasar 3) ----
    // Bottom RGB: 7 bytes at 0xA0 = mode, R, G, B, brightness, speed, checksum (0x55 - sum of the 6).
    // Wheel light ("DPI Light"): at 0x4C, stored as [mode][0x55 - mode].
    // Mode 0 = off. These are the same blocks the official HATOR MouseHUB software writes.
    const int LedAddr = 0xA0, LedLen = 7, WheelAddr = 0x4C;
    public static readonly string SavedFile = Path.Combine(
        Path.GetDirectoryName(Application.ExecutablePath), "saved_lighting.bin");

    static byte LedSum(byte[] d) { int s = 0; for (int i = 0; i < 6; i++) s += d[i]; return (byte)(0x55 - s); }

    static byte[] ReadLed() {
        var b = Transact(new byte[] { 0x08, 0x08, 0, 0, LedAddr, LedLen }, 1000);
        if (b == null || b[4] != LedAddr) return null;
        var d = new byte[LedLen]; Array.Copy(b, 6, d, 0, LedLen);
        return d[6] == LedSum(d) ? d : null;
    }

    static bool WriteLed(byte[] d, bool verify) {
        var pkt = new byte[6 + LedLen];
        pkt[0] = 0x08; pkt[1] = 0x07; pkt[4] = LedAddr; pkt[5] = LedLen;
        Array.Copy(d, 0, pkt, 6, LedLen);
        if (Transact(pkt, 1000) == null) return false;
        if (!verify) return true;
        var back = ReadLed();
        if (back == null) return false;
        for (int i = 0; i < LedLen; i++) if (back[i] != d[i]) return false;
        return true;
    }

    static byte[] ReadWheel() {
        var b = Transact(new byte[] { 0x08, 0x08, 0, 0, WheelAddr, 2 }, 1000);
        if (b == null || b[4] != WheelAddr || (byte)(b[6] + b[7]) != 0x55) return null;
        return new byte[] { b[6], b[7] };
    }

    static bool WriteWheel(byte mode, bool verify) {
        if (Transact(new byte[] { 0x08, 0x07, 0, 0, WheelAddr, 2, mode, (byte)(0x55 - mode) }, 1000) == null) return false;
        if (!verify) return true;
        var back = ReadWheel();
        return back != null && back[0] == mode;
    }

    // Saved file: the 7-byte bottom block + 1 byte wheel mode.
    static byte[] LoadSaved() {
        try {
            var s = File.ReadAllBytes(SavedFile);
            if (s.Length != LedLen + 1 || s[6] != LedSum(s)) return null;
            return s;
        } catch { return null; }
    }

    // Before sleep / shutdown: remember the user's lighting, then switch it off.
    // Only parts that are on are written; lights the user turned off are left alone.
    // Time is short here, so the writes are not read back (the mouse still acknowledges each one).
    public static string LastDetail = "";
    public static bool LightsOff() {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        LastDetail = "";
        var led = ReadLed();
        LastDetail += "read bottom " + (led != null ? "ok" : "no reply") + " @" + sw.ElapsedMilliseconds + "ms";
        if (led == null) return false;      // mouse asleep: its lights are off anyway
        var wheel = ReadWheel();
        LastDetail += ", read wheel " + (wheel != null ? "ok" : "no reply") + " @" + sw.ElapsedMilliseconds + "ms";
        if (wheel == null) return false;
        if (led[0] == 0 && wheel[0] == 0) return true;   // already off
        // If an earlier restore never happened, keep the saved values for the parts that are off now.
        var saved = File.Exists(SavedFile) ? LoadSaved() : null;
        var keep = new byte[LedLen + 1];
        Array.Copy(led[0] == 0 && saved != null ? saved : led, keep, LedLen);
        keep[LedLen] = wheel[0] == 0 && saved != null ? saved[LedLen] : wheel[0];
        File.WriteAllBytes(SavedFile, keep);
        bool ok = true;
        if (wheel[0] != 0) {
            bool w = WriteWheel(0, false); ok &= w;
            LastDetail += ", wrote wheel " + (w ? "ok" : "FAILED") + " @" + sw.ElapsedMilliseconds + "ms";
        }
        if (led[0] != 0) {
            var off = (byte[])led.Clone(); off[0] = 0; off[6] = LedSum(off);
            bool l = WriteLed(off, false); ok &= l;
            LastDetail += ", wrote bottom " + (l ? "ok" : "FAILED") + " @" + sw.ElapsedMilliseconds + "ms";
        }
        return ok;
    }

    // After wake / at startup: put the saved lighting back. True when nothing is left to do.
    // A part is restored only if it is still off, so a change made meanwhile in MouseHUB is kept.
    public static string RestoreDetail = "";
    public static bool RestoreLights() {
        RestoreDetail = "";
        if (!File.Exists(SavedFile)) return true;
        var saved = LoadSaved();
        if (saved == null) { File.Delete(SavedFile); return true; }   // never restore a broken value
        var led = ReadLed();
        var wheel = led == null ? null : ReadWheel();
        if (led == null || wheel == null) { RestoreDetail = "mouse not answering (move it)"; return false; }
        var ledSaved = new byte[LedLen]; Array.Copy(saved, ledSaved, LedLen);
        if (led[0] == 0 && ledSaved[0] != 0 && !WriteLed(ledSaved, true)) { RestoreDetail = "bottom write failed"; return false; }
        if (wheel[0] == 0 && saved[LedLen] != 0 && !WriteWheel(saved[LedLen], true)) { RestoreDetail = "wheel write failed"; return false; }
        File.Delete(SavedFile);
        return true;
    }

    // Short log next to the exe, so sleep / shutdown behaviour can be checked afterwards.
    public static void Log(string msg) {
        try {
            string f = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "HatorBatteryTray.log");
            if (File.Exists(f) && new FileInfo(f).Length > 100000) File.Delete(f);
            File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + msg + Environment.NewLine);
        } catch { }
    }
}

class TrayApp : ApplicationContext {
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string AppName = "HatorBatteryTray";
    const string SettingsKey = @"Software\HatorBatteryTray";
    readonly NotifyIcon tray = new NotifyIcon();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly ToolStripMenuItem autostart = new ToolStripMenuItem("Start with Windows");
    readonly ToolStripMenuItem lightsItem = new ToolStripMenuItem("Lights off during sleep / shutdown");
    bool warnedLow;
    IntPtr lastIcon = IntPtr.Zero;

    // HKCU\Software\HatorBatteryTray, value LightsOff (1 = on, the default).
    static bool LightsOffEnabled {
        get {
            using (var k = Registry.CurrentUser.OpenSubKey(SettingsKey)) {
                return k == null || !(k.GetValue("LightsOff") is int) || (int)k.GetValue("LightsOff") != 0;
            }
        }
        set {
            using (var k = Registry.CurrentUser.CreateSubKey(SettingsKey)) k.SetValue("LightsOff", value ? 1 : 0, RegistryValueKind.DWord);
        }
    }

    static string MouseName { get { var m = Hid.Current; return m != null ? m.Name : "HATOR mouse"; } }
    static bool LightsSupported { get { var m = Hid.Current; return m != null && m.Lights; } }

    // Wireless mice go into power saving a few seconds after the last movement; the receiver can't
    // read the battery then. That is not "off": the last value read is kept for a while.
    int lastPct = -1;
    bool lastCharging;
    DateTime lastOk = DateTime.MinValue, lastHoverUpdate = DateTime.MinValue;
    const int NormalIntervalMs = 60 * 1000;   // poll every minute when reads succeed
    const int RetryIntervalMs = 10 * 1000;    // after a failed read, try again sooner
    static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(30);

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    readonly PowerWatcher power;
    readonly Control invoker = new Control();
    readonly System.Windows.Forms.Timer restoreTimer = new System.Windows.Forms.Timer();

    public TrayApp() {
        // The power callback runs on a system thread; timers must be started on this (UI) thread,
        // so wake events are marshalled through a control created here.
        invoker.CreateControl();
        var forceHandle = invoker.Handle;

        var menu = new ContextMenuStrip();
        menu.Items.Add("Refresh", null, (s, e) => Update());
        autostart.Checked = IsAutostart();
        autostart.Click += (s, e) => { SetAutostart(!autostart.Checked); autostart.Checked = IsAutostart(); };
        menu.Items.Add(autostart);
        lightsItem.Checked = LightsOffEnabled;
        lightsItem.Visible = false;   // shown once a mouse that supports it (Quasar 3) is found
        lightsItem.Click += (s, e) => { LightsOffEnabled = !LightsOffEnabled; lightsItem.Checked = LightsOffEnabled; };
        menu.Items.Add(lightsItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (s, e) => { tray.Visible = false; Application.Exit(); });
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) Update(); };
        // Hovering the icon means the mouse is moving, so it is awake: a good moment to read it.
        tray.MouseMove += (s, e) => {
            if ((DateTime.UtcNow - lastHoverUpdate).TotalSeconds < 5) return;
            lastHoverUpdate = DateTime.UtcNow;
            Update();
        };
        tray.Visible = true;

        // Sleep: the WM_POWERBROADCAST message is only a notice and can arrive after USB is already
        // suspending (or even after wake), so the suspend callback is used; the message is a fallback.
        SuspendCallback.Register(() => OnSuspend("callback"), () => invoker.BeginInvoke((Action)(() => OnResume("callback"))));
        power = new PowerWatcher(() => { if (!SuspendCallback.Registered) OnSuspend("message"); },
                                 () => OnResume("message"), OnShutdown);
        restoreTimer.Interval = 3000;
        restoreTimer.Tick += (s, e) => TryRestore();
        if (File.Exists(Hid.SavedFile)) restoreTimer.Start();

        timer.Interval = NormalIntervalMs;
        timer.Tick += (s, e) => Update();
        timer.Start();
        Update();
    }

    // ---- Lights off during sleep / shutdown ----

    volatile bool suspended;
    readonly object offLock = new object();
    DateTime lastOff = DateTime.MinValue;
    int restoring;
    DateTime lastRestoreLog = DateTime.MinValue;

    void OnSuspend(string source) { suspended = true; LightsOffNow("sleep (" + source + ")"); }
    void OnShutdown() { suspended = true; LightsOffNow("shutdown"); }

    // Synchronous: it must finish before USB powers down (~0.15 s in practice).
    void LightsOffNow(string why) {
        if (!LightsOffEnabled || !LightsSupported) return;   // a pending restore still runs
        lock (offLock) {
            if ((DateTime.UtcNow - lastOff).TotalSeconds < 30) return;   // already done by the other path
            lastOff = DateTime.UtcNow;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool ok;
            try { ok = Hid.LightsOff(); } catch (Exception ex) { ok = false; Hid.Log("error: " + ex.Message); }
            Hid.Log(why + ": lights off " + (ok ? "OK" : "FAILED") + " in " + sw.ElapsedMilliseconds + " ms  [" + Hid.LastDetail + "]");
        }
    }

    void OnResume(string source) {
        if (suspended) Hid.Log("wake (" + source + ")");
        suspended = false;
        Hid.cachedPath = null;   // the receiver can be re-enumerated after sleep
        lock (offLock) lastOff = DateTime.MinValue;
        if (File.Exists(Hid.SavedFile)) restoreTimer.Start();
    }

    // The mouse only answers once it is moved after wake: retry every 3 s until the lights are back.
    void TryRestore() {
        bool logNow = (DateTime.UtcNow - lastRestoreLog).TotalSeconds >= 30;
        if (suspended) return;
        if (Interlocked.Exchange(ref restoring, 1) == 1) return;
        if (logNow) lastRestoreLog = DateTime.UtcNow;
        var ui = SynchronizationContext.Current;
        ThreadPool.QueueUserWorkItem(_ => {
            bool done;
            bool hadFile = File.Exists(Hid.SavedFile);
            try { done = Hid.RestoreLights(); } catch (Exception ex) { done = false; Hid.RestoreDetail = "error: " + ex.Message; }
            if (done && hadFile) Hid.Log("lights restored");
            else if (!done && logNow) Hid.Log("restore: not yet - " + Hid.RestoreDetail);
            ui.Post(__ => { if (done) restoreTimer.Stop(); restoring = 0; }, null);
        });
    }

    // ---- Battery display ----

    int busy;

    // Queries the mouse on a worker thread so the tray never freezes.
    void Update() {
        if (Interlocked.Exchange(ref busy, 1) == 1) return;
        var ui = SynchronizationContext.Current;
        ThreadPool.QueueUserWorkItem(_ => {
            int pct = 0; bool charging = false;
            Hid.State st;
            try {
                st = Hid.Read(out pct, out charging);
                // a mouse that is just waking up may miss one or two queries: retry a few times
                for (int i = 0; i < 3 && st == Hid.State.Asleep; i++) {
                    Thread.Sleep(400);
                    st = Hid.Read(out pct, out charging);
                }
            } catch { st = Hid.State.NoReceiver; }
            int p = st == Hid.State.Ok ? pct : st == Hid.State.Asleep ? -1 : -2;
            bool c = charging;
            ui.Post(__ => { try { Show(p, c); } finally { busy = 0; } }, null);
        });
    }

    void Show(int pct, bool charging) {
        lightsItem.Visible = LightsSupported;
        string text; Color color; string tip;
        timer.Interval = pct >= 0 ? NormalIntervalMs : RetryIntervalMs;
        if (pct >= 0) { lastPct = pct; lastCharging = charging; lastOk = DateTime.UtcNow; }
        else if (pct == -1 && lastPct >= 0 && DateTime.UtcNow - lastOk < StaleAfter) {
            // power saving: keep the last value instead of showing "-"
            int mins = (int)(DateTime.UtcNow - lastOk).TotalMinutes;
            tray.Text = Trim(string.Format("{0}: {1}%, read {2}", MouseName, lastPct, mins < 1 ? "just now" : mins + " min ago"));
            SetIcon(lastPct.ToString(), LevelColor(lastPct, false));
            return;
        }
        if (pct == -2) { text = "?"; color = Color.Gray; tip = "HATOR mouse: receiver not found"; }
        else if (pct == -1) { text = "-"; color = Color.Gray; tip = MouseName + ": off / sleeping (move it)"; }
        else {
            text = pct.ToString();
            color = LevelColor(pct, charging);
            tip = string.Format("{0}: {1}%{2}", MouseName, pct, charging ? ", charging" : "");
            if (pct <= 15 && !charging && !warnedLow) {
                warnedLow = true;
                tray.ShowBalloonTip(5000, MouseName + " battery low", "Battery at " + pct + "%. Time to charge.", ToolTipIcon.Warning);
            }
            if (pct > 25 || charging) warnedLow = false;
        }
        tray.Text = Trim(tip);
        SetIcon(text, color);
    }

    static string Trim(string s) { return s.Length > 63 ? s.Substring(0, 63) : s; }   // NotifyIcon limit

    static Color LevelColor(int pct, bool charging) {
        if (charging) return Color.FromArgb(80, 170, 255);
        return pct > 50 ? Color.FromArgb(60, 220, 120) : pct > 20 ? Color.FromArgb(255, 200, 0) : Color.FromArgb(255, 70, 70);
    }

    void SetIcon(string text, Color color) {
        using (var bmp = new Bitmap(32, 32))
        using (var g = Graphics.FromImage(bmp)) {
            g.Clear(Color.Transparent);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            float size = text.Length >= 3 ? 15f : 21f;
            using (var font = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(color)) {
                var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(text, font, brush, new RectangleF(-4, 0, 40, 33), sf);
            }
            IntPtr h = bmp.GetHicon();
            tray.Icon = Icon.FromHandle(h);
            if (lastIcon != IntPtr.Zero) DestroyIcon(lastIcon);
            lastIcon = h;
        }
    }

    static bool IsAutostart() {
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(AppName) != null;
    }
    static void SetAutostart(bool on) {
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true)) {
            if (on) k.SetValue(AppName, "\"" + Application.ExecutablePath + "\"");
            else k.DeleteValue(AppName, false);
        }
    }
}

// Hidden top-level window: only top-level windows get sleep / wake / shutdown broadcasts.
class PowerWatcher : NativeWindow {
    const int WM_QUERYENDSESSION = 0x11, WM_ENDSESSION = 0x16, WM_POWERBROADCAST = 0x218;
    const int PBT_APMSUSPEND = 0x4, PBT_APMRESUMESUSPEND = 0x7, PBT_APMRESUMEAUTOMATIC = 0x12;
    readonly Action suspend, resume, shutdown;

    public PowerWatcher(Action suspend, Action resume, Action shutdown) {
        this.suspend = suspend; this.resume = resume; this.shutdown = shutdown;
        CreateHandle(new CreateParams { Caption = "HatorBatteryTrayPower" });
    }

    protected override void WndProc(ref Message m) {
        if (m.Msg == WM_POWERBROADCAST) {
            int ev = m.WParam.ToInt32();
            if (ev == PBT_APMSUSPEND) suspend();
            else if (ev == PBT_APMRESUMEAUTOMATIC || ev == PBT_APMRESUMESUSPEND) resume();
            m.Result = (IntPtr)1;
            return;
        }
        if (m.Msg == WM_QUERYENDSESSION) { m.Result = (IntPtr)1; return; }
        if (m.Msg == WM_ENDSESSION && m.WParam != IntPtr.Zero) shutdown();
        base.WndProc(ref m);
    }
}

// PowerRegisterSuspendResumeNotification: Windows calls this during the sleep transition, before
// devices are powered down (unlike WM_POWERBROADCAST, which can arrive too late).
static class SuspendCallback {
    delegate uint Routine(IntPtr context, uint type, IntPtr setting);
    [StructLayout(LayoutKind.Sequential)] struct Params { public Routine Callback; public IntPtr Context; }
    [DllImport("powrprof.dll")] static extern uint PowerRegisterSuspendResumeNotification(uint flags, ref Params p, out IntPtr handle);
    static Routine keep;   // keeps the delegate alive for the lifetime of the process
    static IntPtr handle;
    public static bool Registered;

    public static void Register(Action suspend, Action resume) {
        keep = (ctx, type, setting) => {
            try {
                if (type == 0x4) suspend();
                else if (type == 0x7 || type == 0x12) resume();
            } catch { }
            return 0;
        };
        var p = new Params { Callback = keep, Context = IntPtr.Zero };
        uint r = PowerRegisterSuspendResumeNotification(2 /* DEVICE_NOTIFY_CALLBACK */, ref p, out handle);
        Registered = r == 0;
        if (!Registered) Hid.Log("could not register the sleep callback (error " + r + ")");
    }
}

static class Program {
    [STAThread]
    static void Main() {
        bool created;
        using (new Mutex(true, "HatorBatteryTray_single", out created)) {
            if (!created) return;
            Application.EnableVisualStyles();
            Application.Run(new TrayApp());
        }
    }
}
