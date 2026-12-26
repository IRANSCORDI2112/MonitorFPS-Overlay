using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LibreHardwareMonitor.Hardware;
using WF = System.Windows.Forms;

[assembly: AssemblyTitle("Monitor FPS")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace MonitorFPS
{
    static class Program
    {
        public static readonly string Dir = AppDomain.CurrentDomain.BaseDirectory;

        [STAThread]
        static int Main(string[] args)
        {
            // As dependencias pedem versoes ligeiramente diferentes entre si: resolve pelo nome.
            AppDomain.CurrentDomain.AssemblyResolve += delegate(object s, ResolveEventArgs e)
            {
                string f = Path.Combine(Dir, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(f) ? Assembly.LoadFrom(f) : null;
            };
            return Run(args);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static int Run(string[] args)
        {
            if (args.Length == 2 && args[0] == "--dump")
            {
                using (var s = new Sensors()) File.WriteAllText(args[1], s.Dump(), Encoding.UTF8);
                return 0;
            }
            string shot = args.Length == 2 && args[0] == "--shot" ? args[1] : null;
            bool first;
            using (new Mutex(true, "MonitorFPSOverlay_Instancia", out first))
            {
                if (!first && shot == null)
                {
                    MessageBox.Show("O Monitor FPS já está aberto (ícone perto do relógio).", "Monitor FPS");
                    return 0;
                }
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var overlay = new Overlay(shot);
                app.Run();
                overlay.Cleanup();
            }
            return 0;
        }
    }

    // ---------------------------------------------------------------- dados

    class Reading
    {
        public float? GpuLoad, GpuTemp, GpuHot, GpuPower, VramUsed, VramTotal, CpuLoad, CpuTemp, CpuHot, CpuPower;
    }

    // Memoria RAM direto do Windows (mesmo valor "em uso" do Gerenciador de Tarefas). Em bytes.
    static class Ram
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Status { public uint Length, Load; public ulong Total, Avail, PageTotal, PageAvail, VirtTotal, VirtAvail, ExtAvail; }

        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Status s);
        [DllImport("kernel32.dll")] static extern bool GetPhysicallyInstalledSystemMemory(out ulong kb);

        public static void Read(out double? used, out double? usable, out double? installed)
        {
            used = usable = installed = null;
            var s = new Status { Length = (uint)Marshal.SizeOf(typeof(Status)) };
            if (!GlobalMemoryStatusEx(ref s)) return;
            used = s.Total - s.Avail; usable = s.Total;
            ulong kb;
            installed = GetPhysicallyInstalledSystemMemory(out kb) ? kb * 1024.0 : s.Total;
        }
    }

    class Sensors : IDisposable
    {
        readonly Computer pc;
        readonly IHardware gpu, cpu;

        public Sensors()
        {
            pc = new Computer { IsCpuEnabled = true, IsGpuEnabled = true };
            pc.Open();
            cpu = pc.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
            // Placa dedicada primeiro; o video integrado do Ryzen fica por ultimo.
            gpu = pc.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.GpuNvidia)
               ?? pc.Hardware.Where(h => h.HardwareType == HardwareType.GpuAmd || h.HardwareType == HardwareType.GpuIntel)
                    .OrderByDescending(h => h.Sensors.Length).FirstOrDefault();
        }

        static float? Get(IHardware h, SensorType t, bool positive, params string[] names)
        {
            if (h == null) return null;
            foreach (string n in names)
                foreach (ISensor s in h.Sensors)
                    if (s.SensorType == t && s.Value.HasValue && !float.IsNaN(s.Value.Value)
                        && s.Name.Equals(n, StringComparison.OrdinalIgnoreCase)
                        && (!positive || (s.Value.Value > 0 && s.Value.Value < 2000)))
                        return s.Value;
            return null;
        }

        public Reading Read()
        {
            if (gpu != null) gpu.Update();
            if (cpu != null) cpu.Update();
            return new Reading
            {
                GpuLoad = Get(gpu, SensorType.Load, false, "GPU Core"),
                GpuTemp = Get(gpu, SensorType.Temperature, true, "GPU Core"),
                GpuHot = Get(gpu, SensorType.Temperature, true, "GPU Hot Spot"),
                GpuPower = Get(gpu, SensorType.Power, true, "GPU Package", "GPU Core"),
                // Em bytes, da placa inteira (jogo + Windows + outros programas).
                VramUsed = Get(gpu, SensorType.Data, false, "D3D Dedicated Memory Used", "GPU Memory Used"),
                VramTotal = Get(gpu, SensorType.Data, false, "GPU Memory Total", "D3D Dedicated Memory Total"),
                CpuLoad = Get(cpu, SensorType.Load, false, "CPU Total"),
                CpuTemp = Get(cpu, SensorType.Temperature, true, "CCD1 (Tdie)", "Core (Tctl/Tdie)", "Core (Tdie)", "Core Average", "CPU Package"),
                // Ryzen: Tctl/Tdie e o ponto mais quente do chip.
                CpuHot = Get(cpu, SensorType.Temperature, true, "Core (Tctl/Tdie)", "Core (Tdie)", "Core Max"),
                CpuPower = Get(cpu, SensorType.Power, true, "Package", "CPU Package")
            };
        }

        public string Dump()
        {
            for (int i = 0; i < 3; i++) { Read(); Thread.Sleep(600); }
            var sb = new StringBuilder();
            foreach (IHardware h in new[] { gpu, cpu })
            {
                if (h == null) continue;
                sb.AppendLine("## " + h.Name);
                foreach (ISensor s in h.Sensors)
                    if (s.SensorType == SensorType.Temperature || s.SensorType == SensorType.Power || s.SensorType == SensorType.Load || s.SensorType == SensorType.Data)
                        sb.AppendLine(s.SensorType + " | " + s.Name + " | " + s.Value);
            }
            return sb.ToString();
        }

        public void Dispose() { pc.Close(); }
    }

    class FrameStats
    {
        public double? Fps, Latency, Frame;
    }

    // Le os quadros pelo ETW do Windows via PresentMon (Intel). Nao toca no processo do jogo.
    class Frames
    {
        class Row { public double At, Time, Shown, Present, Display, Latency; } // At = chegada, em ms do Clock

        public const double Window = 6000; // trecho visivel no grafico, em ms
        const double Keep = Window + 3500; // folga: o ETW entrega os quadros em lotes de ~1 s
        static readonly Stopwatch Clock = Stopwatch.StartNew();
        public static double Now { get { return Clock.Elapsed.TotalMilliseconds; } }

        const string Session = "MonitorFPSOverlay";
        readonly Dictionary<int, Queue<Row>> rows = new Dictionary<int, Queue<Row>>();
        Process proc;

        static string Exe { get { return Path.Combine(Program.Dir, "PresentMon.exe"); } }

        static ProcessStartInfo Info(string a)
        {
            return new ProcessStartInfo(Exe, a) { UseShellExecute = false, CreateNoWindow = true };
        }

        public bool Running { get { return proc != null && !proc.HasExited; } }

        public void Start()
        {
            lock (rows) rows.Clear();
            var si = Info("--output_stdout --no_console_stats --stop_existing_session --track_pc_latency"
                        + " --exclude dwm.exe --exclude MonitorFPSOverlay.exe --session_name " + Session);
            si.RedirectStandardOutput = true;
            proc = Process.Start(si);
            var reader = proc.StandardOutput;
            new Thread(delegate() { try { Pump(reader); } catch (Exception) { } }) { IsBackground = true }.Start();
        }

        public void Stop()
        {
            if (proc == null) return;
            try
            {
                if (!proc.HasExited)
                {
                    using (var p = Process.Start(Info("--terminate_existing_session --session_name " + Session)))
                        p.WaitForExit(3000);
                    if (!proc.WaitForExit(2000)) proc.Kill();
                }
            }
            catch (Exception) { }
            proc.Dispose();
            proc = null;
            lock (rows) rows.Clear();
        }

        static double Num(string[] c, int i)
        {
            double v;
            return i >= 0 && i < c.Length && double.TryParse(c[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : double.NaN;
        }

        void Pump(StreamReader r)
        {
            string line;
            int pid = -1, present = -1, display = -1, time = -1, until = -1, start = -1, pcl = -1;
            while ((line = r.ReadLine()) != null)
            {
                string[] c = line.Split(',');
                if (pid < 0)
                {
                    pid = Array.IndexOf(c, "ProcessID");
                    present = Array.IndexOf(c, "MsBetweenPresents");
                    display = Array.IndexOf(c, "MsBetweenDisplayChange");
                    time = Array.IndexOf(c, "TimeInMs");
                    until = Array.IndexOf(c, "MsUntilDisplayed");
                    start = Array.IndexOf(c, "CPUStartTimeInMs");
                    pcl = Array.IndexOf(c, "MsPCLatency");
                    continue;
                }
                double id = Num(c, pid);
                if (double.IsNaN(id)) continue;
                double l = Num(c, pcl);
                // Sem os marcadores Reflex/PC Latency: do inicio do quadro na CPU ate aparecer na tela.
                if (!(l > 0)) l = Num(c, time) + Num(c, until) - Num(c, start);
                double t = Num(c, time);
                var row = new Row { At = Now, Time = t, Shown = t + Num(c, until), Present = Num(c, present), Display = Num(c, display), Latency = l };
                lock (rows)
                {
                    Queue<Row> q;
                    if (!rows.TryGetValue((int)id, out q)) rows[(int)id] = q = new Queue<Row>();
                    q.Enqueue(row);
                    while (q.Count > 10000) q.Dequeue();
                }
            }
        }

        static double? Avg(IEnumerable<double> v)
        {
            var a = v.Where(x => x > 0).ToArray();
            return a.Length == 0 ? (double?)null : a.Average();
        }

        public FrameStats Get(int pid)
        {
            var st = new FrameStats();
            Row[] a;
            lock (rows)
            {
                double now = Now, limit = now - Keep;
                foreach (int k in rows.Keys.ToArray())
                {
                    var q = rows[k];
                    while (q.Count > 0 && q.Peek().At < limit) q.Dequeue();
                    if (q.Count == 0) rows.Remove(k);
                }
                Queue<Row> mine;
                if (!rows.TryGetValue(pid, out mine)) return st;
                a = mine.Where(x => x.At >= now - 1200).ToArray();
            }
            if (a.Length < 3) return st;
            // Exibidos > apresentados com geracao de quadros; o inverso quando ha descarte.
            double? p = Avg(a.Select(x => x.Present)), d = Avg(a.Select(x => x.Display));
            double fps = Math.Max(p.HasValue ? 1000 / p.Value : 0, d.HasValue ? 1000 / d.Value : 0);
            if (fps > 0) st.Fps = fps;
            st.Latency = Avg(a.Select(x => x.Latency));
            st.Frame = UseDisplay(p, d) ? d : p;
            return st;
        }

        // Com geracao de quadros so o intervalo de exibicao vale (os "presents" saem em rajadas);
        // com quadros descartados antes da tela, vale o intervalo entre presents.
        static bool UseDisplay(double? p, double? d) { return d.HasValue && (!p.HasValue || d.Value <= p.Value * 1.1); }

        // Quadros recentes do jogo: X = instante (ms do PresentMon), Y = frame time (ms).
        // lag = quanto somar ao instante do quadro para que ele ja tenha chegado quando for desenhado.
        public List<Point> Curve(int pid, out double lag)
        {
            var pts = new List<Point>();
            lag = 0;
            Row[] a;
            lock (rows)
            {
                Queue<Row> q;
                if (!rows.TryGetValue(pid, out q) || q.Count == 0) return pts;
                a = q.ToArray();
            }
            bool display = UseDisplay(Avg(a.Select(x => x.Present)), Avg(a.Select(x => x.Display)));
            lag = double.MinValue;
            foreach (Row r in a)
            {
                double x = display ? r.Shown : r.Time, y = display ? r.Display : r.Present;
                if (r.At - r.Time > lag) lag = r.At - r.Time;
                if (y > 0 && !double.IsNaN(x)) pts.Add(new Point(x, y));
            }
            return pts;
        }    }

    // ---------------------------------------------------------------- configuracao

    class Config
    {
        public int Mods = 2, Key = 0x79, Corner = 0, X = 0, Y = 0; // Corner 4 = posicao livre (X, Y). Ctrl + F10, canto superior esquerdo
        static readonly string File_ = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MonitorFPSOverlay", "config.ini");

        public static Config Load()
        {
            var c = new Config();
            try
            {
                foreach (string l in File.ReadAllLines(File_))
                {
                    string[] p = l.Split('=');
                    int v;
                    if (p.Length != 2 || !int.TryParse(p[1], out v)) continue;
                    if (p[0] == "mods") c.Mods = v & 7;
                    if (p[0] == "key" && v > 0 && v < 255) c.Key = v;
                    if (p[0] == "corner") c.Corner = v >= 0 && v <= 4 ? v : 0;
                    if (p[0] == "x") c.X = v;
                    if (p[0] == "y") c.Y = v;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return c;
        }

        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File_));
            File.WriteAllLines(File_, new[] { "mods=" + Mods, "key=" + Key, "corner=" + Corner, "x=" + X, "y=" + Y });
        }

        public string HotkeyText
        {
            get
            {
                return ((Mods & 2) != 0 ? "Ctrl + " : "") + ((Mods & 1) != 0 ? "Alt + " : "") + ((Mods & 4) != 0 ? "Shift + " : "")
                    + KeyInterop.KeyFromVirtualKey(Key);
            }
        }
    }

    // ---------------------------------------------------------------- interface

    // Linha do frame time, rolando de forma continua. Ultimos 6 s, o mais recente a direita.
    class FrameChart : FrameworkElement
    {
        const double Gutter = 26, Pad = 6;
        static readonly double[] Steps = { 5, 10, 20, 30, 40, 60, 80, 100, 150, 200, 300, 400, 600, 1000, 2000 };
        readonly Pen line, grid;
        readonly Brush text;
        List<Point> pts = new List<Point>();
        double end, delay, top = 20;
        int pid = -1;

        public double? Max { get; private set; }

        public FrameChart(Brush ink, Brush dim)
        {
            text = dim;
            line = new Pen(ink, 1.5) { LineJoin = PenLineJoin.Round };
            line.Freeze();
            var g = new SolidColorBrush(Color.FromArgb(38, 255, 255, 255));
            g.Freeze();
            grid = new Pen(g, 1);
            grid.Freeze();
        }

        public void Update(Frames frames, int id)
        {
            double lag;
            var all = frames.Curve(id, out lag);
            // O atraso alvo muda aos poucos para a linha nunca saltar.
            if (id != pid || pts.Count == 0) { pid = id; delay = lag; }
            else if (all.Count > 0) delay += (lag - delay) * 0.05;
            end = Frames.Now - delay;
            double from = end - Frames.Window;
            pts = all.Where(p => p.X >= from && p.X <= end).ToList();
            Max = null;
            if (pts.Count > 0)
            {
                double[] y = pts.Select(p => p.Y).OrderBy(v => v).ToArray();
                Max = y[y.Length - 1];
                // Escala pelo quadro tipico: um engasgo isolado encosta no teto (o valor real esta em "max")
                // em vez de achatar o resto da linha.
                double need = y[y.Length / 2] * 2;
                // Sobe assim que precisa; so desce com folga, para nao ficar alternando.
                double down = Step(need * 1.15);
                if (need > top) top = Step(need); else if (down < top) top = down;
            }
            InvalidateVisual();
        }

        static double Step(double need) { return Steps.Where(v => v >= need).DefaultIfEmpty(Steps[Steps.Length - 1]).First(); }

        void Label(DrawingContext dc, double v, double y)
        {
            var f = new FormattedText(v.ToString("0.#", CultureInfo.GetCultureInfo("pt-BR")), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Bahnschrift, Segoe UI"), 11, text);
            dc.DrawText(f, new Point(Gutter - 6 - f.Width, y - f.Height / 2));
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight, plot = h - 2 * Pad;
            if (w <= Gutter || plot <= 0) return;
            foreach (double k in new[] { 0, 0.5, 1 })
            {
                double y = Math.Round(h - Pad - k * plot) + 0.5;
                dc.DrawLine(grid, new Point(Gutter, y), new Point(w, y));
                Label(dc, top * k, y);
            }
            if (pts.Count < 2) return;
            // Mais quadros que pixels: guarda o menor e o maior de cada faixa, sem perder picos.
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                bool started = false;
                for (int i = 0; i < pts.Count; )
                {
                    int lo = i, hi = i;
                    double cell = Math.Floor(pts[i].X / Frames.Window * (w - Gutter));
                    for (; i < pts.Count && Math.Floor(pts[i].X / Frames.Window * (w - Gutter)) == cell; i++)
                    {
                        if (pts[i].Y < pts[lo].Y) lo = i;
                        if (pts[i].Y > pts[hi].Y) hi = i;
                    }
                    for (int n = 0; n < (lo == hi ? 1 : 2); n++)
                    {
                        Point p = pts[n == 0 ? Math.Min(lo, hi) : Math.Max(lo, hi)];
                        var q = new Point(w - (end - p.X) / Frames.Window * (w - Gutter), h - Pad - Math.Min(1, p.Y / top) * plot);
                        if (started) ctx.LineTo(q, true, true); else ctx.BeginFigure(q, false, false);
                        started = true;
                    }
                }
            }
            geo.Freeze();
            dc.DrawGeometry(null, line, geo);
        }
    }

    class Overlay
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);

        static readonly Brush Ink = B("#F4F6F8"), Dim = B("#9BA6B2"), GpuC = B("#8FE36B"), CpuC = B("#6CC4FF"), Warn = B("#FFC24B"), Hot = B("#FF6B5E");
        static Brush B(string s) { var b = (Brush)new BrushConverter().ConvertFromString(s); b.Freeze(); return b; }

        readonly Config cfg = Config.Load();
        readonly Window win;
        readonly IntPtr hwnd;
        readonly WF.NotifyIcon tray;
        readonly WF.ToolStripMenuItem toggleItem;
        readonly Frames frames = new Frames();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly ManualResetEvent done = new ManualResetEvent(false);
        readonly string shot;
        volatile bool visible, quit;
        bool moving;
        WF.ToolStripMenuItem posMenu;
        int ticks;

        TextBlock fps, lat, note, ft, ftMax;
        FrameChart chart;
        volatile int gamePid;
        readonly DispatcherTimer anim = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        readonly TextBlock[] g = new TextBlock[6], c = new TextBlock[6];

        public Overlay(string shotPath)
        {
            shot = shotPath;
            win = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true,
                ShowInTaskbar = false, ShowActivated = false, ResizeMode = ResizeMode.NoResize, IsHitTestVisible = false,
                SizeToContent = SizeToContent.WidthAndHeight, Title = "Monitor FPS", Content = Build(),
                FontFamily = new FontFamily("Bahnschrift, Segoe UI")
            };
            hwnd = new WindowInteropHelper(win).EnsureHandle();
            // Atravessa cliques, nunca recebe foco e fica fora do Alt+Tab.
            SetWindowLong(hwnd, -20, GetWindowLong(hwnd, -20) | 0x20 | 0x80 | 0x08000000);
            HwndSource.FromHwnd(hwnd).AddHook(Hook);
            win.SizeChanged += delegate { if (!moving) Place(); };
            win.MouseLeftButtonDown += delegate
            {
                if (!moving) return;
                double x = win.Left, y = win.Top;
                win.DragMove(); // retorna quando o botao e solto
                if (moving && (Math.Abs(win.Left - x) > 2 || Math.Abs(win.Top - y) > 2)) EndMove(true);
            };

            var menu = new WF.ContextMenuStrip();
            toggleItem = new WF.ToolStripMenuItem("", null, delegate { Toggle(); });
            menu.Items.Add(toggleItem);
            menu.Items.Add("Trocar tecla de atalho...", null, delegate { ChangeHotkey(); });
            var pos = new WF.ToolStripMenuItem("Posição na tela");
            string[] corners = { "Superior esquerdo", "Superior direito", "Inferior esquerdo", "Inferior direito" };
            for (int i = 0; i < 4; i++)
            {
                int n = i;
                pos.DropDownItems.Add(new WF.ToolStripMenuItem(corners[i], null, delegate
                {
                    if (moving) EndMove(false);
                    cfg.Corner = n; cfg.Save(); Place(); Marks(pos);
                }));
            }
            posMenu = pos;
            Marks(pos);
            menu.Items.Add("Mover com o mouse", null, delegate { StartMove(); });
            menu.Items.Add(pos);
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add("Sair", null, delegate { Application.Current.Shutdown(); });
            tray = new WF.NotifyIcon { Icon = MakeIcon(), Visible = shot == null, ContextMenuStrip = menu };
            tray.DoubleClick += delegate { Toggle(); };

            bool ok = shot != null || Register();
            RefreshText();
            if (shot == null)
                tray.ShowBalloonTip(5000, "Monitor FPS", ok
                    ? "Pressione " + cfg.HotkeyText + " para mostrar ou ocultar."
                    : cfg.HotkeyText + " já está em uso por outro programa. Clique com o botão direito neste ícone para trocar.",
                    ok ? WF.ToolTipIcon.Info : WF.ToolTipIcon.Warning);

            anim.Tick += delegate { chart.Update(frames, gamePid); };
            new Thread(Loop) { IsBackground = true }.Start();
            if (shot != null) Toggle();
        }

        void Marks(WF.ToolStripMenuItem pos)
        {
            for (int i = 0; i < 4; i++) ((WF.ToolStripMenuItem)pos.DropDownItems[i]).Checked = i == cfg.Corner;
        }

        void RefreshText()
        {
            toggleItem.Text = "Mostrar / ocultar (" + cfg.HotkeyText + ")";
            tray.Text = "Monitor FPS - " + cfg.HotkeyText;
        }

        static System.Drawing.Icon MakeIcon()
        {
            using (var bmp = new System.Drawing.Bitmap(32, 32))
            {
                using (var gr = System.Drawing.Graphics.FromImage(bmp))
                {
                    gr.Clear(System.Drawing.Color.FromArgb(18, 22, 27));
                    gr.FillRectangle(new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(143, 227, 107)), 5, 14, 9, 13);
                    gr.FillRectangle(new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(108, 196, 255)), 18, 6, 9, 21);
                }
                return System.Drawing.Icon.FromHandle(bmp.GetHicon());
            }
        }

        static TextBlock T(string s, double size, Brush b)
        {
            return new TextBlock { Text = s, FontSize = size, Foreground = b, VerticalAlignment = VerticalAlignment.Bottom };
        }

        static void Put(Grid gr, UIElement e, int row, int col)
        {
            Grid.SetRow(e, row); Grid.SetColumn(e, col); gr.Children.Add(e);
        }

        UIElement Build()
        {
            fps = T("—", 44, Ink); fps.FontWeight = FontWeights.SemiBold;
            lat = T("—", 24, Ink); lat.FontWeight = FontWeights.SemiBold;
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition());
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            left.Children.Add(fps);
            var u = T("FPS", 15, Dim); u.Margin = new Thickness(7, 0, 0, 8); left.Children.Add(u);
            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 6) };
            var ll = T("Latência", 13, Dim); ll.HorizontalAlignment = HorizontalAlignment.Right;
            lat.HorizontalAlignment = HorizontalAlignment.Right;
            right.Children.Add(ll); right.Children.Add(lat);
            Put(top, left, 0, 0); Put(top, right, 0, 1);

            var t = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            t.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
            t.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            t.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            string[] names = { "Uso", "Temperatura", "Hot Spot", "Consumo", "VRAM", "RAM" };
            for (int r = 0; r <= names.Length; r++) t.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24) });
            var hg = T("GPU", 14, GpuC); var hc = T("CPU", 14, CpuC);
            hg.HorizontalAlignment = hc.HorizontalAlignment = HorizontalAlignment.Right;
            hg.FontWeight = hc.FontWeight = FontWeights.SemiBold;
            Put(t, hg, 0, 1); Put(t, hc, 0, 2);
            for (int r = 0; r < names.Length; r++)
            {
                Put(t, T(names[r], 14, Dim), r + 1, 0);
                g[r] = T("—", 17, Ink); c[r] = T("—", 17, Ink);
                g[r].HorizontalAlignment = c[r].HorizontalAlignment = HorizontalAlignment.Right;
                Put(t, g[r], r + 1, 1); Put(t, c[r], r + 1, 2);
            }
            note = T("", 12, Warn);
            note.TextWrapping = TextWrapping.Wrap; note.MaxWidth = 280; note.Margin = new Thickness(0, 8, 0, 0);
            note.Visibility = Visibility.Collapsed;

            chart = new FrameChart(Ink, Dim) { Height = 72, Margin = new Thickness(0, 2, 0, 0) };
            var fh = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            ft = T("—", 17, Ink); ft.HorizontalAlignment = HorizontalAlignment.Right;
            ftMax = T("", 14, Dim); ftMax.HorizontalAlignment = HorizontalAlignment.Right; ftMax.Margin = new Thickness(0, 0, 84, 1);
            fh.Children.Add(T("Frame time", 14, Dim)); fh.Children.Add(ftMax); fh.Children.Add(ft);

            var body = new StackPanel();
            body.Children.Add(top); body.Children.Add(t); body.Children.Add(note);
            body.Children.Add(fh); body.Children.Add(chart);
            return new Border
            {
                Background = B("#D910141A"), CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 6, 16, 14), Child = body
            };
        }

        void StartMove()
        {
            if (!visible) Toggle();
            moving = true;
            SetWindowLong(hwnd, -20, GetWindowLong(hwnd, -20) & ~0x20);
            win.IsHitTestVisible = true;
            win.Cursor = Cursors.SizeAll;
            note.Text = MoveHint;
            note.Visibility = Visibility.Visible;
        }

        void EndMove(bool save)
        {
            moving = false;
            win.IsHitTestVisible = false;
            SetWindowLong(hwnd, -20, GetWindowLong(hwnd, -20) | 0x20);
            note.Visibility = Visibility.Collapsed;
            if (!save) return;
            cfg.Corner = 4; cfg.X = (int)win.Left; cfg.Y = (int)win.Top;
            cfg.Save(); Marks(posMenu);
        }

        const string MoveHint = "Arraste o painel e solte onde quiser.";

        void Place()
        {
            if (cfg.Corner == 4)
            {
                // Mantem o painel visivel mesmo se a resolucao ou os monitores mudarem.
                double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
                win.Left = Math.Max(vl, Math.Min(cfg.X, vl + SystemParameters.VirtualScreenWidth - win.ActualWidth));
                win.Top = Math.Max(vt, Math.Min(cfg.Y, vt + SystemParameters.VirtualScreenHeight - win.ActualHeight));
                return;
            }
            Rect a = SystemParameters.WorkArea;
            double sw = SystemParameters.PrimaryScreenWidth;
            const double m = 20;
            win.Left = (cfg.Corner & 1) == 0 ? m : sw - win.ActualWidth - m;
            win.Top = (cfg.Corner & 2) == 0 ? m : a.Bottom - win.ActualHeight - m;
        }

        bool Register() { return RegisterHotKey(hwnd, 1, (uint)cfg.Mods | 0x4000, (uint)cfg.Key); }

        IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x0312) { Toggle(); handled = true; }
            return IntPtr.Zero;
        }

        void Toggle()
        {
            if (moving) EndMove(false);
            visible = !visible;
            if (visible)
            {
                Show(new Reading(), new FrameStats(), null);
                win.Show(); Place(); anim.Start();
            }
            else { anim.Stop(); win.Hide(); }
            wake.Set();
        }

        void ChangeHotkey()
        {
            UnregisterHotKey(hwnd, 1);
            int oldM = cfg.Mods, oldK = cfg.Key;
            var text = new TextBlock
            {
                Text = "Pressione a nova tecla ou combinação.\n\nAtual: " + cfg.HotkeyText + "\nEsc cancela.",
                FontSize = 16, Margin = new Thickness(24), TextWrapping = TextWrapping.Wrap
            };
            var dlg = new Window
            {
                Title = "Trocar tecla de atalho", Width = 400, Height = 210, Content = text, Topmost = true,
                WindowStartupLocation = WindowStartupLocation.CenterScreen, ResizeMode = ResizeMode.NoResize
            };
            dlg.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                e.Handled = true;
                Key k = e.Key == Key.System ? e.SystemKey : e.Key;
                if (k == Key.Escape) { dlg.Close(); return; }
                if (k == Key.LeftCtrl || k == Key.RightCtrl || k == Key.LeftAlt || k == Key.RightAlt || k == Key.LeftShift
                    || k == Key.RightShift || k == Key.LWin || k == Key.RWin) return;
                ModifierKeys m = Keyboard.Modifiers;
                bool special = (k >= Key.F1 && k <= Key.F24) || k == Key.Insert || k == Key.Home || k == Key.End || k == Key.PageUp
                    || k == Key.PageDown || k == Key.Pause || k == Key.Scroll;
                if (!special && (m & (ModifierKeys.Control | ModifierKeys.Alt)) == 0)
                {
                    text.Text = "Uma letra ou número sozinho deixaria de funcionar no Windows inteiro.\n\nUse com Ctrl ou Alt, ou escolha uma tecla F1 a F12.";
                    return;
                }
                cfg.Mods = (int)m & 7;
                cfg.Key = KeyInterop.VirtualKeyFromKey(k);
                if (Register()) { cfg.Save(); dlg.Close(); return; }
                text.Text = cfg.HotkeyText + " já está em uso por outro programa.\n\nTente outra combinação.";
                cfg.Mods = oldM; cfg.Key = oldK;
            };
            dlg.ShowDialog();
            if (cfg.Mods == oldM && cfg.Key == oldK) { UnregisterHotKey(hwnd, 1); Register(); }
            RefreshText();
        }

        // Um unico trabalhador: liga a captura so enquanto o painel esta visivel.
        void Loop()
        {
            Sensors sensors = null;
            string sensorError = null;
            while (!quit)
            {
                try
                {
                    if (!visible) { frames.Stop(); wake.WaitOne(); continue; }
                    string msg = null;
                    try { if (!frames.Running) frames.Start(); }
                    catch (Exception e) { msg = "FPS indisponível: " + e.Message; }
                    Reading r = new Reading();
                    try
                    {
                        if (sensors == null && sensorError == null) sensors = new Sensors();
                        if (sensors != null) r = sensors.Read();
                    }
                    catch (Exception e) { sensorError = e.Message; }
                    if (sensorError != null) msg = "Sensores indisponíveis: " + sensorError;
                    else if (!r.CpuTemp.HasValue) msg = "Temperatura da CPU e Hot Spot exigem o driver PawnIO e execução como administrador.";
                    int pid;
                    GetWindowThreadProcessId(GetForegroundWindow(), out pid);
                    gamePid = pid;
                    FrameStats f = frames.Get(pid);
                    win.Dispatcher.BeginInvoke((Action)delegate { if (visible) Show(r, f, msg); });
                }
                catch (Exception e) { Debug.WriteLine(e); }
                wake.WaitOne(700);
            }
            frames.Stop();
            if (sensors != null) sensors.Dispose();
            done.Set();
        }

        static void Set(TextBlock t, double? v, string fmt, double warn, double hot)
        {
            t.Text = v.HasValue ? v.Value.ToString(fmt, CultureInfo.GetCultureInfo("pt-BR")) : "—";
            t.Foreground = !v.HasValue ? Dim : v.Value >= hot ? Hot : v.Value >= warn ? Warn : Ink;
        }

        void Show(Reading r, FrameStats f, string msg)
        {
            const double no = double.MaxValue;
            Set(fps, f.Fps, "0", no, no);
            Set(lat, f.Latency, "0.0 'ms'", no, no);
            Set(ft, f.Frame, "0.0 'ms'", no, no);
            ftMax.Text = f.Frame.HasValue && chart.Max.HasValue ? chart.Max.Value.ToString("'máx' 0.0", CultureInfo.GetCultureInfo("pt-BR")) : "";
            Set(g[0], r.GpuLoad, "0 '%'", no, no); Set(c[0], r.CpuLoad, "0 '%'", no, no);
            Set(g[1], r.GpuTemp, "0 '°C'", 80, 87); Set(c[1], r.CpuTemp, "0 '°C'", 85, 93);
            Set(g[2], r.GpuHot, "0 '°C'", 95, 105); Set(c[2], r.CpuHot, "0 '°C'", 85, 93);
            Set(g[3], r.GpuPower, "0 'W'", no, no); Set(c[3], r.CpuPower, "0 'W'", no, no);
            // VRAM: usado na coluna da GPU, total ao lado em cinza.
            const double GB = 1024.0 * 1024 * 1024; double? used = r.VramUsed / GB, total = r.VramTotal / GB;
            bool known = total.HasValue && total.Value > 0;
            Set(g[4], used, "0.0 'GB'", known ? total.Value * 0.90 : no, known ? total.Value * 0.97 : no);
            c[4].Text = known ? total.Value.ToString("'de' 0 'GB'", CultureInfo.GetCultureInfo("pt-BR")) : "";
            c[4].Foreground = Dim;
            double? ramUsed, ramUsable, ramInstalled;
            Ram.Read(out ramUsed, out ramUsable, out ramInstalled);
            Set(g[5], ramUsed / GB, "0.0 'GB'", ramUsable / GB * 0.90 ?? no, ramUsable / GB * 0.97 ?? no);
            c[5].Text = ramInstalled.HasValue ? (ramInstalled.Value / GB).ToString("'de' 0 'GB'", CultureInfo.GetCultureInfo("pt-BR")) : "";
            c[5].Foreground = Dim;
            if (moving) msg = MoveHint;
            note.Text = msg ?? "";
            note.Visibility = msg == null ? Visibility.Collapsed : Visibility.Visible;
            // Jogos podem se colocar por cima: reafirma o topo sem roubar foco.
            SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x13);
            if (shot != null && ++ticks == 8) SaveShot();
        }

        void SaveShot()
        {
            win.UpdateLayout();
            var rt = new RenderTargetBitmap((int)Math.Ceiling(win.ActualWidth * 2), (int)Math.Ceiling(win.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
            rt.Render((Visual)win.Content);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rt));
            using (var fs = File.Create(shot)) enc.Save(fs);
            Application.Current.Shutdown();
        }

        public void Cleanup()
        {
            tray.Visible = false;
            UnregisterHotKey(hwnd, 1);
            visible = false; quit = true;
            wake.Set();
            done.WaitOne(6000);
        }
    }
}
