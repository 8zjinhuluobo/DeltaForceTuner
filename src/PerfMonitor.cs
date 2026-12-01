using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;

namespace DeltaForceTuner
{
    internal class PerfSnapshot
    {
        public int Cpu = -1;
        public int Gpu = -1;
        public double RamUsedGb;
        public double RamTotalGb;
        public int Fps = -1;
        public bool FpsAvailable;
        public string FpsNote = "";
        public string GpuNote = "";
    }

    /// <summary>
    /// GPU 占用：读 WMI 的 Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine。
    /// 同一块显卡会有很多引擎实例（3D / Copy / VideoDecode ...），
    /// 只统计 engtype_3D，并按 LUID 分组求和后取最大的一块显卡，避免多显卡相加超过 100%。
    /// 查询本身约 30-60ms，放在后台线程，界面只读缓存值。
    /// </summary>
    internal class GpuCounter : IDisposable
    {
        private readonly Thread _thread;
        private volatile bool _stop;
        private volatile bool _active = true;
        private volatile int _value = -1;
        private volatile string _note = "正在读取…";

        public GpuCounter()
        {
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Name = "df-gpu-counter";
            _thread.Start();
        }

        public int Value { get { return _value; } }
        public string Note { get { return _note; } }

        public void SetActive(bool active) { _active = active; }

        public void Dispose()
        {
            _stop = true;
            try { _thread.Join(600); } catch { }
        }

        private void Loop()
        {
            while (!_stop)
            {
                if (!_active)
                {
                    Thread.Sleep(400);
                    continue;
                }
                try
                {
                    int v = Query();
                    _value = v;
                    _note = v < 0 ? "WMI 计数器不可用" : "";
                }
                catch (Exception ex)
                {
                    _value = -1;
                    _note = "读取失败：" + ex.Message;
                }
                for (int i = 0; i < 12 && !_stop; i++) Thread.Sleep(100);
            }
        }

