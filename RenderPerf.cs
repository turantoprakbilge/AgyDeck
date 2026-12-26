using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Application = System.Windows.Application;

namespace AgyDeck
{
    public static class RenderPerf
    {
        private static readonly double InvFreq = 1.0 / Stopwatch.Frequency;
        private static bool _configured = false;

        public static int TargetRefreshRate { get; private set; }

        public static double NowSeconds()
        {
            return Stopwatch.GetTimestamp() * InvFreq;
        }

        public static void ConfigureHighRefreshRate()
        {
            if (_configured) return;
            _configured = true;

            int hz = DetectMaxRefreshRate();
            if (hz < 60) hz = 60;
            if (hz > 240) hz = 240;
            TargetRefreshRate = hz;

            // Software rendering keeps lightweight companion idle GPU at 0.00% with zero VRAM allocation
            // while preserving crisp HiDPI vector/text rendering and 120/144+ Hz smooth animations.
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

            try
            {
                Timeline.DesiredFrameRateProperty.OverrideMetadata(
                    typeof(Timeline),
                    new FrameworkPropertyMetadata((int?)hz));
            }
            catch
            {
                // Fallback if metadata was already overridden or framework rejects FrameworkPropertyMetadata
                try
                {
                    Timeline.DesiredFrameRateProperty.OverrideMetadata(
                        typeof(Timeline),
                        new PropertyMetadata((int?)hz));
                }
                catch (Exception ex)
                {
                    Storage.Log("DesiredFrameRate override note: " + ex.Message);
                }
            }

            Storage.Log("RenderPerf initialized: mode=SoftwareOnly, tier=" +
                (RenderCapability.Tier >> 16) + ", maxHz=" + hz);
        }

        public static int DetectMaxRefreshRate()
        {
            int maxHz = 60;
            try
            {
                Screen[] screens = Screen.AllScreens;
                if (screens != null)
                {
                    for (int i = 0; i < screens.Length; i++)
                    {
                        int hz = GetDisplayFrequency(screens[i].DeviceName);
                        if (hz > maxHz) maxHz = hz;
                    }
                }
                if (maxHz <= 60)
                {
                    int primaryHz = GetDisplayFrequency(null);
                    if (primaryHz > maxHz) maxHz = primaryHz;
                }
            }
            catch { }
            return maxHz;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

        private static int GetDisplayFrequency(string deviceName)
        {
            try
            {
                DEVMODE dm = new DEVMODE();
                dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                if (EnumDisplaySettings(deviceName, -1 /* ENUM_CURRENT_SETTINGS */, ref dm))
                {
                    return dm.dmDisplayFrequency;
                }
            }
            catch { }
            return 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS
        {
            public int cxLeftWidth;
            public int cxRightWidth;
            public int cyTopHeight;
            public int cyBottomHeight;
        }

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWCP_ROUND = 2;

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS pMarInset);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private static int ToColorRef(Color c)
        {
            return c.R | (c.G << 8) | (c.B << 16);
        }

        /// <summary>
        /// Configures a borderless opaque WPF Window for native Windows 11 DWM rounded corners,
        /// hardware drop shadow, and crisp 1px border (no AllowsTransparency CPU readback).
        /// Returns true if native DWM border coloring succeeded (Win11+).
        /// </summary>
        public static bool ApplyDwmRoundedFrame(Window win, Color bgColor, Color borderColor, bool isDark)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(win).Handle;
                if (hwnd == IntPtr.Zero) return false;

                HwndSource src = HwndSource.FromHwnd(hwnd);
                if (src != null && src.CompositionTarget != null)
                {
                    src.CompositionTarget.BackgroundColor = bgColor;
                }

                // 1px bottom margin engages DWM's hardware drop shadow without glass/blur overhead
                MARGINS m = new MARGINS { cxLeftWidth = 0, cxRightWidth = 0, cyTopHeight = 0, cyBottomHeight = 1 };
                DwmExtendFrameIntoClientArea(hwnd, ref m);

                int round = DWMWCP_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));

