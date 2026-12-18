using System.Net; using System.Net.Sockets; using System.Net.WebSockets; using System.Security.Cryptography;
using System.Text; using System.Text.Json; using System.Runtime.InteropServices; using SharpDX.DirectInput;

// Reads the wheel, sends it to the game's page on this PC only, and turns what the game sends back into force.
class Settings {
    public string Device { get; set; } = "G29"; public string Throttle { get; set; } = "Z"; public string Brake { get; set; } = "RotationZ"; public string Clutch { get; set; } = "Y";
    public double MaxForce { get; set; } = 0.35; public double Pull { get; set; } = 1; public double Detail { get; set; } = 1; public double Road { get; set; } = 0.12; public double Angle { get; set; } = 360; public double Stop { get; set; } = 0.6; public double Center { get; set; } = 0;
    public int DamperMax { get; set; } = 60; public int DamperMin { get; set; } = 25; public double DeadSpot { get; set; } = 0.08;
    public bool Invert { get; set; } public int Port { get; set; } = 8765;
}
class Tel { public bool active { get; set; } public double sat { get; set; } public double detail { get; set; } public double speed { get; set; } public double shake { get; set; } }

static class Program {
    static readonly string Dir = AppContext.BaseDirectory;
    static Settings cfg = new(); static DateTime cfgTime; static Joystick wheel; static Effect force, damper;
    static volatile Tel tel = new(); static long telTick; static readonly object gate = new();
    static volatile int mask, hat = -1;
    static int x = 32767, t = 65535, b = 65535, clutch = -1; static bool fresh = true; static bool[] btn = new bool[128];
    static readonly string[] others = { "Y", "RotationX", "RotationY", "Slider0", "Slider1" }; static readonly int[] began = { -1, -1, -1, -1, -1 }; static readonly bool[] told = new bool[5];
    const string Origin = "https://cfx-nui-jgo-wheel";
    [DllImport("winmm.dll")] static extern int timeBeginPeriod(int ms);

    // Windows slows the timers of minimized programs to about 64 a second unless told not to.
    [StructLayout(LayoutKind.Sequential)] struct Throttle { public uint Version, Control, State; }
    [DllImport("kernel32.dll")] static extern bool SetProcessInformation(IntPtr p, int what, ref Throttle t, int size);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    static void Log(string s) { try { lock (gate) File.AppendAllText(Path.Combine(Dir, "wheel.log"), $"{DateTime.Now:HH:mm:ss.fff} {s}\r\n"); } catch { } }
    static void Load() {
        try {
            var f = Path.Combine(Dir, "settings.json"); var w = File.GetLastWriteTime(f); if (w == cfgTime) return;
            cfg = JsonSerializer.Deserialize<Settings>(File.ReadAllText(f)); cfgTime = w; Log("settings read: " + JsonSerializer.Serialize(cfg));
        } catch (Exception e) { Log("settings: " + e.Message); }
    }
    static int Axis(JoystickState s, string n) => n switch { "X" => s.X, "Y" => s.Y, "Z" => s.Z, "RotationX" => s.RotationX, "RotationY" => s.RotationY, "RotationZ" => s.RotationZ, "Slider0" => s.Sliders[0], "Slider1" => s.Sliders[1], _ => 65535 };

