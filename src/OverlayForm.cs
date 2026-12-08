using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace DeltaForceTuner
{
    internal class OverlayOptions
    {
        public string Position = "tr";
        public int Alpha = 90;
        public double Scale = 1.0;
        public bool ShowFps = true;
        public bool ShowCpu = true;
        public bool ShowGpu = true;
        public bool ShowRam = true;
        public bool OnlyGame = true;
        public int ParentPid;

        public static OverlayOptions Parse(string[] args)
        {
            OverlayOptions o = new OverlayOptions();
            string pos = Arg(args, "--pos");
            if (!string.IsNullOrEmpty(pos)) o.Position = pos.ToLowerInvariant();
            string alpha = Arg(args, "--alpha");
            if (!string.IsNullOrEmpty(alpha))
            {
                int a;
                if (int.TryParse(alpha, out a)) o.Alpha = Math.Max(50, Math.Min(100, a));
            }
            string scale = Arg(args, "--scale");
            if (!string.IsNullOrEmpty(scale))
            {
                if (string.Equals(scale, "small", StringComparison.OrdinalIgnoreCase)) o.Scale = 0.85;
                else if (string.Equals(scale, "large", StringComparison.OrdinalIgnoreCase)) o.Scale = 1.15;
                else
                {
                    double d;
                    if (double.TryParse(scale, out d)) o.Scale = Math.Max(0.7, Math.Min(1.4, d));
                }
            }
            string items = Arg(args, "--items");
            if (!string.IsNullOrEmpty(items))
            {
                o.ShowFps = false;
                o.ShowCpu = false;
                o.ShowGpu = false;
                o.ShowRam = false;
                string[] parts = items.Split(',');
                for (int i = 0; i < parts.Length; i++)
                {
                    string p = parts[i].Trim().ToLowerInvariant();
                    if (p == "fps") o.ShowFps = true;
                    else if (p == "cpu") o.ShowCpu = true;
                    else if (p == "gpu") o.ShowGpu = true;
                    else if (p == "ram" || p == "mem") o.ShowRam = true;
                }
            }
            string only = Arg(args, "--only-game");
            if (!string.IsNullOrEmpty(only))
                o.OnlyGame = !(only == "0" || string.Equals(only, "false", StringComparison.OrdinalIgnoreCase));
            string parent = Arg(args, "--parent");
            if (!string.IsNullOrEmpty(parent))
            {
                int pid;
                if (int.TryParse(parent, out pid)) o.ParentPid = pid;
            }
            return o;
        }

        public string ItemsText()
        {
            List<string> list = new List<string>();
            if (ShowFps) list.Add("fps");
            if (ShowCpu) list.Add("cpu");
            if (ShowGpu) list.Add("gpu");
            if (ShowRam) list.Add("ram");
            return string.Join(",", list.ToArray());
        }

        private static string Arg(string[] args, string name)
        {
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                    return a.Substring(name.Length + 1);
                if (string.Equals(a, name, StringComparison.OrdinalIgnoreCase))
                    return i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[i + 1] : "";
            }
            return null;
        }
    }

    /// <summary>
    /// 叠加层的绘制逻辑；界面里的预览图和真实叠加窗共用同一套代码，避免“预览和实际不一样”。
    /// </summary>
    internal static class OverlayPainter
    {
        private static readonly Dictionary<string, Font> Fonts = new Dictionary<string, Font>();

        public static Size Measure(OverlayOptions o)
        {
            double s = o.Scale;
            int pad = (int)Math.Round(9 * s);
            int width = (int)Math.Round(176 * s);
            int height = pad * 2;
            if (o.ShowFps) height += (int)Math.Round(33 * s);
            if (o.ShowCpu || o.ShowGpu) height += (int)Math.Round(21 * s) + (o.ShowFps ? (int)Math.Round(3 * s) : 0);
            if (o.ShowRam) height += (int)Math.Round(20 * s) + (((o.ShowCpu || o.ShowGpu) || o.ShowFps) ? (int)Math.Round(2 * s) : 0);
            if (height < (int)Math.Round(26 * s)) height = (int)Math.Round(26 * s);
            return new Size(width, height);
        }

        public static void Draw(Graphics g, Rectangle box, OverlayOptions o, PerfSnapshot snap, int backgroundAlpha)
        {
            double s = o.Scale;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            int radius = (int)Math.Round(11 * s);
            Theme.FillRound(g, box, radius, Color.FromArgb(Clamp(backgroundAlpha), 10, 15, 22));
            Theme.DrawRound(g, box, radius, Color.FromArgb(76, 255, 122, 26), 1f);

            int pad = (int)Math.Round(9 * s);
            int x = box.X + pad + (int)Math.Round(2 * s);
            int right = box.Right - pad;
            int y = box.Y + pad;

            if (o.ShowFps)
            {
                Font numFont = FontFor("Segoe UI Semibold", 18f * (float)s, true);
                Font unitFont = FontFor("Segoe UI", 7.5f * (float)s, false);
                string text = snap.Fps >= 0 ? snap.Fps.ToString() : "—";
                Color color = FpsColor(snap.Fps);
                Size numSize = Measure(g, text, numFont);
                UiText.Draw(g, text, numFont, color, new Rectangle(x, y, numSize.Width + 4, (int)Math.Round(30 * s)), ContentAlignment.MiddleLeft, false);
                UiText.Draw(g, "FPS", unitFont, Color.FromArgb(150, 165, 186),
                    new Rectangle(x + numSize.Width + 5, y + (int)Math.Round(2 * s), (int)Math.Round(40 * s), (int)Math.Round(28 * s)),
                    ContentAlignment.MiddleLeft, false);
                y += (int)Math.Round(33 * s);
            }

            if (o.ShowCpu || o.ShowGpu)
            {
                Font labelFont = FontFor("Segoe UI", 7.5f * (float)s, false);
                Font valueFont = FontFor("Segoe UI Semibold", 9f * (float)s, true);
                int colW = (right - x) / ((o.ShowCpu && o.ShowGpu) ? 2 : 1);
                if (o.ShowCpu) DrawStat(g, x, y, colW, "CPU", snap.Cpu, labelFont, valueFont, s);
                if (o.ShowGpu) DrawStat(g, x + ((o.ShowCpu && o.ShowGpu) ? colW : 0), y, colW, "GPU", snap.Gpu, labelFont, valueFont, s);
                y += (int)Math.Round(21 * s);
            }

            if (o.ShowRam)
            {
                Font labelFont = FontFor("Segoe UI", 7.5f * (float)s, false);
                Font valueFont = FontFor("Segoe UI Semibold", 9f * (float)s, true);
                string text = string.Format("{0:0.0} / {1:0.0} GB", snap.RamUsedGb, snap.RamTotalGb);
                int labelW = (int)Math.Round(37 * s);
                int rowH = (int)Math.Round(20 * s);
                DrawPlain(g, "RAM", labelFont, Color.FromArgb(150, 165, 186), x, y, rowH);
                DrawPlain(g, text, valueFont, Color.FromArgb(233, 239, 247), x + labelW, y, rowH);
            }
        }

        private static void DrawStat(Graphics g, int x, int y, int width, string label, int value, Font labelFont, Font valueFont, double s)
        {
            Color labelColor = Color.FromArgb(150, 165, 186);
            Color valueColor = Color.FromArgb(233, 239, 247);
            string text = value >= 0 ? value + "%" : "—";
            int labelW = (int)Math.Round(37 * s);
            int rowH = (int)Math.Round(20 * s);
            // 标签用无裁剪绘制：UiText.Draw 带省略号裁剪，7.5pt 的 “CPU” 在窄框里会被截成 “C…”
            DrawPlain(g, label, labelFont, labelColor, x, y, rowH);
            DrawPlain(g, text, valueFont, valueColor, x + labelW, y, rowH);
        }

        private static void DrawPlain(Graphics g, string text, Font font, Color color, int x, int y, int height)
        {
            using (SolidBrush brush = new SolidBrush(color))
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap | StringFormatFlags.NoClip))
            {
                sf.Trimming = StringTrimming.None;
                float textHeight = g.MeasureString(text, font, new PointF(0, 0), sf).Height;
                g.DrawString(text, font, brush, (float)x, y + (height - textHeight) / 2f, sf);
            }
        }

        private static Color FpsColor(int fps)
        {
            if (fps < 0) return Color.FromArgb(150, 165, 186);
            if (fps >= 60) return Color.FromArgb(54, 214, 176);
            if (fps >= 30) return Color.FromArgb(255, 179, 45);
            return Color.FromArgb(255, 99, 99);
        }

        private static Size Measure(Graphics g, string text, Font font)
        {
            StringFormat sf = new StringFormat(StringFormatFlags.NoWrap | StringFormatFlags.NoClip);
            sf.Trimming = StringTrimming.None;
            SizeF size = g.MeasureString(text, font, new PointF(0, 0), sf);
            sf.Dispose();
            return new Size((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height));
        }

        private static Font FontFor(string family, float size, bool bold)
        {
            string key = family + "|" + size.ToString("0.00") + "|" + (bold ? "b" : "r");
            Font f;
            if (!Fonts.TryGetValue(key, out f))
            {
                f = new Font(family, size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
                Fonts.Add(key, f);
            }
            return f;
        }

        private static int Clamp(int a)
        {
            if (a < 0) return 0;
            if (a > 255) return 255;
            return a;
        }
    }

    /// <summary>
    /// 游戏内叠加窗：置顶、无边、鼠标穿透、不抢焦点。
    /// 只是个显示窗口，不注入、不挂钩、不读写游戏进程。
    /// </summary>
    internal class OverlayForm : Form
    {
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private readonly OverlayOptions _opt;
        private readonly PerfMonitor _perf;
        private readonly System.Windows.Forms.Timer _sampleTimer;
        private readonly System.Windows.Forms.Timer _watchTimer;
        private PerfSnapshot _snap;
        private bool _closed;

        public OverlayForm(OverlayOptions opt)
        {
            _opt = opt;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            BackColor = Color.FromArgb(10, 15, 22);
            Text = "三角洲行动 · 性能叠加";
            Size = OverlayPainter.Measure(opt);
            Opacity = Math.Max(0.45, Math.Min(1.0, opt.Alpha / 100.0));
            Region = new Region(Theme.RoundPath(new Rectangle(0, 0, Width, Height), (int)Math.Round(11 * opt.Scale)));
            Log.Info(string.Format("叠加窗启动 size={0}x{1} pos={2} scale={3}", Width, Height, opt.Position, opt.Scale));

            _perf = new PerfMonitor(true);
            _perf.SetActive(true);
            _snap = _perf.Sample();
            PlaceAtCorner(IntPtr.Zero);

            _sampleTimer = new System.Windows.Forms.Timer();
            _sampleTimer.Interval = 1000;
            _sampleTimer.Tick += delegate
            {
                if (_closed) return;
                _snap = _perf.Sample();
                Invalidate();
            };
            _sampleTimer.Start();

            _watchTimer = new System.Windows.Forms.Timer();
            _watchTimer.Interval = 900;
            _watchTimer.Tick += delegate { Watch(); };
            _watchTimer.Start();
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override void SetVisibleCore(bool value)
        {
            base.SetVisibleCore(value);
            if (_perf != null) _perf.SetActive(value);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            OverlayPainter.Draw(e.Graphics, new Rectangle(0, 0, Width, Height), _opt,
                _snap != null ? _snap : new PerfSnapshot(), 255);
            base.OnPaint(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _closed = true;
            try { _sampleTimer.Stop(); _sampleTimer.Dispose(); } catch { }
            try { _watchTimer.Stop(); _watchTimer.Dispose(); } catch { }
            try { _perf.Dispose(); } catch { }
            base.OnFormClosed(e);
        }

        private void Watch()
        {
            if (_closed) return;

            if (_opt.ParentPid > 0)
            {
                try
                {
                    using (Process p = Process.GetProcessById(_opt.ParentPid))
                    {
                        if (p.HasExited)
                        {
                            Close();
                            return;
                        }
                    }
                }
                catch
                {
                    Close();
                    return;
                }
            }

            IntPtr fg = Native.GetForegroundWindow();
            bool game = fg != IntPtr.Zero && IsGameWindow(fg);

            if (_opt.OnlyGame)
            {
                if (game != Visible)
                {
                    Visible = game;
                    if (game) PlaceAtCorner(fg);
                    Log.Info(string.Format("叠加{0}：{1}", game ? "显示" : "隐藏", DescribeWindow(fg)));
                }
            }
            else if (!Visible)
            {
                Visible = true;
            }

            if (Visible)
            {
                // 全屏切换可能改变分辨率/所在显示器，每轮按游戏窗口重算角落，并重新压回最顶层
                PlaceAtCorner(game ? fg : IntPtr.Zero);
                Native.KeepTopmost(Handle);
            }
        }

        private void PlaceAtCorner(IntPtr gameHwnd)
        {
            Rectangle screen = Screen.PrimaryScreen.Bounds;
            Native.RECT gr = new Native.RECT();
            bool onGame = false;
            if (gameHwnd != IntPtr.Zero && IsGameWindow(gameHwnd) && Native.GetWindowRect(gameHwnd, out gr))
            {
                onGame = gr.Right > gr.Left && gr.Bottom > gr.Top;
            }
            if (onGame)
            {
                screen = Screen.FromRectangle(new Rectangle(gr.Left, gr.Top, gr.Right - gr.Left, gr.Bottom - gr.Top)).Bounds;
            }

            int margin = 18;
            int x;
            int y;
            string pos = _opt.Position;
            if (pos == "tl") { x = screen.Left + margin; y = screen.Top + margin; }
            else if (pos == "bl") { x = screen.Left + margin; y = screen.Bottom - Height - margin; }
            else if (pos == "br") { x = screen.Right - Width - margin; y = screen.Bottom - Height - margin; }
            else { x = screen.Right - Width - margin; y = screen.Top + margin; }
            Point p = new Point(x, y);
            if (Location != p) Location = p;
        }

        public static bool IsGameForeground()
        {
            return IsGameWindow(Native.GetForegroundWindow());
        }

        private static bool IsGameWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            int pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0) return false;

            string path = Native.GetProcessPath(pid);
            if (!string.IsNullOrEmpty(path))
            {
                string name = Path.GetFileNameWithoutExtension(path);
                if (string.Equals(name, "DeltaForceClient-Win64-Shipping", StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(name, "BHDClient-Win64-Shipping", StringComparison.OrdinalIgnoreCase)) return true;
            }
            else
            {
                // 游戏以管理员运行时普通权限读不到进程路径，退回看窗口标题
                string title = Native.GetWindowText(hwnd);
                if (!string.IsNullOrEmpty(title))
                {
                    if (title.IndexOf("Delta Force", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                    if (title.IndexOf("三角洲", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                }
            }
            return false;
        }

        private static string DescribeWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return "fg=0x0（无前台窗口）";
            int pid = 0;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            string path = Native.GetProcessPath(pid);
            string name = string.IsNullOrEmpty(path) ? "?" : Path.GetFileName(path);
            Native.RECT r;
            string rect = Native.GetWindowRect(hwnd, out r)
                ? string.Format("{0},{1} {2}x{3}", r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top)
                : "?";
            return string.Format("fg=0x{0:X} pid={1} proc={2} rect={3} title={4}",
                hwnd.ToInt64(), pid, name, rect, Native.GetWindowText(hwnd));
        }
    }

    /// <summary>
    /// 给文档/README 生成叠加层预览图；--overlay-render 时使用。
    /// 默认用真实采样，--overlay-demo 时用固定示例值。
    /// </summary>
    internal static class OverlayPreview
    {
        public static int Render(string path, OverlayOptions opt, bool demo)
        {
            PerfSnapshot snap;
            string caption;
            if (demo)
            {
                snap = new PerfSnapshot();
                snap.Cpu = 38;
                snap.Gpu = 71;
                snap.Fps = 144;
                snap.FpsAvailable = true;
                snap.RamUsedGb = 11.2;
                snap.RamTotalGb = 15.8;
                caption = "性能叠加预览（示例数据）";
            }
            else
            {
                using (PerfMonitor mon = new PerfMonitor(true))
                {
                    mon.SetActive(true);
                    Thread.Sleep(500);
                    mon.Sample();
                    Thread.Sleep(1200);
                    snap = mon.Sample();
                }
                caption = "性能叠加预览（实时采样）";
            }
            return Render(path, opt, snap, caption);
        }

        public static int Render(string path, OverlayOptions opt, PerfSnapshot snap, string caption)
        {
            try
            {
                int w = 520;
                int h = 320;
                using (Bitmap bmp = new Bitmap(w, h))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (LinearGradientBrush bg = new LinearGradientBrush(
                        new Rectangle(0, 0, w, h),
                        Color.FromArgb(30, 42, 56), Color.FromArgb(10, 15, 22), 90f))
                    {
                        g.FillRectangle(bg, 0, 0, w, h);
                    }
                    // 用几块半透明矩形暗示游戏画面，避免预览看起来像纯色背景
                    using (SolidBrush block = new SolidBrush(Color.FromArgb(22, 96, 128, 96)))
                    {
                        g.FillRectangle(block, 0, h - 96, w, 96);
                    }
                    using (SolidBrush block = new SolidBrush(Color.FromArgb(18, 200, 210, 220)))
                    {
                        g.FillRectangle(block, 40, 60, 180, 92);
                        g.FillRectangle(block, 250, 150, 140, 120);
                    }
                    using (Pen line = new Pen(Color.FromArgb(28, 255, 255, 255), 1f))
                    {
                        for (int i = 1; i < 4; i++) g.DrawLine(line, 0, i * h / 4, w, i * h / 4);
                    }

                    Size size = OverlayPainter.Measure(opt);
                    Rectangle box = new Rectangle(w - size.Width - 24, 24, size.Width, size.Height);
                    OverlayPainter.Draw(g, box, opt, snap, opt.Alpha);

                    Font cap = new Font("Microsoft YaHei UI", 8f, FontStyle.Regular, GraphicsUnit.Point);
                    Color capColor = Color.FromArgb(120, 255, 255, 255);
                    UiText.Draw(g, caption, cap, capColor, new Rectangle(20, h - 34, 340, 20), ContentAlignment.MiddleLeft, false);
                    cap.Dispose();

                    string dir = Path.GetDirectoryName(Path.GetFullPath(path));
                    if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    bmp.Save(path, ImageFormat.Png);
                }
                return 0;
            }
            catch (Exception ex)
            {
                Log.Error("叠加层预览渲染失败", ex);
                try { Console.WriteLine("OVERLAY RENDER ERROR: " + ex); } catch { }
                return 1;
            }
        }
    }
}