                int dark = isDark ? 1 : 0;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

                int borderRef = ToColorRef(borderColor);
                int hrBorder = DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderRef, sizeof(int));
                return hrBorder == 0;
            }
            catch
            {
                return false;
            }
        }

        public static bool UpdateDwmTheme(Window win, Color bgColor, Color borderColor, bool isDark)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(win).Handle;
                if (hwnd == IntPtr.Zero) return false;

                HwndSource src = HwndSource.FromHwnd(hwnd);
                if (src != null && src.CompositionTarget != null)
                {
                    src.CompositionTarget.BackgroundColor = bgColor;
                }

                int dark = isDark ? 1 : 0;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

                int borderRef = ToColorRef(borderColor);
                int hrBorder = DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderRef, sizeof(int));
                return hrBorder == 0;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Frame-rate-independent smooth vertical scrolling driven by CompositionTarget.Rendering
    /// (native 120/144+ Hz VSync). Detaches immediately once settled for 0% idle CPU/GPU.
    /// </summary>
    public static class SmoothScroll
    {
        private sealed class ScrollState
        {
            public readonly ScrollViewer Viewer;
            public double Current;
            public double Target;
            public double LastApplied = double.NaN;
            public double Lambda = 16.5;
            public bool Animating;

            public ScrollState(ScrollViewer viewer)
            {
                Viewer = viewer;
                Current = viewer.VerticalOffset;
                Target = viewer.VerticalOffset;
            }
        }

        private static readonly ConditionalWeakTable<ScrollViewer, ScrollState> States =
            new ConditionalWeakTable<ScrollViewer, ScrollState>();
        private static readonly List<ScrollState> Active = new List<ScrollState>();
        private static bool _hooked = false;
        private static double _lastRenderTime = 0;
        private static TimeSpan _lastRenderingStamp = TimeSpan.MinValue;

        public static void Attach(ScrollViewer sv)
        {
            if (sv == null) return;
            ScrollState existing;
            if (States.TryGetValue(sv, out existing)) return;

            sv.CanContentScroll = false;
            sv.PanningMode = PanningMode.VerticalOnly;
            // Ensure margins/gaps/padding inside the ScrollViewer still receive mouse-wheel hit-tests
            if (sv.Background == null) sv.Background = Brushes.Transparent;

            ScrollState st = new ScrollState(sv);
            States.Add(sv, st);

            sv.PreviewMouseWheel += OnPreviewMouseWheel;
            sv.PreviewKeyDown += OnPreviewKeyDown;
            sv.ScrollChanged += OnScrollChanged;
            sv.Unloaded += OnUnloaded;
        }

        public static void AttachComboBox(System.Windows.Controls.ComboBox cb)
        {
            if (cb == null) return;
            cb.DropDownOpened += delegate
            {
                try
                {
                    cb.Dispatcher.BeginInvoke(new Action(delegate
                    {
                        var popup = cb.Template != null
                            ? cb.Template.FindName("Popup", cb) as System.Windows.Controls.Primitives.Popup
                            : null;
                        if (popup != null && popup.Child != null)
                        {
                            ScrollViewer sv = FindFirstDescendant<ScrollViewer>(popup.Child);
                            if (sv != null) Attach(sv);
                        }
                    }), System.Windows.Threading.DispatcherPriority.Loaded);
                }
                catch { }
            };
        }

        private static T FindFirstDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                T match = child as T;
                if (match != null) return match;
                T deeper = FindFirstDescendant<T>(child);
                if (deeper != null) return deeper;
            }
            return null;
        }

        private static void OnUnloaded(object sender, RoutedEventArgs e)
        {
            ScrollViewer sv = sender as ScrollViewer;
            if (sv == null) return;
            ScrollState st;
            if (States.TryGetValue(sv, out st))
            {
                StopState(st);
            }
        }

        private static void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            ScrollViewer sv = sender as ScrollViewer;
            if (sv == null) return;
            ScrollState st;
            if (!States.TryGetValue(sv, out st) || !st.Animating) return;
            if (e.Key == Key.PageUp || e.Key == Key.PageDown || e.Key == Key.Home ||
                e.Key == Key.End || e.Key == Key.Up || e.Key == Key.Down)
            {
                if (!(Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase))
                {
                    StopState(st);
                    st.Current = sv.VerticalOffset;
                    st.Target = sv.VerticalOffset;
                }
            }
        }

        private static void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            ScrollViewer sv = sender as ScrollViewer;
            if (sv == null) return;
            ScrollState st;
            if (!States.TryGetValue(sv, out st)) return;

            // Clamp target if content shrank (e.g., collapsing a card or filtering)
            double max = sv.ScrollableHeight;
            if (st.Target > max) st.Target = max;
            if (st.Current > max) st.Current = max;

            if (st.Animating)
            {
                // If user actively drags the scrollbar thumb with the mouse, let them take over immediately
                if (Mouse.LeftButton == MouseButtonState.Pressed)
                {
                    StopState(st);
                    st.Current = sv.VerticalOffset;
                    st.Target = sv.VerticalOffset;
                    return;
                }

                // ScrollToVerticalOffset is asynchronous in WPF (commits on the next layout pass).
                // Ignore ScrollChanged callbacks caused by our own in-flight animation frames.
                if (!double.IsNaN(st.LastApplied) && Math.Abs(e.VerticalChange) > 0.001)
                {
                    double lo = Math.Min(st.Current, st.Target) - 2.0;
                    double hi = Math.Max(st.Current, st.Target) + 2.0;
                    double v = sv.VerticalOffset;
                    if (Math.Abs(v - st.LastApplied) <= 2.0 || (v >= lo && v <= hi))
                        return;
                }
                else
                {
                    return;
                }
            }

            // External scroll change (thumb drag, keyboard PageUp/Down, programmatic scroll)
            if (Math.Abs(e.VerticalChange) > 0.01)
            {
                StopState(st);
                st.Current = sv.VerticalOffset;
                st.Target = sv.VerticalOffset;
            }
        }

        private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            ScrollViewer sv = sender as ScrollViewer;
            if (sv == null || e.Handled) return;
            ScrollState st;
            if (!States.TryGetValue(sv, out st)) return;
            if (!SystemParameters.ClientAreaAnimation)
            {
                StopState(st);
                return;
            }

            // Allow nested genuinely-scrollable controls (e.g. activity log ScrollViewer or tall Prompt TextBox)
            // to handle the wheel first if they can still scroll in this direction.
            if (InnerControlCanScroll(e.OriginalSource as DependencyObject, sv, e.Delta))
                return;

            double max = sv.ScrollableHeight;
            if (max <= 0.5) return;

            double baseOffset = st.Animating ? st.Target : sv.VerticalOffset;
            // Already at boundary in the requested direction -> let an outer ScrollViewer handle it if any
            if (e.Delta > 0 && baseOffset <= 0.25) return;
            if (e.Delta < 0 && baseOffset >= max - 0.25) return;

            double lines = SystemParameters.WheelScrollLines;
            double notchPx;
            if (lines < 0)
                notchPx = Math.Max(120.0, sv.ViewportHeight * 0.85);
            else
                notchPx = Math.Max(48.0, Math.Min(180.0, lines * 32.0));

            double stepPx = (-e.Delta / 120.0) * notchPx;
            double target = baseOffset + stepPx;
            if (target < 0.0) target = 0.0;
            else if (target > max) target = max;

            bool isPrecision = (Math.Abs(e.Delta) < 120) || (Math.Abs(e.Delta) % 120 != 0);
            st.Lambda = isPrecision ? 24.0 : 16.5;

            if (!st.Animating) st.Current = sv.VerticalOffset;
            st.Target = target;
            StartState(st);
            e.Handled = true;
        }

        private static bool InnerControlCanScroll(DependencyObject origin, ScrollViewer outer, int delta)
        {
            DependencyObject cur = origin;
            while (cur != null && cur != outer)
            {
                ScrollViewer inner = cur as ScrollViewer;
                if (inner != null && inner.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled && inner.ScrollableHeight > 0.5)
                {
                    ScrollState innerState;
                    double pos = States.TryGetValue(inner, out innerState) && innerState.Animating
                        ? innerState.Target
                        : inner.VerticalOffset;

                    if ((delta > 0 && pos > 0.5) || (delta < 0 && pos < inner.ScrollableHeight - 0.5))
                        return true;
                }

                // Walk logical/visual tree safely (FlowDocument content elements are not Visuals)
                if (cur is Visual || cur is System.Windows.Media.Media3D.Visual3D)
                    cur = VisualTreeHelper.GetParent(cur);
                else
                    cur = LogicalTreeHelper.GetParent(cur);
            }
            return false;
        }

        private static void StartState(ScrollState st)
        {
            if (!st.Animating)
            {
                st.Animating = true;
                Active.Add(st);
            }
            if (!_hooked)
            {
                _hooked = true;
                _lastRenderTime = RenderPerf.NowSeconds();
                _lastRenderingStamp = TimeSpan.MinValue;
                CompositionTarget.Rendering += OnRenderFrame;
            }
        }

        private static void StopState(ScrollState st)
        {
            if (!st.Animating) return;
            st.Animating = false;
            st.LastApplied = double.NaN;
            Active.Remove(st);
            if (Active.Count == 0 && _hooked)
            {
                _hooked = false;
                CompositionTarget.Rendering -= OnRenderFrame;
            }
        }

        private static void OnRenderFrame(object sender, EventArgs e)
        {
            RenderingEventArgs rea = e as RenderingEventArgs;
            if (rea != null)
            {
                if (rea.RenderingTime == _lastRenderingStamp) return;
                _lastRenderingStamp = rea.RenderingTime;
            }

            double now = RenderPerf.NowSeconds();
            double dt = now - _lastRenderTime;
            _lastRenderTime = now;
            if (dt <= 0.0001) return;
            if (dt > 0.05) dt = 0.05;

            for (int i = Active.Count - 1; i >= 0; i--)
            {
                ScrollState st = Active[i];
                ScrollViewer sv = st.Viewer;
                if (!sv.IsVisible)
                {
                    st.Animating = false;
                    Active.RemoveAt(i);
                    continue;
                }

                double max = sv.ScrollableHeight;
                if (st.Target > max) st.Target = max;
                if (st.Target < 0.0) st.Target = 0.0;

                if (!SystemParameters.ClientAreaAnimation)
                {
                    ApplyOffset(st, st.Target);
                    st.Animating = false;
                    Active.RemoveAt(i);
                    continue;
                }

                double diff = st.Target - st.Current;
                if (Math.Abs(diff) < 0.35)
                {
                    ApplyOffset(st, st.Target);
                    st.Animating = false;
                    Active.RemoveAt(i);
                    continue;
                }

                double alpha = 1.0 - Math.Exp(-st.Lambda * dt);
                double next = st.Current + diff * alpha;
                if (next < 0.0) next = 0.0;
                else if (next > max) next = max;

                ApplyOffset(st, next);
            }

            if (Active.Count == 0 && _hooked)
            {
                _hooked = false;
                CompositionTarget.Rendering -= OnRenderFrame;
            }
        }

        private static void ApplyOffset(ScrollState st, double offset)
        {
            st.Current = offset;
            st.LastApplied = offset;
            st.Viewer.ScrollToVerticalOffset(offset);
        }
    }
}