    [STAThread] static void Main() {
        using var one = new Mutex(true, "JGoWheel", out bool first); if (!first) return;
        Log("---- start"); Load(); timeBeginPeriod(1);
        var th = new Throttle { Version = 1, Control = 4, State = 0 }; Log("timers kept fast: " + SetProcessInformation(GetCurrentProcess(), 4, ref th, 12));
        var form = new Form { Text = "JGo wheel", Size = new Size(380, 150), WindowState = FormWindowState.Minimized, FormBorderStyle = FormBorderStyle.FixedSingle, MaximizeBox = false };
        var label = new Label { Dock = DockStyle.Fill, Padding = new Padding(12), Text = "Close this window to turn the wheel off." }; form.Controls.Add(label);
        _ = form.Handle;
        var di = new DirectInput();
        foreach (var d in di.GetDevices(DeviceClass.GameControl, DeviceEnumerationFlags.AttachedOnly)) {
            Log($"device {d.InstanceName} {d.InstanceGuid}");
        }
        handle = form.Handle; dinput = di;
        bool run = true;
        new Thread(() => Loop(() => run)) { IsBackground = true, Priority = ThreadPriority.Highest }.Start();
        new Thread(() => Push(() => run)) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
        new Thread(Serve) { IsBackground = true }.Start();
        Application.Run(form);
        run = false; Thread.Sleep(50);
        try { force?.Stop(); damper?.Stop(); wheel?.Unacquire(); reader?.Unacquire(); } catch { }
        Log("stopped");
    }
    static IntPtr handle; static DirectInput dinput; static Joystick reader; static string lastState = "";
    static void State(string t) { if (t != lastState) { Log(t); lastState = t; } }
    // Two hands on the wheel: one only reads and shares, the other owns the force. The game may hold the force; keep asking.
    static void Open() {
        var d = dinput.GetDevices(DeviceClass.GameControl, DeviceEnumerationFlags.AttachedOnly).FirstOrDefault(i => i.InstanceName.Contains(cfg.Device));
        if (d == null) { reader = null; wheel = null; force = null; damper = null; State("no wheel"); return; }
        if (reader == null) {
            reader = new Joystick(dinput, d.InstanceGuid); reader.SetCooperativeLevel(handle, CooperativeLevel.NonExclusive | CooperativeLevel.Background); reader.Acquire(); fresh = true;
        }
        if (force != null) return;
        try {
            try { wheel?.Unacquire(); wheel?.Dispose(); } catch { }
            wheel = new Joystick(dinput, d.InstanceGuid); wheel.SetCooperativeLevel(handle, CooperativeLevel.Exclusive | CooperativeLevel.Background);
            wheel.Properties.AutoCenter = false; wheel.Acquire();
            var f = new Effect(wheel, EffectGuid.ConstantForce, new EffectParameters { Duration = -1, Flags = EffectFlags.Cartesian | EffectFlags.ObjectOffsets, Gain = 10000, TriggerButton = -1, Axes = new[] { 0 }, Directions = new[] { 1 }, Parameters = new ConstantForce { Magnitude = 0 } }); f.Start();
            var m = new Effect(wheel, EffectGuid.Damper, Damp(0)); m.Start();
            damper = m; force = f; State("force: ours");
        } catch (Exception e) { force = null; damper = null; State("force: not ours, " + e.Message.Split('\n')[0]); }
    }
    static EffectParameters Damp(int c) => new() { Duration = -1, Flags = EffectFlags.Cartesian | EffectFlags.ObjectOffsets, Gain = 10000, TriggerButton = -1, Axes = new[] { 0 }, Directions = new[] { 0 },
        Parameters = new ConditionSet { Conditions = new[] { new Condition { PositiveCoefficient = c, NegativeCoefficient = c, PositiveSaturation = 10000, NegativeSaturation = 10000 } } } };

