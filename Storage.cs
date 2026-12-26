using System;
using System.Collections.Generic;
using System.IO;
using System.Media;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace AgyDeck
{
    public static class StoragePaths
    {
        public static string GetDataDir()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(local)) local = Path.GetTempPath();
            string dir = Path.Combine(local, "AgyDeck");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return dir;
        }

        public static string GetAttachmentsDir()
        {
            string dir = Path.Combine(GetDataDir(), "attachments");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return dir;
        }

        public static string GetDefaultScratchDir()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string scratch = Path.Combine(home, ".gemini", "antigravity", "scratch");
            if (Directory.Exists(scratch)) return scratch;
            return home;
        }

        public static string SettingsPath { get { return Path.Combine(GetDataDir(), "settings.json"); } }
        public static string TasksPath { get { return Path.Combine(GetDataDir(), "tasks.json"); } }
        public static string LogPath { get { return Path.Combine(GetDataDir(), "app.log"); } }
    }

    public static class Storage
    {
        private static readonly object _fileLock = new object();
        private static readonly object _logLock = new object();
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "AgyDeck";

        public static AppSettings LoadSettings()
        {
            lock (_fileLock)
            {
                try
                {
                    if (File.Exists(StoragePaths.SettingsPath))
                    {
                        string text = File.ReadAllText(StoragePaths.SettingsPath, Encoding.UTF8);
                        AppSettings s = JsonUtil.Deserialize<AppSettings>(text);
                        if (s != null)
                        {
                            s.Normalize();
                            s.StartWithWindows = IsStartWithWindowsEnabled();
                            return s;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log("LoadSettings error: " + ex.Message);
                }
                AppSettings def = new AppSettings();
                def.StartWithWindows = IsStartWithWindowsEnabled();
                return def;
            }
        }

        public static void SaveSettings(AppSettings settings)
        {
            if (settings == null) return;
            settings.Normalize();
            WriteAtomic(StoragePaths.SettingsPath, JsonUtil.Serialize(settings));
        }

        public static List<TaskItem> LoadTasks()
        {
            lock (_fileLock)
            {
                try
                {
                    if (File.Exists(StoragePaths.TasksPath))
                    {
                        string text = File.ReadAllText(StoragePaths.TasksPath, Encoding.UTF8);
                        List<TaskItem> list = JsonUtil.Deserialize<List<TaskItem>>(text);
                        if (list != null)
                        {
                            // Mark any task stuck in running/queued from a previous crash/exit
                            foreach (TaskItem t in list)
                            {
                                if (t.Status == "running" || t.Status == "queued")
                                {
                                    t.Status = "cancelled";
                                    t.CurrentActivity = "Interrupted when AgyDeck closed";
                                    if (string.IsNullOrEmpty(t.FinishedAtUtc))
                                        t.FinishedAtUtc = DateTime.UtcNow.ToString("o");
                                }
                                if (t.Attachments == null) t.Attachments = new List<TaskAttachment>();
                                if (t.Turns == null) t.Turns = new List<TaskTurn>();
                                if (t.Steps == null) t.Steps = new List<string>();
                            }
                            return list;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log("LoadTasks error: " + ex.Message);
                }
                return new List<TaskItem>();
            }
        }

        public static void SaveTasks(List<TaskItem> tasks)
        {
            if (tasks == null) return;
            List<TaskItem> snapshot;
            lock (tasks)
            {
                // Cap persisted history at 120 tasks so JSON stays snappy
                int take = Math.Min(tasks.Count, 120);
                snapshot = new List<TaskItem>(take);
                for (int i = 0; i < take; i++) snapshot.Add(tasks[i]);
            }
            WriteAtomic(StoragePaths.TasksPath, JsonUtil.Serialize(snapshot));
        }

        private static void WriteAtomic(string path, string content)
        {
            lock (_fileLock)
            {
                try
                {
                    string tmp = path + ".tmp";
                    File.WriteAllText(tmp, content, new UTF8Encoding(false));
                    if (File.Exists(path))
                    {
                        File.Copy(tmp, path, true);
                        File.Delete(tmp);
                    }
                    else
                    {
                        File.Move(tmp, path);
                    }
                }
                catch (Exception ex)
                {
                    Log("WriteAtomic error (" + path + "): " + ex.Message);
                }
            }
        }

        public static void Log(string message)
        {
            lock (_logLock)
            {
                try
                {
                    string p = StoragePaths.LogPath;
                    if (File.Exists(p) && new FileInfo(p).Length > 512 * 1024)
                    {
                        string bak = p + ".old";
                        if (File.Exists(bak)) File.Delete(bak);
                        File.Move(p, bak);
                    }
                    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + message + Environment.NewLine;
                    File.AppendAllText(p, line, Encoding.UTF8);
                }
                catch { }
            }
        }

        public static bool IsStartWithWindowsEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(RunValueName);
                    return val != null && !string.IsNullOrEmpty(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SetStartWithWindows(bool enabled)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key == null) return;
                    if (enabled)
                    {
                        string exe = Assembly.GetExecutingAssembly().Location;
                        key.SetValue(RunValueName, "\"" + exe + "\" --minimized");
                    }
                    else
                    {
                        if (key.GetValue(RunValueName) != null)
                            key.DeleteValue(RunValueName, false);
                    }
                }
            }
            catch (Exception ex)
            {
                Log("SetStartWithWindows error: " + ex.Message);
            }
        }

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        public static int GetTrayIconSize()
        {
            try
            {
                int sz = GetSystemMetrics(49); // SM_CXSMICON
                if (sz >= 16) return sz;
            }
            catch { }
            return 32;
        }

        public static System.Drawing.Icon LoadEmbeddedAppIcon()
        {
            return LoadEmbeddedAppIcon(GetTrayIconSize());
        }

        public static System.Drawing.Icon LoadEmbeddedAppIcon(int size)
        {
            try
            {
                Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("AgyDeck.agydeck.ico");
                if (s != null)
                {
                    using (s)
                    using (MemoryStream ms = new MemoryStream())
                    {
                        s.CopyTo(ms);
                        ms.Position = 0;
                        using (System.Drawing.Icon sized = new System.Drawing.Icon(ms, size, size))
                        {
                            return (System.Drawing.Icon)sized.Clone();
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        public static System.Drawing.Bitmap LoadEmbeddedAppPng()
        {
            try
            {
                Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("AgyDeck.agydeck-256.png");
                if (s != null)
                {
                    using (s)
                    {
                        return new System.Drawing.Bitmap(s);
                    }
                }
            }
            catch { }
            return null;
        }
    }

    public static class SoundFx
    {
        private static readonly byte[] _chimeDone = BuildToneSequence(new double[][] {
            new double[] { 523.25, 0.14, 0.14 },
            new double[] { 783.99, 0.24, 0.12 }
        }, true);

        private static readonly byte[] _chimeError = BuildToneSequence(new double[][] {
            new double[] { 311.13, 0.13, 0.11 },
            new double[] { 246.94, 0.22, 0.10 }
        }, true);

        private static readonly byte[] _blipDone = BuildToneSequence(new double[][] {
            new double[] { 659.25, 0.06, 0.09 },
            new double[] { 880.00, 0.08, 0.08 },
            new double[] { 1046.50, 0.10, 0.07 }
        }, false);

        private static readonly byte[] _blipError = BuildToneSequence(new double[][] {
            new double[] { 220.00, 0.09, 0.10 },
            new double[] { 174.61, 0.14, 0.09 }
        }, false);

        public static void Play(string mode, bool isError)
        {
            if (string.IsNullOrEmpty(mode) || mode == "off") return;
            byte[] data;
            if (mode == "blip") data = isError ? _blipError : _blipDone;
            else data = isError ? _chimeError : _chimeDone;

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    using (MemoryStream ms = new MemoryStream(data))
                    using (SoundPlayer sp = new SoundPlayer(ms))
                    {
                        sp.PlaySync();
                    }
                }
                catch { }
            });
        }

        private static byte[] BuildToneSequence(double[][] notes, bool softHarmonic)
        {
            int sampleRate = 22050;
            int totalSamples = 0;
            for (int i = 0; i < notes.Length; i++)
                totalSamples += (int)(sampleRate * notes[i][1]);
            // Short natural tail
            totalSamples += (int)(sampleRate * 0.06);

            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter bw = new BinaryWriter(ms))
            {
                int dataBytes = totalSamples * 2;
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write(36 + dataBytes);
                bw.Write(Encoding.ASCII.GetBytes("WAVE"));
                bw.Write(Encoding.ASCII.GetBytes("fmt "));
                bw.Write(16);
                bw.Write((short)1);
                bw.Write((short)1);
                bw.Write(sampleRate);
                bw.Write(sampleRate * 2);
                bw.Write((short)2);
                bw.Write((short)16);
                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write(dataBytes);

                for (int i = 0; i < notes.Length; i++)
                {
                    double freq = notes[i][0];
                    double dur = notes[i][1];
                    double amp = notes[i][2];
                    int count = (int)(sampleRate * dur);
                    for (int n = 0; n < count; n++)
                    {
                        double t = (double)n / sampleRate;
                        double env = Math.Min(1.0, n / (sampleRate * 0.012)) * Math.Exp(-t * (softHarmonic ? 11.0 : 16.0));
                        double val = Math.Sin(2.0 * Math.PI * freq * t);
                        if (softHarmonic)
                            val = val * 0.80 + Math.Sin(4.0 * Math.PI * freq * t) * 0.20;
                        else
                            val = val * 0.85 + Math.Sign(Math.Sin(2.0 * Math.PI * freq * t)) * 0.15;

                        short sample = (short)Math.Max(-32767, Math.Min(32767, val * env * amp * 32767.0));
                        bw.Write(sample);
                    }
                }
                int tail = (int)(sampleRate * 0.06);
                for (int n = 0; n < tail; n++) bw.Write((short)0);
                bw.Flush();
                return ms.ToArray();
            }
        }
    }

    public static class NativeWin
    {
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const int WM_HOTKEY = 0x0312;
        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_SHIFT = 0x0004;
        public const uint MOD_NOREPEAT = 0x4000;

        public enum QUERY_USER_NOTIFICATION_STATE
        {
            QUNS_NOT_PRESENT = 1,
            QUNS_BUSY = 2,
            QUNS_RUNNING_D3D_FULL_SCREEN = 3,
            QUNS_PRESENTATION_MODE = 4,
            QUNS_ACCEPTS_NOTIFICATIONS = 5,
            QUNS_QUIET_TIME = 6,
            QUNS_APP = 7
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("shell32.dll")]
        public static extern int SHQueryUserNotificationState(out QUERY_USER_NOTIFICATION_STATE pquns);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        public static void ApplyToolNoActivate(IntPtr hwnd)
        {
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
        }

        public static void ApplyToolWindow(IntPtr hwnd)
        {
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW);
        }

        public static void ForceForeground(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg == hwnd) return;

                if (SetForegroundWindow(hwnd))
                {
                    BringWindowToTop(hwnd);
                    return;
                }

                // Fallback when another process holds the foreground lock (e.g. clicking a NOACTIVATE window or tray/hotkey)
                uint fgPid;
                uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out fgPid) : 0;
                uint curThread = GetCurrentThreadId();
                bool attached = false;
                if (fgThread != 0 && fgThread != curThread)
                    attached = AttachThreadInput(curThread, fgThread, true);
                try
                {
                    BringWindowToTop(hwnd);
                    SetForegroundWindow(hwnd);
                }
                finally
                {
                    if (attached)
                        AttachThreadInput(curThread, fgThread, false);
                }
            }
            catch { }
        }

        public static bool IsFullscreenAppActive()
        {
            try
            {
                QUERY_USER_NOTIFICATION_STATE state;
                if (SHQueryUserNotificationState(out state) == 0)
                {
                    if (state == QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN ||
                        state == QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE)
                        return true;
                }

                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero) return false;

                uint pid;
                GetWindowThreadProcessId(fg, out pid);
                if (pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id) return false;

                StringBuilder sb = new StringBuilder(64);
                GetClassName(fg, sb, sb.Capacity);
                string cls = sb.ToString();
                if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd")
                    return false;

                RECT r;
                if (!GetWindowRect(fg, out r)) return false;
                IntPtr mon = MonitorFromWindow(fg, 2);
                if (mon == IntPtr.Zero) return false;
                MONITORINFO mi = new MONITORINFO();
                mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                if (!GetMonitorInfo(mon, ref mi)) return false;

                // True borderless fullscreen covers entire monitor (including taskbar area)
                bool covers = r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top &&
                              r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
                return covers;
            }
            catch
            {
                return false;
            }
        }
    }
}