        private static int Query()
        {
            using (ManagementObjectSearcher se = new ManagementObjectSearcher(
                "root\\CIMV2",
                "SELECT Name, UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine"))
            using (ManagementObjectCollection col = se.Get())
            {
                if (col.Count == 0) return -1;
                Dictionary<string, long> byAdapter = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                foreach (ManagementBaseObject mo in col)
                {
                    try
                    {
                        object nameObj = mo["Name"];
                        if (nameObj == null) continue;
                        string name = nameObj.ToString();
                        if (name.IndexOf("engtype_3D", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        object u = mo["UtilizationPercentage"];
                        long v = u == null ? 0 : Convert.ToInt64(u.ToString());
                        string key = AdapterKey(name);
                        long sum;
                        if (byAdapter.TryGetValue(key, out sum)) byAdapter[key] = sum + v;
                        else byAdapter[key] = v;
                    }
                    finally
                    {
                        mo.Dispose();
                    }
                }
                if (byAdapter.Count == 0) return -1;
                long max = 0;
                foreach (long v in byAdapter.Values) if (v > max) max = v;
                if (max < 0) max = 0;
                if (max > 100) max = 100;
                return (int)max;
            }
        }

        // 实例名形如 pid_4_luid_0x00000000_0x00010FAB_phys_0_eng_0_engtype_3D
        private static string AdapterKey(string name)
        {
            int i = name.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
            if (i < 0) return name;
            int p = name.IndexOf("_phys", i, StringComparison.OrdinalIgnoreCase);
            if (p > i) return name.Substring(i, p - i);
            return name.Substring(i);
        }
    }

    /// <summary>
    /// 帧率：调用同目录的 Intel PresentMon（ETW）读取游戏真实的 Present 次数。
    /// 只读系统 ETW 事件，不注入游戏、不挂钩子；PresentMon 需要管理员权限。
    /// </summary>
    internal class PresentMonFps : IDisposable
    {
        private const string GameA = "DeltaForceClient-Win64-Shipping.exe";
        private const string GameB = "BHDClient-Win64-Shipping.exe";
        private const int WindowMs = 1000;
        private const int IdleMs = 1500;

        private readonly object _sync = new object();
        private readonly Queue<long> _stamps = new Queue<long>();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly Thread _thread;
        private Process _proc;
        private Thread _reader;
        private Thread _errReader;
        private volatile bool _stop;
        private volatile bool _active = true;
        private volatile bool _fatal;
        private volatile int _fps = -1;
        private volatile bool _ok;
        private volatile string _error = "";
        private volatile int _lastStamp;

        public PresentMonFps()
        {
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Name = "df-presentmon-fps";
            _thread.Start();
        }

        public int Fps { get { return _fps; } }
        public bool Available { get { return _ok; } }
        public string Error { get { return _error; } }

        public void SetActive(bool active)
        {
            _active = active;
            if (!active) StopProcess();
        }

        public void Dispose()
        {
            _stop = true;
            StopProcess();
            try { _thread.Join(900); } catch { }
            try { if (_reader != null) _reader.Join(300); } catch { }
            try { if (_errReader != null) _errReader.Join(300); } catch { }
        }

        private void Loop()
        {
            while (!_stop)
            {
                if (!_active)
                {
                    StopProcess();
                    _ok = false;
                    _fps = -1;
                    Thread.Sleep(400);
                    continue;
                }

                if (_proc == null && !_fatal) StartProcess();
                if (_proc == null)
                {
                    Thread.Sleep(1200);
                    continue;
                }
                if (_proc.HasExited)
                {
                    StopProcess();
                    _ok = false;
                    if (_error.Length == 0) _error = "PresentMon 已退出（FPS 需要管理员权限）";
                    Thread.Sleep(1000);
                    continue;
                }

                Thread.Sleep(250);
                UpdateFromWindow();
            }
        }

        private void UpdateFromWindow()
        {
            long now = _clock.ElapsedMilliseconds;
            int count;
            lock (_sync)
            {
                while (_stamps.Count > 0 && now - _stamps.Peek() > WindowMs) _stamps.Dequeue();
                count = _stamps.Count;
            }
            if (count > 0) _fps = count;
            else if (now - _lastStamp > IdleMs) _fps = 0;
        }

        private void StartProcess()
        {
            string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PresentMon.exe");
            if (!File.Exists(exe))
            {
                _error = "未找到 PresentMon.exe（应与主程序在同一目录）";
                _ok = false;
                _fatal = true;
                return;
            }
            try
            {
                int pid;
                using (Process self = Process.GetCurrentProcess()) pid = self.Id;
                ProcessStartInfo psi = new ProcessStartInfo(exe);
                psi.Arguments = "--process_name " + GameA + " --process_name " + GameB +
                    " --output_stdout --no_console_stats --exclude_dropped" +
                    " --session_name DFT" + pid + " --stop_existing_session";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory;

                _proc = Process.Start(psi);
                if (_proc == null)
                {
                    _error = "PresentMon 启动失败";
                    _fatal = true;
                    return;
                }
                _ok = true;
                _error = "";
                _lastStamp = (int)_clock.ElapsedMilliseconds;

                Process p = _proc;
                _reader = new Thread(delegate() { ReadLoop(p); });
                _reader.IsBackground = true;
                _reader.Name = "df-presentmon-out";
                _reader.Start();
                _errReader = new Thread(delegate() { ErrLoop(p); });
                _errReader.IsBackground = true;
                _errReader.Name = "df-presentmon-err";
                _errReader.Start();
            }
            catch (Exception ex)
            {
                _error = "PresentMon 启动失败：" + ex.Message;
                _ok = false;
                _fatal = true;
            }
        }

        private void ReadLoop(Process p)
        {
            try
            {
                using (StreamReader r = p.StandardOutput)
                {
                    string line;
                    while (!_stop && (line = r.ReadLine()) != null)
                    {
                        if (line.Length == 0) continue;
                        if (line.StartsWith("Application,", StringComparison.OrdinalIgnoreCase)) continue;
                        if (line.IndexOf(',') < 0) continue;
                        long t = _clock.ElapsedMilliseconds;
                        _lastStamp = (int)t;
                        lock (_sync)
                        {
                            _stamps.Enqueue(t);
                            while (_stamps.Count > 400) _stamps.Dequeue();
                        }
                    }
                }
            }
            catch { }
        }

        private void ErrLoop(Process p)
        {
            try
            {
                using (StreamReader r = p.StandardError)
                {
                    string line;
                    while (!_stop && (line = r.ReadLine()) != null)
                    {
                        if (line.Length == 0) continue;
                        string low = line.ToLowerInvariant();
                        if (low.IndexOf("error:") >= 0 || low.IndexOf("access denied") >= 0)
                        {
                            _error = line.Trim();
                            _ok = false;
                            _fatal = true;
                            try { p.Kill(); } catch { }
                            break;
                        }
                    }
                }
            }
            catch { }
        }

        private void StopProcess()
        {
            Process p = _proc;
            _proc = null;
            if (p != null)
            {
                try { if (!p.HasExited) p.Kill(); } catch { }
                try { p.Dispose(); } catch { }
            }
            lock (_sync) _stamps.Clear();
            _fps = -1;
        }
    }
    /// <summary>
    /// 统一采样入口：CPU（GetSystemTimes 差值）、GPU（WMI）、内存（GlobalMemoryStatusEx）、FPS（PresentMon）。
    /// 除 FPS 外都只在调用线程做极少量的取数，真正的慢查询在各自的后台线程。
    /// </summary>
    internal class PerfMonitor : IDisposable
    {
        private readonly CpuLoadSampler _cpu = new CpuLoadSampler();
        private readonly GpuCounter _gpu;
        private readonly PresentMonFps _fps;

        public PerfMonitor(bool wantFps)
        {
            _cpu.Sample(); // 先取一次基线，避免第一个读数固定为 0
            _gpu = new GpuCounter();
            if (wantFps) _fps = new PresentMonFps();
        }

        public void SetActive(bool active)
        {
            if (_gpu != null) _gpu.SetActive(active);
            if (_fps != null) _fps.SetActive(active);
        }

        public PerfSnapshot Sample()
        {
            PerfSnapshot s = new PerfSnapshot();
            s.Cpu = _cpu.Sample();
            s.Gpu = _gpu.Value;
            s.GpuNote = _gpu.Note;

            Native.MEMORYSTATUSEX mem = new Native.MEMORYSTATUSEX();
            mem.dwLength = (uint)Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX));
            if (Native.GlobalMemoryStatusEx(ref mem))
            {
                double gb = 1024.0 * 1024.0 * 1024.0;
                s.RamTotalGb = mem.ullTotalPhys / gb;
                s.RamUsedGb = (mem.ullTotalPhys - mem.ullAvailPhys) / gb;
            }

            if (_fps != null)
            {
                s.Fps = _fps.Fps;
                s.FpsAvailable = _fps.Available;
                s.FpsNote = _fps.Error;
            }
            return s;
        }

        public void Dispose()
        {
            if (_fps != null) _fps.Dispose();
            if (_gpu != null) _gpu.Dispose();
        }
    }
}