    // 250 times a second; the game's numbers arrive once a frame and are smoothed between.
    static void Loop(Func<bool> run) {
        double smooth = 0, phase = 0; int n = 0; long lastErr = -5000;
        while (run()) {
            Thread.Sleep(4);
            try {
                if (reader == null || force == null) { if (Environment.TickCount64 - lastErr > 2000) { lastErr = Environment.TickCount64; Open(); } if (reader == null) continue; }
                reader.Poll(); var s = reader.GetCurrentState(); x = s.X; int rt = Axis(s, cfg.Throttle), rb = Axis(s, cfg.Brake);
                // A fresh wheel reports both pedals halfway until it is touched.
                if (fresh && !(rt == 32767 && rb == 32767)) fresh = false;
                t = fresh ? 65535 : rt; b = fresh ? 65535 : rb;
                // The clutch counts once it has moved: untouched it reports halfway, and a missing axis reports 0.
                int rc = Axis(s, cfg.Clutch); if (clutch < 0 && rc != 32767 && rc != 0) Log("clutch first seen at " + rc); if (clutch >= 0 || (rc != 32767 && rc != 0)) clutch = rc;
                // Say once which other axes move, so a pedal can be found by pressing it.
                for (int i = 0; i < others.Length; i++) { int v = Axis(s, others[i]); if (began[i] < 0) began[i] = v; else if (!told[i] && Math.Abs(v - began[i]) > 3000) { told[i] = true; Log($"axis {others[i]} moved from {began[i]} to {v}"); } }
                int bits = 0; for (int i = 0; i < Math.Min(31, s.Buttons.Length); i++) if (s.Buttons[i]) bits |= 1 << i; mask = bits;
                int pov = s.PointOfViewControllers.Length > 0 ? s.PointOfViewControllers[0] : -1; hat = pov < 0 || pov >= 36000 ? -1 : (pov + 2250) / 4500 % 8;
                for (int i = 0; i < s.Buttons.Length; i++) { if (s.Buttons[i] && !btn[i]) Log("button " + i); btn[i] = s.Buttons[i]; }
                reads++; if (++n % 250 == 0) Load();
                if (n % 250 == 0 && Environment.TickCount64 - telTick < 500) Log($"x {x} t {t} b {b} c {clutch} sat {tel.sat:F2} detail {tel.detail:F2} shake {tel.shake:F2} speed {tel.speed:F1} force {wantF}, {reads} reads {writes} writes"); if (n % 250 == 0) { reads = 0; writes = 0; }
                var d = tel; bool live = d.active && Environment.TickCount64 - telTick < 200;
                double f = live ? Math.Clamp(d.sat, -1, 1) * cfg.Pull + Math.Clamp(d.detail, -1, 1) * cfg.Detail * 0.4 : 0;
                if (cfg.Invert) f = -f;
                smooth += (f - smooth) * 0.35;
                double o = Math.Clamp(smooth, -1, 1) * Math.Clamp(cfg.MaxForce, 0, 1);
                // Road texture: faster with speed, with a second, uneven beat so it does not hum.
                if (live && d.shake > 0) {
                    phase += 0.0048 * 2 * Math.PI * Math.Clamp(6 + d.speed * 0.7, 8, 32);
                    o += (Math.Sin(phase) * 0.7 + Math.Sin(phase * 0.37) * 0.3) * Math.Clamp(d.shake, 0, 1) * Math.Clamp(cfg.Road, 0, 0.4);
                }
                if (Math.Abs(o) > 0.004) o += Math.Sign(o) * cfg.DeadSpot * Math.Min(1, Math.Abs(o) / 0.03);
                // Centering: a gentle pull back to straight at any speed, growing with how far the wheel is turned (his wish).
                double turnedNow = (x - 32767.5) / 32767.5 * 450;
                if (live) o += (cfg.Invert ? 1 : -1) * Math.Clamp(turnedNow / (cfg.Angle / 2), -1, 1) * Math.Clamp(cfg.Center, 0, 0.3);
                // The stop: past full lock the wheel is pushed back, harder the further it goes, over about 25 degrees.
                double turned = (x - 32767.5) / 32767.5 * 450, over = Math.Abs(turned) - cfg.Angle / 2;
                if (live && over > 0) o += (cfg.Invert ? 1 : -1) * Math.Sign(turned) * Math.Min(Math.Clamp(cfg.Stop, 0, 0.8), over / 25 * 0.6);
                wantF = (int)(Math.Clamp(o, -1, 1) * 10000);
                wantD = live ? Math.Clamp((int)(100 * (cfg.DamperMin + (cfg.DamperMax - cfg.DamperMin) * Math.Max(0, 1 - d.speed / 6.4))), 0, 10000) : 0;
                if (failed != null) throw failed;
            } catch (Exception e) {
                State("lost: " + e.Message.Split('\n')[0]); failed = null; force = null; damper = null; tel = new Tel();
                if (!e.Message.Contains("NotExclusive")) { try { reader?.Dispose(); } catch { } reader = null; }
            }
        }
    }
    static volatile int wantF, wantD, reads, writes; static volatile Exception failed;
    static void Push(Func<bool> run) {
        Effect seen = null; int lastF = 0, lastD = -1;
        while (run()) {
            var f = force; var m = damper;
            if (f == null || m == null || failed != null) { seen = null; Thread.Sleep(5); continue; }
            if (f != seen) { seen = f; lastF = int.MinValue; lastD = -1; }
            try {
                int F = wantF, D = wantD; bool sent = false;
                if (F != lastF) { f.SetParameters(new EffectParameters { Parameters = new ConstantForce { Magnitude = F } }, EffectParameterFlags.TypeSpecificParameters); lastF = F; writes++; sent = true; }
                if (Math.Abs(D - lastD) > 400 || (D == 0 && lastD != 0)) { m.SetParameters(Damp(D), EffectParameterFlags.TypeSpecificParameters); lastD = D; sent = true; }
                if (!sent) Thread.Sleep(1);
            } catch (Exception e) { failed = e; }
        }
    }
    // The menu may change these numbers and nothing else, inside these limits.
    static void Apply(JsonElement e) {
        double N(string k, double lo, double hi, double was) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? Math.Clamp(v.GetDouble(), lo, hi) : was;
        cfg.MaxForce = N("MaxForce", 0, 0.8, cfg.MaxForce); cfg.Road = N("Road", 0, 0.4, cfg.Road); cfg.Detail = N("Detail", 0, 5, cfg.Detail);
        cfg.Angle = N("Angle", 180, 900, cfg.Angle); cfg.DamperMin = (int)N("DamperMin", 0, 100, cfg.DamperMin); cfg.DamperMax = Math.Max(cfg.DamperMin, 60);
        cfg.Center = N("Center", 0, 0.3, cfg.Center);
        Log($"menu: force {cfg.MaxForce:F2} road {cfg.Road:F2} detail {cfg.Detail:F1} damper {cfg.DamperMin} angle {cfg.Angle} center {cfg.Center:F2}");
    }
    static void Serve() {
        var l = new TcpListener(IPAddress.Loopback, cfg.Port); l.Start(); Log("listening on this PC, port " + cfg.Port);
        while (true) { var c = l.AcceptTcpClient(); _ = Task.Run(() => Client(c)); }
    }
    // Only our own game page may connect; any other page or site is turned away.
    static async Task Client(TcpClient c) {
        try {
            c.NoDelay = true; using var st = c.GetStream(); var buf = new byte[8192]; int got = 0;
            while (got < buf.Length) { int r = await st.ReadAsync(buf.AsMemory(got)); if (r == 0) return; got += r; if (Encoding.ASCII.GetString(buf, 0, got).Contains("\r\n\r\n")) break; }
            var h = Encoding.ASCII.GetString(buf, 0, got).Split("\r\n").Where(a => a.Contains(':')).GroupBy(a => a[..a.IndexOf(':')].ToLower()).ToDictionary(g => g.Key, g => g.First()[(g.First().IndexOf(':') + 1)..].Trim());
            h.TryGetValue("origin", out var origin);
            if (origin != Origin || !h.TryGetValue("sec-websocket-key", out var key)) { Log("turned away: " + origin); return; }
            var acc = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await st.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {acc}\r\n\r\n"));
            using var ws = WebSocket.CreateFromStream(st, true, null, TimeSpan.FromSeconds(20)); Log("game connected");
            while (ws.State == WebSocketState.Open) {
                var r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), CancellationToken.None); if (r.MessageType == WebSocketMessageType.Close) break;
                using var doc = JsonDocument.Parse(buf.AsMemory(0, r.Count));
                if (doc.RootElement.TryGetProperty("set", out var set)) { Apply(set); continue; }
                tel = JsonSerializer.Deserialize<Tel>(buf.AsSpan(0, r.Count)); telTick = Environment.TickCount64;
                var cl = clutch < 0 ? "" : FormattableString.Invariant($"\"c\":{1 - clutch / 65535.0:F4},");
                var m = FormattableString.Invariant($"{{{cl}\"n\":{mask},\"h\":{hat},\"s\":{(x - 32767.5) / 32767.5:F5},\"t\":{1 - t / 65535.0:F4},\"b\":{Math.Min(1, (65535 - b) / 64245.0):F4},\"up\":{(btn[4] ? 1 : 0)},\"down\":{(btn[5] ? 1 : 0)}}}");
                await ws.SendAsync(Encoding.ASCII.GetBytes(m), WebSocketMessageType.Text, true, CancellationToken.None);
            }
        } catch (Exception e) { Log("game: " + e.Message); } finally { tel = new Tel(); c.Close(); Log("game disconnected"); }
    }
}
