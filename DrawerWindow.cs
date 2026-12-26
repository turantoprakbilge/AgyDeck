using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AgyDeck
{
    public class DrawerWindow : Window
    {
        private readonly AppController _app;
        private ThemePalette _palette;

        private Border _frame;
        private DockPanel _shell;
        private TranslateTransform _shellSlide;
        private Border _headerBar;
        private TextBlock _quotaPillText;
        private Border _quietBtn;
        private System.Windows.Shapes.Path _quietBtnPath;
        private Border _pinBtn;
        private System.Windows.Shapes.Path _pinBtnPath;
        private Border _wideBtn;
        private System.Windows.Shapes.Path _wideBtnPath;

        private readonly Dictionary<string, Border> _tabButtons = new Dictionary<string, Border>();
        private readonly Dictionary<string, TextBlock> _tabLabels = new Dictionary<string, TextBlock>();
        private Border _tasksBadge;
        private TextBlock _tasksBadgeText;
        private Border _composerCard;
        private string _activeTab = "tasks";
        private ContentControl _bodyHost;
        private TranslateTransform _bodySlide;
        private bool _hasNativeBorder = false;
        private bool _initialized = false;

        // Tasks tab state
        private TextBox _promptBox;
        private ComboBox _modelCombo;
        private ComboBox _modeCombo;
        private WrapPanel _attachChips;
        private readonly List<TaskAttachment> _draftAttachments = new List<TaskAttachment>();
        private string _draftWorkDir = "";
        private string _taskFilter = "all";
        private readonly Dictionary<string, Border> _filterPills = new Dictionary<string, Border>();
        private StackPanel _taskListPanel;
        private string _expandedTaskId = "";
        private bool _updatingModelCombo = false;
        private readonly Dictionary<string, TextBlock> _liveTimerLabels = new Dictionary<string, TextBlock>();
        private readonly Dictionary<string, TextBlock> _liveActivityLabels = new Dictionary<string, TextBlock>();
        private readonly Dictionary<string, string> _renderedTaskStatuses = new Dictionary<string, string>();
        private readonly Dictionary<string, string> _renderedApprovalKeys = new Dictionary<string, string>();
        private readonly Dictionary<string, int> _renderedTurnCounts = new Dictionary<string, int>();
        private readonly Dictionary<string, List<TaskAttachment>> _followUpAttachments = new Dictionary<string, List<TaskAttachment>>();
        private readonly Dictionary<string, LiveMarkdownHost> _markdownHosts = new Dictionary<string, LiveMarkdownHost>();
        private readonly Dictionary<string, DateTime> _lastStreamRenderAt = new Dictionary<string, DateTime>();
        private readonly Dictionary<string, bool> _renderedFirstToken = new Dictionary<string, bool>();
        private readonly HashSet<string> _dirtyStreamTaskIds = new HashSet<string>();
        private ScrollViewer _taskScrollViewer;
        private bool _autoFollowStream = true;
        private DateTime _suppressUserScrollUntil = DateTime.MinValue;
        private readonly DispatcherTimer _streamFlushTimer;

        private sealed class LiveMarkdownHost
        {
            public readonly MarkdownStreamRenderer Renderer;
            public readonly FlowDocumentScrollViewer Viewer;

            public LiveMarkdownHost(ThemePalette palette)
            {
                Renderer = new MarkdownStreamRenderer(palette);
                Viewer = new FlowDocumentScrollViewer
                {
                    Document = Renderer.Document,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    IsToolBarVisible = false,
                    IsSelectionEnabled = true,
                    Background = Brushes.Transparent,
                    Padding = new Thickness(0),
                    Margin = new Thickness(0, 1, 0, 2)
                };
            }

            public void Detach()
            {
                Panel parent = Viewer.Parent as Panel;
                if (parent != null) parent.Children.Remove(Viewer);
            }
        }

        // Threads tab state
        private TextBox _threadSearchBox;
        private StackPanel _threadsPanel;
        private List<SavedConversation> _threadsCache = new List<SavedConversation>();
        private bool _threadsLoaded = false;

        // Quota tab state
        private StackPanel _quotaPanel;

        // Settings tab state
        private StackPanel _settingsPanel;
        private TextBlock _engineDiagText;
        private TextBlock _acpStatusText;
        private TextBlock _serverStatusText;

        private readonly DispatcherTimer _tickTimer;

        public DrawerWindow(AppController app)
        {
            _app = app;
            _palette = Themes.Get(_app.Settings.Theme);
            _draftWorkDir = _app.Settings.DefaultWorkDir;

            Title = "AgyDeck";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = false;
            Background = _palette.Bg;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            ShowInTaskbar = false;
            Topmost = _app.Settings.AlwaysOnTop;
            ResizeMode = ResizeMode.NoResize;
            AllowDrop = true;
            Width = _app.Settings.DrawerWide ? 536 : 408;
            Height = 604;

            BuildShell();
            ApplyThemeInternal();
            SwitchTab("tasks");
            _initialized = true;

            DragOver += delegate(object s, DragEventArgs e)
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            Drop += delegate(object s, DragEventArgs e)
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                    if (files != null && files.Length > 0) AddDraftFiles(files);
                }
                e.Handled = true;
            };

            PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape)
                {
                    Hide();
                    e.Handled = true;
                }
            };

            _streamFlushTimer = new DispatcherTimer();
            _streamFlushTimer.Interval = TimeSpan.FromMilliseconds(36);
            _streamFlushTimer.Tick += OnStreamFlushTick;

            _tickTimer = new DispatcherTimer();
            _tickTimer.Interval = TimeSpan.FromSeconds(1);
            _tickTimer.Tick += OnLiveTick;
            IsVisibleChanged += delegate
            {
                if (IsVisible && _liveTimerLabels.Count > 0) _tickTimer.Start();
                else _tickTimer.Stop();
                if (!IsVisible) _streamFlushTimer.Stop();
                else if (_dirtyStreamTaskIds.Count > 0) FlushDirtyStreams();

                if (_initialized && IsVisible && _shell != null && _shellSlide != null)
                {
                    if (SystemParameters.ClientAreaAnimation)
                    {
                        QuarticEase openEase = new QuarticEase { EasingMode = EasingMode.EaseOut };
                        _shell.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.50, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = openEase });
                        _shellSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10.0, 0.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = openEase });
                    }
                    else
                    {
                        _shell.BeginAnimation(UIElement.OpacityProperty, null);
                        _shell.Opacity = 1.0;
                        _shellSlide.BeginAnimation(TranslateTransform.YProperty, null);
                        _shellSlide.Y = 0.0;
                    }
                }
            };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            NativeWin.ApplyToolWindow(hwnd);
            _hasNativeBorder = RenderPerf.ApplyDwmRoundedFrame(this, _palette.BgColor, _palette.BorderColor, _palette.IsDark);
            if (_frame != null)
                _frame.BorderThickness = new Thickness(_hasNativeBorder ? 0 : 1);
        }

        private void BuildShell()
        {
            // Opaque hardware-accelerated surface with native Win11 DWM rounded corners & GPU drop shadow
            _frame = new Border
            {
                Margin = new Thickness(0),
                CornerRadius = new CornerRadius(0),
                BorderThickness = new Thickness(1)
            };

            _shell = new DockPanel();
            _shellSlide = new TranslateTransform(0, 0);
            _shell.RenderTransform = _shellSlide;
            _frame.Child = _shell;

            // Header bar
            _headerBar = new Border
            {
                Padding = new Thickness(14, 10, 10, 10),
                CornerRadius = new CornerRadius(0)
            };
            DockPanel.SetDock(_headerBar, Dock.Top);

            DockPanel hdrRow = new DockPanel();

            // Right utility icons
            StackPanel hdrActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(hdrActions, Dock.Right);

            _quietBtn = MakeHeaderPathIcon(BellOnGeom, "Quiet / Do Not Disturb", out _quietBtnPath, delegate { _app.ToggleQuietMode(); });
            _pinBtn = MakeHeaderPathIcon(PinGeom, "Always on top", out _pinBtnPath, delegate { _app.ToggleAlwaysOnTop(); });
            _wideBtn = MakeHeaderPathIcon(ExpandGeom, "Toggle compact / wide", out _wideBtnPath, delegate
            {
                _app.Settings.DrawerWide = !_app.Settings.DrawerWide;
                _app.SaveSettings();
                Width = _app.Settings.DrawerWide ? 536 : 408;
                _app.RepositionOverlays();
            });
            System.Windows.Shapes.Path minPath;
            Border minBtn = MakeHeaderPathIcon("M5,12 L19,12", "Collapse to companion (Esc)", out minPath, delegate { Hide(); });

            hdrActions.Children.Add(_quietBtn);
            hdrActions.Children.Add(_pinBtn);
            hdrActions.Children.Add(_wideBtn);
            hdrActions.Children.Add(minBtn);
            hdrRow.Children.Add(hdrActions);

            // Brand + quota pill
            StackPanel brand = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Shapes.Path spark = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 0,-7 L 2.2,-2.2 L 7,0 L 2.2,2.2 L 0,7 L -2.2,2.2 L -7,0 L -2.2,-2.2 Z"),
                Fill = ThemePalette.Make(ThemePalette.Parse("#DF7A58")),
                Margin = new Thickness(2, 6, 8, 6),
                VerticalAlignment = VerticalAlignment.Center
            };
            brand.Children.Add(spark);

            TextBlock title = new TextBlock
            {
                Text = "AGYDECK",
                FontFamily = Themes.MonoFont(),
                FontSize = 12.2,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "HeaderInkBrush");
            brand.Children.Add(title);

            Border quotaPill = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 2.5, 8, 2.5),
                Margin = new Thickness(10, 0, 0, 0),
                Background = ThemePalette.MakeAlpha(Colors.White, 22),
                BorderBrush = ThemePalette.MakeAlpha(Colors.White, 34),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = "Live Antigravity quota (click to view details)"
            };
            _quotaPillText = new TextBlock
            {
                Text = "quota \u2026",
                FontFamily = Themes.MonoFont(),
                FontSize = 9.5,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center
            };
            quotaPill.Child = _quotaPillText;
            quotaPill.MouseEnter += delegate { quotaPill.Background = ThemePalette.MakeAlpha(Colors.White, 38); quotaPill.BorderBrush = ThemePalette.MakeAlpha(Colors.White, 62); };
            quotaPill.MouseLeave += delegate { quotaPill.Background = ThemePalette.MakeAlpha(Colors.White, 22); quotaPill.BorderBrush = ThemePalette.MakeAlpha(Colors.White, 34); };
            quotaPill.MouseLeftButtonUp += delegate { SwitchTab("quota"); };
            AttachTactilePress(quotaPill, 0.94, 65, 130);
            brand.Children.Add(quotaPill);

            hdrRow.Children.Add(brand);
            _headerBar.Child = hdrRow;
            _shell.Children.Add(_headerBar);

            // Tab strip
            Border tabBar = new Border
            {
                Padding = new Thickness(12, 4, 12, 0),
                BorderThickness = new Thickness(0, 0, 0, 1)
            };
            tabBar.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
            tabBar.SetResourceReference(Border.BorderBrushProperty, "BorderSoftBrush");
            DockPanel.SetDock(tabBar, Dock.Top);

            StackPanel tabRow = new StackPanel { Orientation = Orientation.Horizontal };
            AddTabButton(tabRow, "tasks", "Tasks");
            AddTabButton(tabRow, "threads", "Threads");
            AddTabButton(tabRow, "quota", "Quota");
            AddTabButton(tabRow, "settings", "Settings");
            tabBar.Child = tabRow;
            _shell.Children.Add(tabBar);

            // Body container with reused TranslateTransform for smooth 120/144Hz tab transitions
            _bodySlide = new TranslateTransform(0, 0);
            _bodyHost = new ContentControl { RenderTransform = _bodySlide };
            _shell.Children.Add(_bodyHost);

            Content = _frame;
        }

        private const string BellOnGeom = "M18,8 A6,6 0 0,0 6,8 C6,15 3,17 3,17 L21,17 C21,17 18,15 18,8 M13.73,21 A2,2 0 0,1 10.27,21";
        private const string BellOffGeom = "M13.73,21 A2,2 0 0,1 10.27,21 M18.63,13 A17.89,17.89 0 0,1 18,8 A6,6 0 0,0 8.26,3.34 M6.26,6.26 A5.86,5.86 0 0,0 6,8 C6,15 3,17 3,17 L17,17 M2,2 L22,22";
        private const string PinGeom = "M12,17 L12,22 M5,17 L19,17 L17,11 L17,5 L19,3 L5,3 L7,5 L7,11 Z";
        private const string ExpandGeom = "M8,7 L3,12 L8,17 M16,7 L21,12 L16,17 M3,12 L21,12";
        private const string CollapseGeom = "M4,12 L9,12 M9,7 L9,17 M20,12 L15,12 M15,7 L15,17";

        private Border MakeHeaderPathIcon(string geomData, string tooltip, out System.Windows.Shapes.Path pathOut, Action onClick)
        {
            Border b = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(6),
                Background = Brushes.Transparent,
                Margin = new Thickness(2, 0, 0, 0),
                Cursor = Cursors.Hand,
                ToolTip = tooltip,
                RenderTransformOrigin = new Point(0.5, 0.5)
            };
            System.Windows.Automation.AutomationProperties.SetName(b, tooltip);
            ScaleTransform pressScale = new ScaleTransform(1.0, 1.0);
            b.RenderTransform = pressScale;
            System.Windows.Shapes.Path p = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(geomData),
                Stroke = Brushes.White,
                StrokeThickness = 1.85,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            p.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "HeaderInkBrush");
            Canvas cv = new Canvas { Width = 24, Height = 24 };
            cv.Children.Add(p);
            pathOut = p;
            b.Child = new Viewbox { Width = 13.5, Height = 13.5, Child = cv, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Action<double, int> animatePress = delegate(double to, int ms)
            {
                if (SystemParameters.ClientAreaAnimation)
                {
                    CubicEase ce = new CubicEase { EasingMode = EasingMode.EaseOut };
                    pressScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ce });
                    pressScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ce });
                }
                else
                {
                    pressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    pressScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    pressScale.ScaleX = 1.0;
                    pressScale.ScaleY = 1.0;
                }
            };
            b.MouseEnter += delegate { b.Background = ThemePalette.MakeAlpha(Colors.White, 34); };
            b.MouseLeave += delegate
            {
                b.Background = Brushes.Transparent;
                animatePress(1.0, 120);
            };
            b.LostMouseCapture += delegate { animatePress(1.0, 110); };
            b.MouseLeftButtonDown += delegate { animatePress(0.88, 70); };
            b.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                animatePress(1.0, 140);
                if (onClick != null) onClick();
                e.Handled = true;
            };
            return b;
        }

        private void AddTabButton(StackPanel parent, string key, string label)
        {
            Border b = new Border
            {
                Padding = new Thickness(10, 7, 10, 8),
                Margin = new Thickness(0, 0, 6, 0),
                BorderThickness = new Thickness(0, 0, 0, 2),
                BorderBrush = Brushes.Transparent,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand
            };
            StackPanel sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            TextBlock tb = new TextBlock
            {
                Text = label,
                FontFamily = Themes.UiFont(),
                FontSize = 11.8,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            sp.Children.Add(tb);
            if (key == "tasks")
            {
                _tasksBadgeText = new TextBlock
                {
                    Text = "",
                    FontFamily = Themes.MonoFont(),
                    FontSize = 9.2,
                    FontWeight = FontWeights.Bold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                _tasksBadge = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(5.5, 1, 5.5, 1),
                    Margin = new Thickness(5, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Visibility = Visibility.Collapsed,
                    Child = _tasksBadgeText
                };
                sp.Children.Add(_tasksBadge);
            }
            b.Child = sp;
            b.RenderTransformOrigin = new Point(0.5, 0.5);
            ScaleTransform tabScale = new ScaleTransform(1.0, 1.0);
            b.RenderTransform = tabScale;
            Action<double, int> animateTab = delegate(double to, int ms)
            {
                if (SystemParameters.ClientAreaAnimation)
                {
                    CubicEase ce = new CubicEase { EasingMode = EasingMode.EaseOut };
                    tabScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ce });
                    tabScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ce });
                }
                else
                {
                    tabScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    tabScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    tabScale.ScaleX = 1.0;
                    tabScale.ScaleY = 1.0;
                }
            };
            b.MouseEnter += delegate
            {
                if (_activeTab != key) tb.Foreground = _palette.Ink;
            };
            b.MouseLeave += delegate
            {
                if (_activeTab != key) tb.Foreground = _palette.Muted;
                animateTab(1.0, 110);
            };
            b.LostMouseCapture += delegate { animateTab(1.0, 100); };
            b.MouseLeftButtonDown += delegate { animateTab(0.95, 70); };
            b.MouseLeftButtonUp += delegate
            {
                animateTab(1.0, 130);
                SwitchTab(key);
            };
            _tabButtons[key] = b;
            _tabLabels[key] = tb;
            parent.Children.Add(b);
        }

        public void ApplyTheme(ThemePalette palette)
        {
            string draftText = (_activeTab == "tasks" && _promptBox != null) ? _promptBox.Text : null;
            int draftCaret = (_activeTab == "tasks" && _promptBox != null) ? _promptBox.CaretIndex : 0;
            _palette = palette;
            Topmost = _app.Settings.AlwaysOnTop;
            _markdownHosts.Clear();
            ApplyThemeInternal();
            SwitchTab(_activeTab);
            if (draftText != null && _promptBox != null)
            {
                _promptBox.Text = draftText;
                _promptBox.CaretIndex = Math.Min(draftCaret, draftText.Length);
            }
        }

        private void ApplyThemeInternal()
        {
            Resources.MergedDictionaries.Clear();
            Resources.MergedDictionaries.Add(Themes.BuildControlStyles(_palette));
            Resources["SurfaceBrush"] = _palette.Surface;
            Resources["BorderSoftBrush"] = _palette.BorderSoft;
            Resources["HeaderInkBrush"] = _palette.HeaderInk;

            Background = _palette.Bg;
            _frame.Background = _palette.Bg;
            _frame.BorderBrush = _palette.Border;
            if (new WindowInteropHelper(this).Handle != IntPtr.Zero)
            {
                _hasNativeBorder = RenderPerf.UpdateDwmTheme(this, _palette.BgColor, _palette.BorderColor, _palette.IsDark);
                _frame.BorderThickness = new Thickness(_hasNativeBorder ? 0 : 1);
            }
            _headerBar.Background = _palette.HeaderBg;
            if (_composerCard != null)
            {
                _composerCard.Background = _palette.InputBg;
                _composerCard.BorderBrush = (_promptBox != null && _promptBox.IsKeyboardFocused) ? _palette.Accent : _palette.BorderSoft;
            }
            UpdateHeaderStatusIcons();
            UpdateTabStyles();
        }

        public void UpdateHeaderStatusIcons()
        {
            _quietBtnPath.Data = Geometry.Parse(_app.Settings.QuietMode ? BellOffGeom : BellOnGeom);
            _quietBtnPath.Opacity = _app.Settings.QuietMode ? 1.0 : 0.85;
            _quietBtn.ToolTip = _app.Settings.QuietMode ? "Quiet mode ON (click to unmute)" : "Quiet / Do Not Disturb";
            _pinBtnPath.Opacity = _app.Settings.AlwaysOnTop ? 1.0 : 0.42;
            _pinBtn.ToolTip = _app.Settings.AlwaysOnTop ? "Pinned Always on Top" : "Not pinned on top";
            _wideBtnPath.Data = Geometry.Parse(_app.Settings.DrawerWide ? CollapseGeom : ExpandGeom);
        }

        public void UpdateQuotaBadge(List<QuotaEntry> usage)
        {
            if (usage == null || usage.Count == 0)
            {
                _quotaPillText.Text = "quota ?";
                return;
            }
            int g5 = -1, gw = -1;
            for (int i = 0; i < usage.Count; i++)
            {
                QuotaEntry q = usage[i];
                if (q.Group.IndexOf("Gemini", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (q.Window.IndexOf("Five", StringComparison.OrdinalIgnoreCase) >= 0) g5 = q.PercentRemaining;
                    else if (q.Window.IndexOf("Week", StringComparison.OrdinalIgnoreCase) >= 0) gw = q.PercentRemaining;
                }
            }
            if (g5 >= 0 && gw >= 0) _quotaPillText.Text = string.Format("5h {0}% \u00B7 wk {1}%", g5, gw);
            else if (g5 >= 0) _quotaPillText.Text = string.Format("5h {0}%", g5);
            else _quotaPillText.Text = usage[0].PercentRemaining + "% left";

            if (_activeTab == "quota" && _quotaPanel != null) RebuildQuotaContent();
        }

        public void UpdateModelsList(List<ModelInfo> models)
        {
            if (_modelCombo == null) return;
            _updatingModelCombo = true;
            try
            {
                string currentId = GeminiApiClient.NormalizeModel(_app.Settings.DefaultModel);
                _modelCombo.Items.Clear();
                List<ModelInfo> allowed = GeminiApiClient.GetAllowedModels();
                ComboBoxItem selectItem = null;
                for (int i = 0; i < allowed.Count; i++)
                {
                    ModelInfo m = allowed[i];
                    ComboBoxItem ci = new ComboBoxItem
                    {
                        Content = CompactModelLabel(m.Id, m.Label),
                        Tag = m.Id,
                        ToolTip = m.Label
                    };
                    _modelCombo.Items.Add(ci);
                    if (string.Equals(m.Id, currentId, StringComparison.OrdinalIgnoreCase))
                        selectItem = ci;
                }
                if (selectItem == null && _modelCombo.Items.Count > 0)
                    selectItem = _modelCombo.Items[0] as ComboBoxItem;
                _modelCombo.SelectedItem = selectItem;
                if (selectItem != null) _modelCombo.ToolTip = selectItem.ToolTip;
            }
            finally
            {
                _updatingModelCombo = false;
            }
        }

        private static string CompactModelLabel(string id, string fallback)
        {
            if (string.Equals(id, GeminiApiClient.AgyModelId, StringComparison.OrdinalIgnoreCase)) return "Helium Low";
            if (string.Equals(id, GeminiApiClient.AgyMediumModelId, StringComparison.OrdinalIgnoreCase)) return "Helium Med";
            if (string.Equals(id, GeminiApiClient.AgyXHighModelId, StringComparison.OrdinalIgnoreCase)) return "Helium XHigh";
            if (string.Equals(id, GeminiApiClient.ApiModelId, StringComparison.OrdinalIgnoreCase)) return "Helium \u00B7 API";
            return string.IsNullOrEmpty(fallback) ? ShortModelName(id) : fallback;
        }

        private void UpdateTabStyles()
        {
            int running = 0, unread = 0;
            lock (_app.Tasks)
            {
                for (int i = 0; i < _app.Tasks.Count; i++)
                {
                    if (_app.Tasks[i].IsActive()) running++;
                    else if (_app.Tasks[i].Unread) unread++;
                }
            }
            if (_tasksBadge != null && _tasksBadgeText != null)
            {
                if (running > 0)
                {
                    _tasksBadge.Visibility = Visibility.Visible;
                    _tasksBadge.Background = ThemePalette.MakeAlpha(_palette.RunningColor, (byte)(_palette.IsDark ? 55 : 28));
                    _tasksBadgeText.Foreground = _palette.Running;
                    _tasksBadgeText.Text = running.ToString();
                }
                else if (unread > 0)
                {
                    _tasksBadge.Visibility = Visibility.Visible;
                    _tasksBadge.Background = ThemePalette.MakeAlpha(_palette.AccentColor, (byte)(_palette.IsDark ? 55 : 26));
                    _tasksBadgeText.Foreground = _palette.Accent;
                    _tasksBadgeText.Text = unread.ToString();
                }
                else
                {
                    _tasksBadge.Visibility = Visibility.Collapsed;
                }
            }

            foreach (var kv in _tabButtons)
            {
                bool active = kv.Key == _activeTab;
                kv.Value.BorderBrush = active ? _palette.Accent : Brushes.Transparent;
                _tabLabels[kv.Key].Foreground = active ? _palette.Ink : _palette.Muted;
            }
        }

        public void SwitchTab(string key)
        {
            _activeTab = key;
            UpdateTabStyles();
            if (key == "threads")
            {
                _bodyHost.Content = BuildThreadsView();
                if (!_threadsLoaded) RefreshThreadsAsync();
            }
            else if (key == "quota")
            {
                _bodyHost.Content = BuildQuotaView();
                _app.RefreshUsageAsync();
            }
            else if (key == "settings")
            {
                _bodyHost.Content = BuildSettingsView();
                RefreshEngineDiagAsync();
            }
            else
            {
                _bodyHost.Content = BuildTasksView();
            }

            if (_initialized && IsVisible && _bodySlide != null)
            {
                if (SystemParameters.ClientAreaAnimation)
                {
                    QuarticEase ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
                    DoubleAnimation fadeAnim = new DoubleAnimation(0.55, 1.0, TimeSpan.FromMilliseconds(175)) { EasingFunction = ease };
                    DoubleAnimation slideAnim = new DoubleAnimation(9.0, 0.0, TimeSpan.FromMilliseconds(190)) { EasingFunction = ease };
                    _bodyHost.BeginAnimation(UIElement.OpacityProperty, fadeAnim);
                    _bodySlide.BeginAnimation(TranslateTransform.YProperty, slideAnim);
                }
                else
                {
                    _bodyHost.BeginAnimation(UIElement.OpacityProperty, null);
                    _bodyHost.Opacity = 1.0;
                    _bodySlide.BeginAnimation(TranslateTransform.YProperty, null);
                    _bodySlide.Y = 0.0;
                }
            }
        }

        public void FocusComposerWithFiles(string[] files)
        {
            if (_activeTab != "tasks") SwitchTab("tasks");
            if (files != null && files.Length > 0) AddDraftFiles(files);
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate
            {
                if (!IsVisible || _promptBox == null) return;
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                NativeWin.ForceForeground(hwnd);
                Activate();
                FocusManager.SetFocusedElement(this, _promptBox);
                _promptBox.Focus();
                Keyboard.Focus(_promptBox);
                _promptBox.CaretIndex = _promptBox.Text.Length;
            }));
        }

        public void OpenTaskDetail(string taskId)
        {
            _expandedTaskId = taskId ?? "";
            _autoFollowStream = true;
            if (!string.IsNullOrEmpty(_expandedTaskId))
                _app.MarkTaskRead(_expandedTaskId);
            if (_activeTab != "tasks") SwitchTab("tasks");
            else RefreshTasksUI();
        }

        public void PositionNear(Rect comp, Rect wa)
        {
            double targetW = _app.Settings.DrawerWide ? 536 : 408;
            double targetH = 604;
            double maxW = Math.Max(300, wa.Width - 12);
            double maxH = Math.Max(340, wa.Height - 12);
            double w = Math.Min(targetW, maxW);
            double h = Math.Min(targetH, maxH);
            if (Math.Abs(Width - w) > 0.5) Width = w;
            if (Math.Abs(Height - h) > 0.5) Height = h;

            double cx = comp.Left + comp.Width * 0.5;
            double cy = comp.Top + comp.Height * 0.5;

            bool openLeft = cx > (wa.Left + wa.Width * 0.5);
            bool openUp = cy > (wa.Top + wa.Height * 0.45);

            double left = openLeft ? comp.Right - w - 2 : comp.Left + 2;
            double top = openUp ? comp.Top - h - 6 : comp.Bottom + 6;

            if (left + w > wa.Right - 4) left = wa.Right - w - 4;
            if (left < wa.Left + 4) left = wa.Left + 4;
            if (top + h > wa.Bottom - 4) top = wa.Bottom - h - 4;
            if (top < wa.Top + 4) top = wa.Top + 4;

            Left = left;
            Top = top;
        }

        // =========================================================================
        //  TASKS TAB
        // =========================================================================
        private UIElement BuildTasksView()
        {
            DockPanel root = new DockPanel();

            // Unified modern composer card (single clean surface, highlights border on focus)
            _composerCard = new Border
            {
                Margin = new Thickness(12, 12, 12, 0),
                CornerRadius = new CornerRadius(12),
                Background = _palette.InputBg,
                BorderBrush = _palette.BorderSoft,
                BorderThickness = new Thickness(1)
            };
            DockPanel.SetDock(_composerCard, Dock.Top);

            StackPanel cp = new StackPanel();

            // Borderless prompt input with built-in pixel-aligned Tag placeholder
            _promptBox = new TextBox
            {
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalContentAlignment = VerticalAlignment.Top,
                MinHeight = 56,
                MaxHeight = 132,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = Brushes.Transparent,
                Foreground = _palette.Ink,
                CaretBrush = _palette.Accent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                FontFamily = Themes.UiFont(),
                FontSize = 12.6,
                Padding = new Thickness(11, 11, 11, 8),
                Tag = "Ask Antigravity anything\u2026"
            };
            _promptBox.GotKeyboardFocus += delegate
            {
                if (_composerCard != null) _composerCard.BorderBrush = _palette.Accent;
            };
            _promptBox.LostKeyboardFocus += delegate
            {
                if (_composerCard != null) _composerCard.BorderBrush = _palette.BorderSoft;
            };
            _promptBox.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
                {
                    e.Handled = true;
                    SubmitDraftTask();
                }
                else if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
                {
                    TryPasteClipboardImage();
                }
            };
            cp.Children.Add(_promptBox);

            // Draft attachment chips (only takes space when attachments exist)
            _attachChips = new WrapPanel { Margin = new Thickness(10, 0, 10, 4) };
            RebuildAttachmentChips();
            cp.Children.Add(_attachChips);

            // Subtle hairline divider between input and integrated toolbar
            cp.Children.Add(new Border
            {
                Height = 1,
                Background = ThemePalette.MakeAlpha(_palette.BorderSoftColor, 150),
                Margin = new Thickness(10, 0, 10, 0)
            });

            // Integrated toolbar row
            Grid ctl = new Grid { Margin = new Thickness(8, 7, 8, 7) };
            ctl.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(108) });
            ctl.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            ctl.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });
            ctl.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ctl.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ctl.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            ctl.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ctl.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            ctl.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _modelCombo = new ComboBox { Height = 28, FontSize = 11 };
            _modelCombo.SelectionChanged += delegate
            {
                if (_updatingModelCombo) return;
                ComboBoxItem ci = _modelCombo.SelectedItem as ComboBoxItem;
                if (ci != null && ci.Tag != null)
                {
                    _app.Settings.DefaultModel = ci.Tag.ToString();
                    _modelCombo.ToolTip = ci.ToolTip;
                    _app.SaveSettings();
                }
            };
            UpdateModelsList(_app.CachedModels);
            SmoothScroll.AttachComboBox(_modelCombo);
            Grid.SetColumn(_modelCombo, 0);
            ctl.Children.Add(_modelCombo);

            _modeCombo = new ComboBox { Height = 28, FontSize = 11, ToolTip = "Execution mode (Auto approves actions, Ask prompts inline)" };
            string[] modeVals = new[] { "auto", "default", "accept-edits", "plan", "sandbox" };
            string[] modeLbls = new[] { "Auto", "Ask", "Edits", "Plan", "Sandbox" };
            for (int i = 0; i < modeVals.Length; i++)
            {
                ComboBoxItem ci = new ComboBoxItem { Content = modeLbls[i], Tag = modeVals[i] };
                _modeCombo.Items.Add(ci);
                if (modeVals[i] == _app.Settings.DefaultMode) _modeCombo.SelectedItem = ci;
            }
            if (_modeCombo.SelectedItem == null) _modeCombo.SelectedIndex = 0;
            _modeCombo.SelectionChanged += delegate
            {
                ComboBoxItem ci = _modeCombo.SelectedItem as ComboBoxItem;
                if (ci != null && ci.Tag != null)
                {
                    _app.Settings.DefaultMode = ci.Tag.ToString();
                    _app.SaveSettings();
                }
            };
            SmoothScroll.AttachComboBox(_modeCombo);
            Grid.SetColumn(_modeCombo, 2);
            ctl.Children.Add(_modeCombo);

            Border attachBtn = MakeChipSvgButton(
                "M 11,5 L 11,12.5 A 3,3 0 0 1 5,12.5 L 5,4 A 2,2 0 0 1 9,4 L 9,11.5 A 1,1 0 0 1 7,11.5 L 7,5.5",
                "Attach file or image (Ctrl+V to paste)", delegate { BrowseAttachFiles(); }, true);
            Grid.SetColumn(attachBtn, 4);
            ctl.Children.Add(attachBtn);

            Border dirBtn = MakeChipSvgButton(
                "M 2,5 A 1.5,1.5 0 0 1 3.5,3.5 L 7,3.5 L 8.5,5.5 L 13,5.5 A 1.5,1.5 0 0 1 14.5,7 L 14.5,12.5 A 1.5,1.5 0 0 1 13,14 L 3.5,14 A 1.5,1.5 0 0 1 2,12.5 Z",
                "Working directory", delegate { PickWorkDir(); }, true);
            Grid.SetColumn(dirBtn, 6);
            ctl.Children.Add(dirBtn);

            Border sendBtn = MakePrimaryButton("Send \u21B5", delegate { SubmitDraftTask(); });
            sendBtn.Height = 28;
            sendBtn.CornerRadius = new CornerRadius(8);
            sendBtn.Padding = new Thickness(11, 0, 11, 0);
            sendBtn.ToolTip = "Send task (Enter). Shift+Enter for newline.";
            Grid.SetColumn(sendBtn, 8);
            ctl.Children.Add(sendBtn);

            cp.Children.Add(ctl);
            _composerCard.Child = cp;
            root.Children.Add(_composerCard);

            // Clean utility strip beneath composer: working folder + quick-prompt pills
            DockPanel metaRow = new DockPanel { Margin = new Thickness(13, 7, 13, 10) };
            DockPanel.SetDock(metaRow, Dock.Top);

            StackPanel chips = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(chips, Dock.Right);
            AddQuickTemplate(chips, "/plan", "/plan ");
            AddQuickTemplate(chips, "/goal", "/goal ");
            AddQuickTemplate(chips, "Research", "Research and summarize: ");
            AddQuickTemplate(chips, "Debug", "Inspect this folder and diagnose: ");
            metaRow.Children.Add(chips);

            StackPanel dirWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, ToolTip = _draftWorkDir };
            dirWrap.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 1,3 A 1,1 0 0 1 2,2 L 4.5,2 L 5.6,3.4 L 9,3.4 A 1,1 0 0 1 10,4.4 L 10,8.2 A 1,1 0 0 1 9,9.2 L 2,9.2 A 1,1 0 0 1 1,8.2 Z"),
                Stroke = _palette.Muted,
                StrokeThickness = 1.1,
                Width = 10,
                Height = 9,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0)
            });
            dirWrap.Children.Add(new TextBlock
            {
                Text = ShortFolderName(_draftWorkDir),
                FontFamily = Themes.MonoFont(),
                FontSize = 9.8,
                Foreground = _palette.Muted,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            dirWrap.MouseLeftButtonUp += delegate { PickWorkDir(); };
            metaRow.Children.Add(dirWrap);
            root.Children.Add(metaRow);

            // Subtle hairline separating composer section from task feed
            Border feedRule = new Border
            {
                Height = 1,
                Background = ThemePalette.MakeAlpha(_palette.BorderSoftColor, 130),
                Margin = new Thickness(12, 0, 12, 8)
            };
            DockPanel.SetDock(feedRule, Dock.Top);
            root.Children.Add(feedRule);

            // Clean segmented filter bar
            DockPanel filterRow = new DockPanel { Margin = new Thickness(12, 0, 12, 8) };
            DockPanel.SetDock(filterRow, Dock.Top);

            TextBlock clearBtn = new TextBlock
            {
                Text = "Clear done",
                FontSize = 10.6,
                FontWeight = FontWeights.Medium,
                Foreground = _palette.Muted,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(clearBtn, Dock.Right);
            clearBtn.MouseEnter += delegate { clearBtn.Foreground = _palette.Err; };
            clearBtn.MouseLeave += delegate { clearBtn.Foreground = _palette.Muted; };
            clearBtn.MouseLeftButtonUp += delegate { _app.ClearFinishedTasks(); };
            filterRow.Children.Add(clearBtn);

            StackPanel pills = new StackPanel { Orientation = Orientation.Horizontal };
            _filterPills.Clear();
            AddFilterPill(pills, "all", "All");
            AddFilterPill(pills, "active", "Running");
            AddFilterPill(pills, "unread", "Unread");
            AddFilterPill(pills, "done", "Done");
            filterRow.Children.Add(pills);
            root.Children.Add(filterRow);

            // Scrollable task list (overlay scrollbar keeps EVERY card identically aligned!)
            ScrollViewer sv = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            sv.PreviewMouseWheel += delegate(object s, MouseWheelEventArgs e)
            {
                if (e.Delta > 0) _autoFollowStream = false;
                else if (e.Delta < 0 && IsNearBottomOrExpandedEnd()) _autoFollowStream = true;
            };
            sv.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Up || e.Key == Key.PageUp || e.Key == Key.Home)
                    _autoFollowStream = false;
                else if (e.Key == Key.End)
                    _autoFollowStream = true;
            };
            sv.ScrollChanged += delegate(object s, ScrollChangedEventArgs e)
            {
                if (DateTime.UtcNow < _suppressUserScrollUntil) return;
                if (Math.Abs(e.VerticalChange) > 1.0)
                {
                    if (e.VerticalChange < 0) _autoFollowStream = false;
                    else if (IsNearBottomOrExpandedEnd()) _autoFollowStream = true;
                }
            };
            SmoothScroll.Attach(sv);
            _taskScrollViewer = sv;
            _taskListPanel = new StackPanel { Margin = new Thickness(12, 0, 12, 14) };
            sv.Content = _taskListPanel;
            root.Children.Add(sv);

            RefreshTasksUI();
            return root;
        }

        private void AddQuickTemplate(StackPanel parent, string label, string prefix)
        {
            TextBlock t = new TextBlock
            {
                Text = label,
                FontFamily = Themes.UiFont(),
                FontSize = 9.8,
                FontWeight = FontWeights.Medium,
                Foreground = _palette.Muted
            };
            Border pill = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = ThemePalette.MakeAlpha(_palette.SurfaceAltColor, (byte)(_palette.IsDark ? 120 : 145)),
                Padding = new Thickness(6.5, 2, 6.5, 2),
                Margin = new Thickness(4, 0, 0, 0),
                Cursor = Cursors.Hand,
                Child = t
            };
            pill.MouseEnter += delegate
            {
                pill.Background = ThemePalette.MakeAlpha(_palette.AccentColor, (byte)(_palette.IsDark ? 48 : 26));
                t.Foreground = _palette.Accent;
            };
            pill.MouseLeave += delegate
            {
                pill.Background = ThemePalette.MakeAlpha(_palette.SurfaceAltColor, (byte)(_palette.IsDark ? 120 : 145));
                t.Foreground = _palette.Muted;
            };
            pill.MouseLeftButtonUp += delegate
            {
                if (_promptBox != null)
                {
                    _promptBox.Text = prefix;
                    _promptBox.CaretIndex = _promptBox.Text.Length;
                    _promptBox.Focus();
                }
            };
            AttachTactilePress(pill, 0.94, 65, 125);
            parent.Children.Add(pill);
        }

        private void AddFilterPill(StackPanel parent, string key, string label)
        {
            Border b = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(0, 0, 3, 0),
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent
            };
            TextBlock tb = new TextBlock { Text = label, FontSize = 10.8, FontWeight = FontWeights.SemiBold };
            b.Child = tb;
            b.MouseEnter += delegate
            {
                if (_taskFilter != key)
                    b.Background = ThemePalette.MakeAlpha(_palette.SurfaceAltColor, 170);
            };
            b.MouseLeave += delegate
            {
                if (_taskFilter != key)
                    b.Background = Brushes.Transparent;
            };
            b.MouseLeftButtonUp += delegate
            {
                _taskFilter = key;
                RefreshTasksUI();
            };
            AttachTactilePress(b, 0.94, 65, 125);
            _filterPills[key] = b;
            parent.Children.Add(b);
        }

        public void RefreshTasksUI()
        {
            UpdateTabStyles();
            if (_taskListPanel == null || _activeTab != "tasks") return;

            foreach (var kv in _filterPills)
            {
                bool active = kv.Key == _taskFilter;
                kv.Value.Background = active ? _palette.Ink : Brushes.Transparent;
                TextBlock tb = kv.Value.Child as TextBlock;
                if (tb != null) tb.Foreground = active ? _palette.Surface : _palette.Muted;
            }

            _liveTimerLabels.Clear();
            _liveActivityLabels.Clear();
            _renderedTaskStatuses.Clear();
            _renderedApprovalKeys.Clear();
            _renderedTurnCounts.Clear();
            _dirtyStreamTaskIds.Clear();
            if (_streamFlushTimer != null) _streamFlushTimer.Stop();

            // Keep live MarkdownStreamRenderer ONLY for the currently expanded task so memory stays minimal
            // and streaming -> done reuses the exact same FlowDocumentScrollViewer (zero flash/swap!).
            List<string> staleHosts = new List<string>();
            foreach (var kv in _markdownHosts)
            {
                if (kv.Key != _expandedTaskId)
                {
                    kv.Value.Detach();
                    staleHosts.Add(kv.Key);
                }
            }
            for (int h = 0; h < staleHosts.Count; h++)
            {
                _markdownHosts.Remove(staleHosts[h]);
                _lastStreamRenderAt.Remove(staleHosts[h]);
                _renderedFirstToken.Remove(staleHosts[h]);
            }

            _taskListPanel.Children.Clear();

            List<TaskItem> items;
            lock (_app.Tasks)
            {
                items = _app.Tasks.Where(delegate(TaskItem t)
                {
                    if (_taskFilter == "active") return t.IsActive();
                    if (_taskFilter == "unread") return t.Unread;
                    if (_taskFilter == "done") return t.Status == "done" || t.Status == "failed" || t.Status == "cancelled";
                    return true;
                }).OrderByDescending(delegate(TaskItem t)
                {
                    return (t.Pinned ? 2 : 0) + (t.IsActive() ? 1 : 0);
                }).ThenByDescending(delegate(TaskItem t)
                {
                    return t.CreatedAtUtc;
                }).ToList();
            }

            if (items.Count == 0)
            {
                Border empty = new Border
                {
                    Margin = new Thickness(4, 18, 4, 8),
                    Padding = new Thickness(16),
                    CornerRadius = new CornerRadius(10),
                    Background = _palette.Surface,
                    BorderBrush = _palette.BorderSoft,
                    BorderThickness = new Thickness(1)
                };
                StackPanel ep = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                ep.Children.Add(new TextBlock
                {
                    Text = "Nothing here yet",
                    FontFamily = Themes.DisplayFont(),
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = _palette.Ink,
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                ep.Children.Add(new TextBlock
                {
                    Text = "Assign a task above and collapse back to your desktop.\nYour companion will whisper when it makes progress or finishes.",
                    FontSize = 11.2,
                    Foreground = _palette.Muted,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0, 5, 0, 0)
                });
                empty.Child = ep;
                _taskListPanel.Children.Add(empty);
                return;
            }

            for (int i = 0; i < items.Count; i++)
            {
                _renderedTaskStatuses[items[i].Id] = items[i].Status;
                _renderedApprovalKeys[items[i].Id] = (items[i].IsActive() && items[i].PendingApproval != null) ? items[i].PendingApproval.RequestKey : "";
                _renderedTurnCounts[items[i].Id] = items[i].Turns != null ? items[i].Turns.Count : 0;
                _taskListPanel.Children.Add(BuildTaskCard(items[i]));
            }
            if (_tickTimer != null)
            {
                if (IsVisible && _liveTimerLabels.Count > 0) _tickTimer.Start();
                else _tickTimer.Stop();
            }
        }

        private Border BuildTaskCard(TaskItem task)
        {
            bool expanded = (_expandedTaskId == task.Id);
            SolidColorBrush tone = _palette.Muted;
            string statusLabel = task.Status.ToUpperInvariant();
            if (task.Status == "running") { tone = _palette.Running; statusLabel = "RUNNING"; }
            else if (task.Status == "queued") { tone = _palette.Warn; statusLabel = "QUEUED"; }
            else if (task.Status == "done") { tone = _palette.Ok; statusLabel = "DONE"; }
            else if (task.Status == "failed") { tone = _palette.Err; statusLabel = "FAILED"; }
            else if (task.Status == "cancelled") { tone = _palette.Muted; statusLabel = "CANCELLED"; }

            Border card = new Border
            {
                Margin = new Thickness(0, 0, 0, 7),
                CornerRadius = new CornerRadius(10),
                Background = _palette.Surface,
                BorderBrush = expanded ? _palette.Border : _palette.BorderSoft,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            Grid cardGrid = new Grid();
            StackPanel sp = new StackPanel();
            cardGrid.Children.Add(sp);
            bool showAccentStripe = task.Unread || task.IsActive() || task.Status == "failed";
            if (showAccentStripe)
            {
                cardGrid.Children.Add(new Border
                {
                    Width = 3,
                    CornerRadius = new CornerRadius(1.5),
                    Background = tone,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 9, 0, 9),
                    IsHitTestVisible = false
                });
            }

            // Clickable header
            Border hdr = new Border
            {
                Padding = new Thickness(showAccentStripe ? 13 : 11, 9, 11, 9),
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent
            };
            StackPanel hStack = new StackPanel();

            DockPanel topRow = new DockPanel();
            TextBlock timeLbl = new TextBlock
            {
                Text = task.Status == "running"
                    ? JsonUtil.FormatElapsedShort(DateTime.UtcNow - task.StartedUtcDate())
                    : (task.DurationMs > 0 ? JsonUtil.FormatDuration(task.DurationMs) : task.CreatedLocal().ToString("HH:mm")),
                FontFamily = Themes.MonoFont(),
                FontSize = 9.8,
                Foreground = _palette.Muted,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(timeLbl, Dock.Right);
            if (task.Status == "running") _liveTimerLabels[task.Id] = timeLbl;
            topRow.Children.Add(timeLbl);

            StackPanel statusGroup = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            statusGroup.Children.Add(new Ellipse { Width = 6.5, Height = 6.5, Fill = tone, Margin = new Thickness(0, 0, 5, 0) });
            statusGroup.Children.Add(new TextBlock
            {
                Text = statusLabel,
                FontFamily = Themes.MonoFont(),
                FontSize = 9.2,
                FontWeight = FontWeights.Bold,
                Foreground = tone,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            if (task.Unread)
            {
                Border uDot = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Background = ThemePalette.MakeAlpha(tone.Color, (byte)(_palette.IsDark ? 55 : 26)),
                    Padding = new Thickness(4.5, 0.5, 4.5, 0.5),
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                uDot.Child = new TextBlock { Text = "NEW", FontFamily = Themes.MonoFont(), FontSize = 8.0, FontWeight = FontWeights.Bold, Foreground = tone };
                statusGroup.Children.Add(uDot);
            }
            if (!string.IsNullOrEmpty(task.Model))
            {
                statusGroup.Children.Add(new TextBlock
                {
                    Text = ShortModelName(task.Model),
                    FontFamily = Themes.MonoFont(),
                    FontSize = 9.1,
                    Foreground = _palette.Muted,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            topRow.Children.Add(statusGroup);
            hStack.Children.Add(topRow);

            TextBlock titleTb = new TextBlock
            {
                Text = string.IsNullOrEmpty(task.Title) ? JsonUtil.MakeTitle(task.Prompt) : task.Title,
                FontFamily = Themes.UiFont(),
                FontSize = 12.4,
                FontWeight = FontWeights.SemiBold,
                Foreground = _palette.Ink,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3.5, 0, 0)
            };
            hStack.Children.Add(titleTb);

            // Live activity or compact snippet
            string subText = "";
            if (task.IsActive()) subText = task.CurrentActivity;
            else if (task.Status == "failed" && !string.IsNullOrEmpty(task.ErrorMessage)) subText = task.ErrorMessage;
            else if (!expanded) subText = JsonUtil.Truncate(MarkdownView.StripMarkdown(task.DisplayResponse()), 125);

            if (!string.IsNullOrEmpty(subText) || task.IsActive())
            {
                TextBlock subTb = new TextBlock
                {
                    Text = subText,
                    FontSize = 11.2,
                    Foreground = task.Status == "failed" ? _palette.Err : (task.IsActive() ? _palette.Running : _palette.Muted),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2.5, 0, 0),
                    MaxHeight = 36,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                if (task.IsActive()) _liveActivityLabels[task.Id] = subTb;
                hStack.Children.Add(subTb);
            }

            hdr.Child = hStack;
            string capturedId = task.Id;
            hdr.MouseLeftButtonUp += delegate
            {
                if (_expandedTaskId == capturedId) _expandedTaskId = "";
                else
                {
                    _expandedTaskId = capturedId;
                    _autoFollowStream = true;
                    _app.MarkTaskRead(capturedId);
                }
                RefreshTasksUI();
            };
            sp.Children.Add(hdr);

            // Expanded detail view
            if (expanded)
            {
                Border body = new Border
                {
                    BorderBrush = _palette.BorderSoft,
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Padding = new Thickness(10, 8, 10, 9),
                    Background = ThemePalette.MakeAlpha(_palette.BgColor, 120),
                    CornerRadius = new CornerRadius(0, 0, 9, 9)
                };
                StackPanel bp = new StackPanel();

                // Full multi-turn output or live streaming incremental Markdown
                int turnCount = task.Turns != null ? task.Turns.Count : 0;
                if (turnCount > 1)
                {
                    int lastAssistantIdx = -1;
                    if (!task.IsActive())
                    {
                        for (int t = turnCount - 1; t >= 0; t--)
                        {
                            if (task.Turns[t].Role != "user") { lastAssistantIdx = t; break; }
                        }
                    }

                    for (int t = 0; t < turnCount; t++)
                    {
                        TaskTurn turn = task.Turns[t];
                        if (turn.Role == "user")
                        {
                            Border ub = new Border
                            {
                                Background = _palette.SurfaceAlt,
                                CornerRadius = new CornerRadius(7),
                                Padding = new Thickness(8, 5, 8, 5),
                                Margin = new Thickness(0, t == 0 ? 0 : 8, 0, 5)
                            };
                            ub.Child = new TextBlock
                            {
                                Text = turn.Text,
                                FontSize = 11.4,
                                Foreground = _palette.Ink,
                                TextWrapping = TextWrapping.Wrap
                            };
                            bp.Children.Add(ub);
                        }
                        else if (t == lastAssistantIdx)
                        {
                            // Reuse live host seamlessly when turn finishes (zero flash/swap!)
                            LiveMarkdownHost host = GetOrAttachLiveHost(task.Id, turn.Text, false, null);
                            bp.Children.Add(host.Viewer);
                        }
                        else
                        {
                            bp.Children.Add(BuildMarkdownViewer(turn.Text));
                        }
                    }
                    if (task.IsActive())
                    {
                        string ph = WaitingPlaceholder(task);
                        LiveMarkdownHost host = GetOrAttachLiveHost(task.Id, task.StreamingText, true, ph);
                        _renderedFirstToken[task.Id] = !string.IsNullOrEmpty(task.StreamingText);
                        _lastStreamRenderAt[task.Id] = DateTime.UtcNow;
                        bp.Children.Add(host.Viewer);
                    }
                }
                else
                {
                    string promptTrim = (task.Prompt ?? "").Trim();
                    string shownTitle = string.IsNullOrEmpty(task.Title) ? JsonUtil.MakeTitle(task.Prompt) : task.Title;
                    if (!string.IsNullOrEmpty(promptTrim) && (promptTrim.IndexOf('\n') >= 0 || !string.Equals(promptTrim, shownTitle, StringComparison.Ordinal)))
                    {
                        Border ub = new Border
                        {
                            Background = _palette.SurfaceAlt,
                            CornerRadius = new CornerRadius(7),
                            Padding = new Thickness(8, 5, 8, 5),
                            Margin = new Thickness(0, 0, 0, 5)
                        };
                        ub.Child = new TextBlock
                        {
                            Text = promptTrim,
                            FontSize = 11.4,
                            Foreground = _palette.Ink,
                            TextWrapping = TextWrapping.Wrap
                        };
                        bp.Children.Add(ub);
                    }

                    if (task.IsActive())
                    {
                        string ph = WaitingPlaceholder(task);
                        LiveMarkdownHost host = GetOrAttachLiveHost(task.Id, task.StreamingText, true, ph);
                        _renderedFirstToken[task.Id] = !string.IsNullOrEmpty(task.StreamingText);
                        _lastStreamRenderAt[task.Id] = DateTime.UtcNow;
                        bp.Children.Add(host.Viewer);
                    }
                    else if (!string.IsNullOrEmpty(task.DisplayResponse()))
                    {
                        LiveMarkdownHost host = GetOrAttachLiveHost(task.Id, task.DisplayResponse(), false, null);
                        bp.Children.Add(host.Viewer);
                    }
                }

                // Inline interactive approval card when ACP pauses for permission
                if (task.IsActive() && task.PendingApproval != null)
                {
                    bp.Children.Add(BuildApprovalCard(task, task.PendingApproval));
                }

                // Recent step trail (scrollable, shows up to all 40 recorded steps)
                if (task.Steps != null && task.Steps.Count > 0)
                {
                    Border stepsBox = new Border
                    {
                        Margin = new Thickness(0, 6, 0, 4),
                        Padding = new Thickness(7, 5, 7, 5),
                        CornerRadius = new CornerRadius(6),
                        Background = _palette.Surface,
                        BorderBrush = _palette.BorderSoft,
                        BorderThickness = new Thickness(1)
                    };
                    StackPanel outerSteps = new StackPanel();
                    outerSteps.Children.Add(new TextBlock
                    {
                        Text = "ACTIVITY LOG (" + task.Steps.Count + ")",
                        FontFamily = Themes.MonoFont(),
                        FontSize = 8.6,
                        FontWeight = FontWeights.Bold,
                        Foreground = _palette.Muted,
                        Margin = new Thickness(0, 0, 0, 2)
                    });
                    ScrollViewer stepSv = new ScrollViewer
                    {
                        MaxHeight = 132,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
                    };
                    SmoothScroll.Attach(stepSv);
                    StackPanel ss = new StackPanel();
                    for (int k = 0; k < task.Steps.Count; k++)
                    {
                        string stText = task.Steps[k] ?? "";
                        SolidColorBrush stBrush = _palette.InkSoft;
                        if (stText.StartsWith("Tool failed", StringComparison.OrdinalIgnoreCase) ||
                            stText.StartsWith("Blocked", StringComparison.OrdinalIgnoreCase) ||
                            stText.StartsWith("User denied", StringComparison.OrdinalIgnoreCase))
                            stBrush = _palette.Err;
                        else if (stText.StartsWith("Approved", StringComparison.OrdinalIgnoreCase) ||
                                 stText.StartsWith("User allowed", StringComparison.OrdinalIgnoreCase))
                            stBrush = _palette.Ok;
                        else if (stText.StartsWith("Waiting for approval", StringComparison.OrdinalIgnoreCase))
                            stBrush = _palette.Warn;

                        ss.Children.Add(new TextBlock
                        {
                            Text = "\u2022 " + stText,
                            FontFamily = Themes.MonoFont(),
                            FontSize = 9.6,
                            Foreground = stBrush,
                            TextWrapping = TextWrapping.Wrap
                        });
                    }
                    stepSv.Content = ss;
                    outerSteps.Children.Add(stepSv);
                    stepsBox.Child = outerSteps;
                    bp.Children.Add(stepsBox);
                }

                if (task.Status == "failed" && !string.IsNullOrEmpty(task.ErrorMessage))
                {
                    Border errBox = new Border
                    {
                        Margin = new Thickness(0, 5, 0, 4),
                        Padding = new Thickness(8, 6, 8, 6),
                        CornerRadius = new CornerRadius(6),
                        Background = ThemePalette.MakeAlpha(_palette.ErrColor, 26),
                        BorderBrush = _palette.Err,
                        BorderThickness = new Thickness(1)
                    };
                    DockPanel errDock = new DockPanel();
                    string errText = task.ErrorMessage;
                    Border errCopy = null;
                    errCopy = MakeCopyAction("Copy", _palette.Err, delegate { return errText; });
                    errCopy.VerticalAlignment = VerticalAlignment.Top;
                    errCopy.Margin = new Thickness(6, 0, 0, 0);
                    DockPanel.SetDock(errCopy, Dock.Right);
                    errDock.Children.Add(errCopy);
                    errDock.Children.Add(new TextBlock
                    {
                        Text = errText,
                        FontSize = 11,
                        Foreground = _palette.Err,
                        TextWrapping = TextWrapping.Wrap,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    errBox.Child = errDock;
                    bp.Children.Add(errBox);
                }

                // Follow-up input box when thread can continue (with attach + Ctrl+V image paste!)
                if (!task.IsActive() && !string.IsNullOrEmpty(task.ConversationId))
                {
                    List<TaskAttachment> fuAtts;
                    if (!_followUpAttachments.TryGetValue(task.Id, out fuAtts))
                    {
                        fuAtts = new List<TaskAttachment>();
                        _followUpAttachments[task.Id] = fuAtts;
                    }
                    StackPanel fuStack = new StackPanel { Margin = new Thickness(0, 7, 0, 4) };
                    WrapPanel fuChips = new WrapPanel { Margin = new Thickness(0, 0, 0, 3) };
                    Action rebuildFuChips = null;
                    rebuildFuChips = delegate
                    {
                        fuChips.Children.Clear();
                        for (int ai = 0; ai < fuAtts.Count; ai++)
                        {
                            TaskAttachment fa = fuAtts[ai];
                            Border chip = new Border
                            {
                                CornerRadius = new CornerRadius(5),
                                Background = _palette.SurfaceAlt,
                                BorderBrush = _palette.BorderSoft,
                                BorderThickness = new Thickness(1),
                                Padding = new Thickness(5, 1, 4, 1),
                                Margin = new Thickness(0, 0, 4, 2)
                            };
                            StackPanel cr = new StackPanel { Orientation = Orientation.Horizontal };
                            cr.Children.Add(new TextBlock { Text = JsonUtil.Truncate(fa.Name, 20), FontSize = 9.5, Foreground = _palette.InkSoft });
                            TextBlock rx = new TextBlock { Text = " \u00D7", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = _palette.Muted, Cursor = Cursors.Hand };
                            TaskAttachment capFa = fa;
                            rx.MouseLeftButtonUp += delegate { fuAtts.Remove(capFa); rebuildFuChips(); };
                            cr.Children.Add(rx);
                            chip.Child = cr;
                            fuChips.Children.Add(chip);
                        }
                    };
                    rebuildFuChips();
                    fuStack.Children.Add(fuChips);

                    DockPanel fu = new DockPanel();
                    TextBox fuBox = new TextBox
                    {
                        AcceptsReturn = true,
                        FontSize = 11.4,
                        Padding = new Thickness(8, 5.5, 8, 5.5),
                        Background = _palette.InputBg,
                        Foreground = _palette.Ink,
                        CaretBrush = _palette.Accent,
                        BorderBrush = _palette.BorderSoft,
                        BorderThickness = new Thickness(1),
                        TextWrapping = TextWrapping.Wrap,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        MaxHeight = 76,
                        Tag = "Reply\u2026 (Enter to send)",
                        ToolTip = "Send a follow-up (Enter sends, Shift+Enter newline, Ctrl+V pastes images)"
                    };
                    Action sendFu = delegate
                    {
                        string msg = fuBox.Text.Trim();
                        if (msg.Length > 0 || fuAtts.Count > 0)
                        {
                            List<TaskAttachment> copy = new List<TaskAttachment>(fuAtts);
                            fuAtts.Clear();
                            fuBox.Text = "";
                            _autoFollowStream = true;
                            _app.SendFollowUp(task, msg, copy);
                        }
                    };
                    Border fuSend = MakeSecondaryButton("Reply", sendFu);
                    fuSend.Margin = new Thickness(4, 0, 0, 0);
                    DockPanel.SetDock(fuSend, Dock.Right);

                    Border fuAttach = MakeChipSvgButton(
                        "M 11,5 L 11,12.5 A 3,3 0 0 1 5,12.5 L 5,4 A 2,2 0 0 1 9,4 L 9,11.5 A 1,1 0 0 1 7,11.5 L 7,5.5",
                        "Attach file or image to reply", delegate
                        {
                            Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog
                            {
                                Multiselect = true,
                                Title = "Attach files to follow-up"
                            };
                            if (dlg.ShowDialog() == true)
                            {
                                AddFilesToList(fuAtts, dlg.FileNames);
                                rebuildFuChips();
                            }
                        });
                    fuAttach.Margin = new Thickness(4, 0, 0, 0);
                    DockPanel.SetDock(fuAttach, Dock.Right);

                    fuBox.PreviewKeyDown += delegate(object s, KeyEventArgs e)
                    {
                        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
                        {
                            e.Handled = true;
                            sendFu();
                        }
                        else if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
                        {
                            string[] pasted = GrabClipboardFilesOrImage();
                            if (pasted != null && pasted.Length > 0)
                            {
                                AddFilesToList(fuAtts, pasted);
                                rebuildFuChips();
                            }
                        }
                    };
                    fu.Children.Add(fuSend);
                    fu.Children.Add(fuAttach);
                    fu.Children.Add(fuBox);
                    fuStack.Children.Add(fu);
                    bp.Children.Add(fuStack);
                }

                // Action footer bar
                DockPanel actions = new DockPanel { Margin = new Thickness(0, 5, 0, 0) };
                string tokStr = JsonUtil.FormatTokens(task.TotalTokens);
                string ttftPart = (task.TtftMs > 0 && !task.IsActive()) ? ("1st " + JsonUtil.FormatDuration(task.TtftMs) + "  \u00B7  ") : "";
                TextBlock meta = new TextBlock
                {
                    Text = ttftPart +
                           (string.IsNullOrEmpty(tokStr) ? "" : tokStr + "  \u00B7  ") +
                           (string.IsNullOrEmpty(task.WorkDir) ? "" : ShortFolderName(task.WorkDir)),
                    FontFamily = Themes.MonoFont(),
                    FontSize = 9.2,
                    Foreground = _palette.Muted,
                    VerticalAlignment = VerticalAlignment.Center
                };
                DockPanel.SetDock(meta, Dock.Right);
                actions.Children.Add(meta);

                WrapPanel btnRow = new WrapPanel();
                if (task.IsActive())
                {
                    btnRow.Children.Add(MakeTinyAction("Stop", _palette.Err, delegate { _app.CancelTask(task.Id); }));
                }
                else
                {
                    if (!string.IsNullOrEmpty(task.DisplayResponse()))
                    {
                        TaskItem capTask = task;
                        btnRow.Children.Add(MakeCopyAction("Copy", _palette.Accent, delegate { return capTask.DisplayResponse(); }));
                    }
                    if (!string.IsNullOrEmpty(task.ConversationId))
                    {
                        btnRow.Children.Add(MakeTinyAction("Open CLI", _palette.InkSoft, delegate { _app.OpenInTerminal(task.ConversationId, task.WorkDir); }));
                    }
                    btnRow.Children.Add(MakeTinyAction("Retry", _palette.InkSoft, delegate { _app.RetryTask(task); }));
                    btnRow.Children.Add(MakeTinyAction(task.Pinned ? "Unpin" : "Pin", _palette.InkSoft, delegate
                    {
                        task.Pinned = !task.Pinned;
                        _app.SaveTasks();
                        RefreshTasksUI();
                    }));
                    btnRow.Children.Add(MakeTinyAction("Delete", _palette.Err, delegate { _app.DeleteTask(task.Id); }));
                }
                actions.Children.Add(btnRow);
                bp.Children.Add(actions);

                body.Child = bp;
                sp.Children.Add(body);
            }

            card.Child = cardGrid;
            return card;
        }

        private FlowDocumentScrollViewer BuildMarkdownViewer(string md)
        {
            FlowDocumentScrollViewer v = new FlowDocumentScrollViewer
            {
                Document = MarkdownView.Render(md, _palette),
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                IsToolBarVisible = false,
                IsSelectionEnabled = true,
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 1, 0, 2)
            };
            return v;
        }

        private LiveMarkdownHost GetOrAttachLiveHost(string taskId, string markdown, bool isStreaming, string emptyPlaceholder)
        {
            LiveMarkdownHost host;
            if (!_markdownHosts.TryGetValue(taskId, out host))
            {
                host = new LiveMarkdownHost(_palette);
                _markdownHosts[taskId] = host;
            }
            else
            {
                host.Detach();
                host.Renderer.UpdatePalette(_palette);
            }
            host.Renderer.Update(markdown, isStreaming, emptyPlaceholder);
            return host;
        }

        private static string WaitingPlaceholder(TaskItem task)
        {
            if (task == null) return "Thinking\u2026";
            if (task.Status == "queued") return "Queued\u2026";
            string act = (task.CurrentActivity ?? "").Trim();
            if (string.IsNullOrEmpty(act) || act.StartsWith("Writing response", StringComparison.OrdinalIgnoreCase))
                return "Waiting for first token\u2026";
            return act;
        }

        private bool IsNearBottomOrExpandedEnd()
        {
            if (_taskScrollViewer == null) return true;
            double max = _taskScrollViewer.ScrollableHeight;
            if (max <= 1.0) return true;
            if ((max - _taskScrollViewer.VerticalOffset) <= 52.0) return true;
            LiveMarkdownHost host;
            if (!string.IsNullOrEmpty(_expandedTaskId) && _markdownHosts.TryGetValue(_expandedTaskId, out host) && host.Viewer.IsLoaded)
            {
                try
                {
                    Point bottom = host.Viewer.TransformToAncestor(_taskScrollViewer).Transform(new Point(0, host.Viewer.ActualHeight));
                    return bottom.Y <= (_taskScrollViewer.ViewportHeight + 52.0);
                }
                catch { }
            }
            return false;
        }

        private void MaybeAutoScrollActiveTask(string taskId)
        {
            if (!_autoFollowStream || _taskScrollViewer == null || taskId != _expandedTaskId) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
            {
                if (!_autoFollowStream || _taskScrollViewer == null || taskId != _expandedTaskId) return;
                LiveMarkdownHost host;
                if (!_markdownHosts.TryGetValue(taskId, out host) || !host.Viewer.IsLoaded) return;
                try
                {
                    Point bottom = host.Viewer.TransformToAncestor(_taskListPanel).Transform(new Point(0, host.Viewer.ActualHeight));
                    double desiredBottom = bottom.Y + 42.0; // leave breathing room for footer bar
                    double viewBottom = _taskScrollViewer.VerticalOffset + _taskScrollViewer.ViewportHeight;
                    if (desiredBottom > viewBottom + 4.0)
                    {
                        double target = Math.Min(_taskScrollViewer.ScrollableHeight, desiredBottom - _taskScrollViewer.ViewportHeight);
                        if (target > _taskScrollViewer.VerticalOffset + 2.0)
                        {
                            _suppressUserScrollUntil = DateTime.UtcNow.AddMilliseconds(180);
                            _taskScrollViewer.ScrollToVerticalOffset(target);
                        }
                    }
                }
                catch { }
            }));
        }

        private void OnStreamFlushTick(object sender, EventArgs e)
        {
            _streamFlushTimer.Stop();
            FlushDirtyStreams();
        }

        private void FlushDirtyStreams()
        {
            if (_dirtyStreamTaskIds.Count == 0 || _activeTab != "tasks") return;
            List<string> ids = new List<string>(_dirtyStreamTaskIds);
            _dirtyStreamTaskIds.Clear();
            for (int i = 0; i < ids.Count; i++)
            {
                string id = ids[i];
                TaskItem task;
                lock (_app.Tasks)
                {
                    task = _app.Tasks.FirstOrDefault(delegate(TaskItem x) { return x.Id == id; });
                }
                if (task != null && task.IsActive())
                    ApplyLiveStreamRender(task);
            }
        }

        private void ApplyLiveStreamRender(TaskItem task)
        {
            LiveMarkdownHost host;
            if (!_markdownHosts.TryGetValue(task.Id, out host)) return;
            string streamTxt = task.StreamingText ?? "";
            host.Renderer.Update(streamTxt, true, WaitingPlaceholder(task));
            _lastStreamRenderAt[task.Id] = DateTime.UtcNow;
            if (!string.IsNullOrEmpty(streamTxt)) _renderedFirstToken[task.Id] = true;
            MaybeAutoScrollActiveTask(task.Id);
        }

        private Border BuildApprovalCard(TaskItem task, PendingPermission perm)
        {
            Border card = new Border
            {
                Margin = new Thickness(0, 4, 0, 6),
                Padding = new Thickness(9, 8, 9, 8),
                CornerRadius = new CornerRadius(8),
                Background = ThemePalette.MakeAlpha(_palette.WarnColor, 26),
                BorderBrush = _palette.Warn,
                BorderThickness = new Thickness(1.2)
            };
            StackPanel sp = new StackPanel();
            StackPanel hdr = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
            hdr.Children.Add(new TextBlock
            {
                Text = "APPROVAL NEEDED",
                FontFamily = Themes.MonoFont(),
                FontSize = 9.0,
                FontWeight = FontWeights.Bold,
                Foreground = _palette.Warn
            });
            if (perm.BypassSandbox)
            {
                Border badge = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Background = _palette.Err,
                    Padding = new Thickness(4, 0, 4, 0),
                    Margin = new Thickness(6, 0, 0, 0)
                };
                badge.Child = new TextBlock { Text = "HOST", FontSize = 8.0, FontWeight = FontWeights.Bold, Foreground = ThemePalette.ContrastOn(_palette.ErrColor) };
                hdr.Children.Add(badge);
            }
            sp.Children.Add(hdr);
            sp.Children.Add(new TextBlock
            {
                Text = perm.Title,
                FontSize = 11.4,
                FontWeight = FontWeights.SemiBold,
                Foreground = _palette.Ink,
                TextWrapping = TextWrapping.Wrap
            });
            if (!string.IsNullOrEmpty(perm.Detail) && perm.Detail != perm.Title)
            {
                sp.Children.Add(new TextBlock
                {
                    Text = perm.Detail,
                    FontFamily = Themes.MonoFont(),
                    FontSize = 9.6,
                    Foreground = _palette.InkSoft,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 5)
                });
            }

            WrapPanel btns = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            string reqKey = perm.RequestKey;
            PermissionOption firstAllow = null;
            PermissionOption allowOnceOpt = null;
            for (int i = 0; i < perm.Options.Count; i++)
            {
                PermissionOption opt = perm.Options[i];
                string kind = (opt.Kind ?? "").ToLowerInvariant();
                bool isAllow = kind.StartsWith("allow", StringComparison.Ordinal);
                if (isAllow && firstAllow == null) firstAllow = opt;
                if (kind == "allow_once" && allowOnceOpt == null) allowOnceOpt = opt;
                PermissionOption capOpt = opt;
                btns.Children.Add(MakeTinyAction(opt.Name, isAllow ? _palette.Ok : _palette.Err, delegate
                {
                    _app.ResolvePermission(task, reqKey, capOpt.OptionId, false);
                }));
            }
            PermissionOption scopedAllow = allowOnceOpt ?? firstAllow;
            if (scopedAllow != null)
            {
                PermissionOption capAllow = scopedAllow;
                btns.Children.Add(MakeTinyAction("Allow all in task", _palette.Accent, delegate
                {
                    _app.ResolvePermission(task, reqKey, capAllow.OptionId, true);
                }));
            }
            sp.Children.Add(btns);
            card.Child = sp;
            return card;
        }

        public void UpdateLiveTaskStream(TaskItem task)
        {
            if (_activeTab != "tasks" || task == null) return;
            string prevStatus;
            string prevApproval;
            int prevTurns;
            string curApproval = (task.IsActive() && task.PendingApproval != null) ? task.PendingApproval.RequestKey : "";
            int curTurns = task.Turns != null ? task.Turns.Count : 0;
            if (!_renderedTaskStatuses.TryGetValue(task.Id, out prevStatus) || prevStatus != task.Status ||
                !_renderedApprovalKeys.TryGetValue(task.Id, out prevApproval) || prevApproval != curApproval ||
                !_renderedTurnCounts.TryGetValue(task.Id, out prevTurns) || prevTurns != curTurns)
            {
                RefreshTasksUI();
                return;
            }
            string streamTxt = task.StreamingText ?? "";
            TextBlock act;
            if (_liveActivityLabels.TryGetValue(task.Id, out act))
            {
                if (!string.IsNullOrEmpty(streamTxt) && _expandedTaskId != task.Id)
                {
                    string compact = MarkdownView.StripMarkdown(streamTxt);
                    if (compact.Length > 105) compact = "\u2026" + compact.Substring(compact.Length - 102);
                    act.Text = compact + " \u258D";
                }
                else
                {
                    act.Text = task.CurrentActivity;
                }
            }

            if (_expandedTaskId == task.Id && _markdownHosts.ContainsKey(task.Id))
            {
                bool hadFirstToken = false;
                _renderedFirstToken.TryGetValue(task.Id, out hadFirstToken);
                DateTime lastAt = DateTime.MinValue;
                _lastStreamRenderAt.TryGetValue(task.Id, out lastAt);
                double elapsedMs = (DateTime.UtcNow - lastAt).TotalMilliseconds;

                // 0ms immediate flush on the first token (or when activity changes before tokens),
                // plus gentle 36ms coalesce + trailing-edge flush timer for subsequent bursts!
                if ((!hadFirstToken && !string.IsNullOrEmpty(streamTxt)) || string.IsNullOrEmpty(streamTxt) || elapsedMs >= 36.0)
                {
                    _dirtyStreamTaskIds.Remove(task.Id);
                    ApplyLiveStreamRender(task);
                }
                else
                {
                    _dirtyStreamTaskIds.Add(task.Id);
                    if (!_streamFlushTimer.IsEnabled) _streamFlushTimer.Start();
                }
            }
        }

        private void OnLiveTick(object sender, EventArgs e)
        {
            if (!IsVisible) return;
            if (_activeTab == "tasks")
            {
                lock (_app.Tasks)
                {
                    foreach (var kv in _liveTimerLabels)
                    {
                        TaskItem t = _app.Tasks.FirstOrDefault(delegate(TaskItem x) { return x.Id == kv.Key; });
                        if (t != null && t.Status == "running")
                            kv.Value.Text = JsonUtil.FormatElapsedShort(DateTime.UtcNow - t.StartedUtcDate());
                    }
                }
            }
        }

        private void SubmitDraftTask()
        {
            if (_promptBox == null) return;
            string prompt = _promptBox.Text.Trim();
            if (prompt.Length == 0 && _draftAttachments.Count == 0)
            {
                _promptBox.Focus();
                return;
            }
            string model = "";
            ModelInfo mi = _modelCombo != null ? _modelCombo.SelectedItem as ModelInfo : null;
            if (mi != null) model = mi.Id;

            string mode = _app.Settings.DefaultMode;
            if (_modeCombo != null)
            {
                ComboBoxItem ci = _modeCombo.SelectedItem as ComboBoxItem;
                if (ci != null && ci.Tag != null) mode = ci.Tag.ToString();
            }

            List<TaskAttachment> atts = new List<TaskAttachment>(_draftAttachments);
            string dir = string.IsNullOrEmpty(_draftWorkDir) ? _app.Settings.DefaultWorkDir : _draftWorkDir;

            _promptBox.Text = "";
            _draftAttachments.Clear();
            RebuildAttachmentChips();

            TaskItem created = _app.AssignNewTask(prompt, model, mode, dir, atts);
            _expandedTaskId = created.Id;
            _autoFollowStream = true;
            RefreshTasksUI();
            if (_taskScrollViewer != null)
            {
                _suppressUserScrollUntil = DateTime.UtcNow.AddMilliseconds(180);
                _taskScrollViewer.ScrollToTop();
            }
        }

        private void BrowseAttachFiles()
        {
            Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog
            {
                Multiselect = true,
                Title = "Attach files to task"
            };
            if (dlg.ShowDialog() == true)
                AddDraftFiles(dlg.FileNames);
        }

        private void TryPasteClipboardImage()
        {
            string[] pasted = GrabClipboardFilesOrImage();
            if (pasted != null && pasted.Length > 0) AddDraftFiles(pasted);
        }

        private string[] GrabClipboardFilesOrImage()
        {
            try
            {
                if (Clipboard.ContainsImage())
                {
                    BitmapSource img = Clipboard.GetImage();
                    if (img != null)
                    {
                        string file = System.IO.Path.Combine(StoragePaths.GetAttachmentsDir(),
                            "paste-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".png");
                        using (FileStream fs = new FileStream(file, FileMode.Create))
                        {
                            PngBitmapEncoder enc = new PngBitmapEncoder();
                            enc.Frames.Add(BitmapFrame.Create(img));
                            enc.Save(fs);
                        }
                        return new[] { file };
                    }
                }
                else if (Clipboard.ContainsFileDropList())
                {
                    var list = Clipboard.GetFileDropList();
                    string[] arr = new string[list.Count];
                    list.CopyTo(arr, 0);
                    return arr;
                }
            }
            catch { }
            return null;
        }

        private void AddDraftFiles(string[] paths)
        {
            AddFilesToList(_draftAttachments, paths);
            RebuildAttachmentChips();
        }

        private static void AddFilesToList(List<TaskAttachment> target, string[] paths)
        {
            if (target == null || paths == null) return;
            for (int i = 0; i < paths.Length; i++)
            {
                string p = paths[i];
                if (string.IsNullOrEmpty(p) || !File.Exists(p)) continue;
                bool exists = target.Any(delegate(TaskAttachment a) { return string.Equals(a.Path, p, StringComparison.OrdinalIgnoreCase); });
                if (!exists)
                {
                    long len = 0;
                    try { len = new FileInfo(p).Length; } catch { }
                    target.Add(new TaskAttachment { Name = System.IO.Path.GetFileName(p), Path = p, Size = len });
                }
            }
        }

        private void RebuildAttachmentChips()
        {
            if (_attachChips == null) return;
            _attachChips.Children.Clear();
            _attachChips.Visibility = _draftAttachments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            for (int i = 0; i < _draftAttachments.Count; i++)
            {
                TaskAttachment att = _draftAttachments[i];
                Border chip = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Background = _palette.SurfaceAlt,
                    BorderBrush = _palette.BorderSoft,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(6, 2, 5, 2),
                    Margin = new Thickness(0, 0, 4, 4)
                };
                StackPanel row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new TextBlock
                {
                    Text = JsonUtil.Truncate(att.Name, 22),
                    FontSize = 10,
                    Foreground = _palette.InkSoft,
                    VerticalAlignment = VerticalAlignment.Center
                });
                TextBlock x = new TextBlock
                {
                    Text = " \u00D7",
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Foreground = _palette.Muted,
                    Cursor = Cursors.Hand
                };
                TaskAttachment captured = att;
                x.MouseLeftButtonUp += delegate
                {
                    _draftAttachments.Remove(captured);
                    RebuildAttachmentChips();
                };
                row.Children.Add(x);
                chip.Child = row;
                _attachChips.Children.Add(chip);
            }
        }

        private void PickWorkDir()
        {
            using (System.Windows.Forms.FolderBrowserDialog dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = "Choose working folder for Antigravity tasks";
                if (Directory.Exists(_draftWorkDir)) dlg.SelectedPath = _draftWorkDir;
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrEmpty(dlg.SelectedPath))
                {
                    _draftWorkDir = dlg.SelectedPath;
                    _app.Settings.DefaultWorkDir = dlg.SelectedPath;
                    if (!_app.Settings.RecentDirs.Contains(dlg.SelectedPath))
                    {
                        _app.Settings.RecentDirs.Insert(0, dlg.SelectedPath);
                        if (_app.Settings.RecentDirs.Count > 8) _app.Settings.RecentDirs.RemoveAt(8);
                    }
                    _app.SaveSettings();
                    if (_activeTab == "tasks") SwitchTab("tasks");
                }
            }
        }

        // =========================================================================
        //  THREADS TAB (CLI Saved Conversations)
        // =========================================================================
        private UIElement BuildThreadsView()
        {
            DockPanel root = new DockPanel { Margin = new Thickness(10) };

            DockPanel top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(top, Dock.Top);

            Border refreshBtn = MakeSecondaryButton("Refresh", delegate { RefreshThreadsAsync(); });
            DockPanel.SetDock(refreshBtn, Dock.Right);
            refreshBtn.Margin = new Thickness(6, 0, 0, 0);
            top.Children.Add(refreshBtn);

            _threadSearchBox = new TextBox
            {
                FontSize = 11.6,
                Padding = new Thickness(9, 5.5, 9, 5.5),
                Background = _palette.InputBg,
                Foreground = _palette.Ink,
                CaretBrush = _palette.Accent,
                BorderBrush = _palette.BorderSoft,
                BorderThickness = new Thickness(1),
                Tag = "Search saved CLI threads\u2026",
                ToolTip = "Filter saved CLI conversations"
            };
            _threadSearchBox.TextChanged += delegate { RenderThreadsList(); };
            top.Children.Add(_threadSearchBox);
            root.Children.Add(top);

            TextBlock note = new TextBlock
            {
                Text = "Saved Antigravity CLI threads — resume any conversation directly in AgyDeck or terminal.",
                FontSize = 10.2,
                Foreground = _palette.Muted,
                Margin = new Thickness(2, 0, 2, 7),
                TextWrapping = TextWrapping.Wrap
            };
            DockPanel.SetDock(note, Dock.Top);
            root.Children.Add(note);

            ScrollViewer sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            SmoothScroll.Attach(sv);
            _threadsPanel = new StackPanel();
            sv.Content = _threadsPanel;
            root.Children.Add(sv);

            RenderThreadsList();
            return root;
        }

        private void RefreshThreadsAsync()
        {
            if (_threadsPanel != null)
            {
                _threadsPanel.Children.Clear();
                _threadsPanel.Children.Add(new TextBlock { Text = "Loading conversations\u2026", FontSize = 11.5, Foreground = _palette.Muted, Margin = new Thickness(4, 12, 4, 0) });
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<SavedConversation> list = AgyRunner.ListConversations(50);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _threadsCache = list;
                    _threadsLoaded = true;
                    if (_activeTab == "threads") RenderThreadsList();
                }));
            });
        }

        private void RenderThreadsList()
        {
            if (_threadsPanel == null) return;
            _threadsPanel.Children.Clear();
            string q = _threadSearchBox != null ? _threadSearchBox.Text.Trim().ToLowerInvariant() : "";
            var filtered = _threadsCache.Where(delegate(SavedConversation c)
            {
                if (q.Length == 0) return true;
                return (c.Title ?? "").ToLowerInvariant().Contains(q) || (c.Id ?? "").ToLowerInvariant().Contains(q);
            }).ToList();

            if (filtered.Count == 0)
            {
                _threadsPanel.Children.Add(new TextBlock
                {
                    Text = _threadsLoaded ? "No matching CLI threads found." : "Click Refresh to load saved CLI conversations.",
                    FontSize = 11.2, Foreground = _palette.Muted, Margin = new Thickness(4, 12, 4, 0)
                });
                return;
            }

            for (int i = 0; i < filtered.Count; i++)
            {
                SavedConversation c = filtered[i];
                Border row = new Border
                {
                    Margin = new Thickness(0, 0, 0, 6),
                    Padding = new Thickness(10, 8, 10, 8),
                    CornerRadius = new CornerRadius(9),
                    Background = _palette.Surface,
                    BorderBrush = _palette.BorderSoft,
                    BorderThickness = new Thickness(1)
                };
                StackPanel sp = new StackPanel();
                sp.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrEmpty(c.Title) ? "(untitled)" : c.Title,
                    FontSize = 11.8,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = _palette.Ink,
                    TextWrapping = TextWrapping.Wrap
                });
                DockPanel meta = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
                StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal };
                DockPanel.SetDock(btns, Dock.Right);
                SavedConversation captured = c;
                btns.Children.Add(MakeTinyAction("Resume", _palette.Accent, delegate
                {
                    TaskItem t = _app.ImportThreadForFollowUp(captured);
                    if (t != null)
                    {
                        _expandedTaskId = t.Id;
                        SwitchTab("tasks");
                    }
                }));
                btns.Children.Add(MakeTinyAction("CLI", _palette.InkSoft, delegate
                {
                    _app.OpenInTerminal(captured.Id, _app.Settings.DefaultWorkDir);
                }));
                meta.Children.Add(btns);
                meta.Children.Add(new TextBlock
                {
                    Text = c.ModifiedText + "  \u00B7  " + c.SizeText + "  \u00B7  " + c.Status,
                    FontFamily = Themes.MonoFont(),
                    FontSize = 9.5,
                    Foreground = _palette.Muted,
                    VerticalAlignment = VerticalAlignment.Center
                });
                sp.Children.Add(meta);
                row.Child = sp;
                _threadsPanel.Children.Add(row);
            }
        }

        // =========================================================================
        //  QUOTA & STATS TAB
        // =========================================================================
        private UIElement BuildQuotaView()
        {
            ScrollViewer sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(12) };
            SmoothScroll.Attach(sv);
            _quotaPanel = new StackPanel();
            sv.Content = _quotaPanel;
            RebuildQuotaContent();
            return sv;
        }

        private void RebuildQuotaContent()
        {
            if (_quotaPanel == null) return;
            _quotaPanel.Children.Clear();

            DockPanel top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            Border refBtn = MakeSecondaryButton("Refresh", delegate { _app.RefreshUsageAsync(); });
            DockPanel.SetDock(refBtn, Dock.Right);
            top.Children.Add(refBtn);
            top.Children.Add(new TextBlock
            {
                Text = "Plan Quota & Activity",
                FontFamily = Themes.DisplayFont(),
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = _palette.Ink,
                VerticalAlignment = VerticalAlignment.Center
            });
            _quotaPanel.Children.Add(top);

            List<QuotaEntry> usage = _app.CachedUsage;
            if (usage == null || usage.Count == 0)
            {
                _quotaPanel.Children.Add(new TextBlock
                {
                    Text = "Fetching live quota from agy usage\u2026",
                    FontSize = 11.4, Foreground = _palette.Muted, Margin = new Thickness(0, 4, 0, 12)
                });
            }
            else
            {
                for (int i = 0; i < usage.Count; i++)
                {
                    QuotaEntry q = usage[i];
                    Border card = new Border
                    {
                        Margin = new Thickness(0, 0, 0, 8),
                        Padding = new Thickness(11, 9, 11, 9),
                        CornerRadius = new CornerRadius(10),
                        Background = _palette.Surface,
                        BorderBrush = _palette.BorderSoft,
                        BorderThickness = new Thickness(1)
                    };
                    StackPanel cs = new StackPanel();
                    DockPanel row = new DockPanel();
                    TextBlock pct = new TextBlock
                    {
                        Text = q.PercentRemaining + "%",
                        FontFamily = Themes.MonoFont(),
                        FontSize = 12,
                        FontWeight = FontWeights.Bold,
                        Foreground = q.PercentRemaining <= 20 ? _palette.Err : (q.PercentRemaining <= 45 ? _palette.Warn : _palette.Ok)
                    };
                    DockPanel.SetDock(pct, Dock.Right);
                    row.Children.Add(pct);
                    row.Children.Add(new TextBlock
                    {
                        Text = q.Group + " \u2014 " + q.Window.Replace(" Remaining", ""),
                        FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = _palette.Ink
                    });
                    cs.Children.Add(row);

                    Border track = new Border { Height = 7, CornerRadius = new CornerRadius(3.5), Background = _palette.SurfaceAlt, Margin = new Thickness(0, 6, 0, 4) };
                    Grid barGrid = new Grid();
                    barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.5, q.PercentRemaining), GridUnitType.Star) });
                    barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, 100 - q.PercentRemaining), GridUnitType.Star) });
                    Border fill = new Border
                    {
                        CornerRadius = new CornerRadius(3.5),
                        Background = q.PercentRemaining <= 20 ? _palette.Err : (q.PercentRemaining <= 45 ? _palette.Warn : _palette.Ok)
                    };
                    Grid.SetColumn(fill, 0);
                    barGrid.Children.Add(fill);
                    track.Child = barGrid;
                    cs.Children.Add(track);

                    cs.Children.Add(new TextBlock
                    {
                        Text = "Resets " + q.ShortReset(),
                        FontFamily = Themes.MonoFont(),
                        FontSize = 9.5,
                        Foreground = _palette.Muted
                    });
                    card.Child = cs;
                    _quotaPanel.Children.Add(card);
                }
            }

            // Local productivity summary
            int todayDone = 0, totalDone = 0, active = 0;
            long totalMs = 0, totalTok = 0;
            lock (_app.Tasks)
            {
                DateTime today = DateTime.Today;
                for (int i = 0; i < _app.Tasks.Count; i++)
                {
                    TaskItem t = _app.Tasks[i];
                    if (t.IsActive()) active++;
                    if (t.Status == "done")
                    {
                        totalDone++;
                        if (t.CreatedLocal().Date == today) todayDone++;
                        totalMs += t.DurationMs;
                    }
                    totalTok += t.TotalTokens;
                }
            }
            string avgStr = totalDone > 0 ? JsonUtil.FormatDuration(totalMs / totalDone) : "\u2014";

            _quotaPanel.Children.Add(new TextBlock
            {
                Text = "AGYDECK SESSION STATS",
                FontFamily = Themes.MonoFont(),
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = _palette.Muted,
                Margin = new Thickness(2, 10, 0, 6)
            });

            UniformGrid statsGrid = new UniformGrid { Columns = 2 };
            statsGrid.Children.Add(MakeStatCard("DONE TODAY", todayDone.ToString()));
            statsGrid.Children.Add(MakeStatCard("RUNNING NOW", active.ToString()));
            statsGrid.Children.Add(MakeStatCard("AVG DURATION", avgStr));
            statsGrid.Children.Add(MakeStatCard("TOTAL TOKENS", totalTok > 0 ? JsonUtil.FormatTokens((int)Math.Min(int.MaxValue, totalTok)).Replace(" tok", "") : "0"));
            _quotaPanel.Children.Add(statsGrid);
        }

        private Border MakeStatCard(string label, string val)
        {
            Border b = new Border
            {
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(10, 8, 10, 8),
                CornerRadius = new CornerRadius(9),
                Background = _palette.Surface,
                BorderBrush = _palette.BorderSoft,
                BorderThickness = new Thickness(1)
            };
            StackPanel sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = label, FontFamily = Themes.MonoFont(), FontSize = 9, Foreground = _palette.Muted });
            sp.Children.Add(new TextBlock { Text = val, FontFamily = Themes.DisplayFont(), FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = _palette.Ink, Margin = new Thickness(0, 2, 0, 0) });
            b.Child = sp;
            return b;
        }

        // =========================================================================
        //  SETTINGS TAB
        // =========================================================================
        private UIElement BuildSettingsView()
        {
            ScrollViewer sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(12) };
            SmoothScroll.Attach(sv);
            _settingsPanel = new StackPanel();
            AppSettings s = _app.Settings;

            // Companion Persona picker
            _settingsPanel.Children.Add(MakeSectionHeading("COMPANION"));
            UniformGrid pGrid = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 10) };
            string[] pKeys = new[] { "clip98", "spark", "bytebot", "orb" };
            string[] pNames = new[] { "Clip-98", "Spark", "ByteBot", "Orb" };
            for (int i = 0; i < pKeys.Length; i++)
            {
                string pk = pKeys[i];
                bool sel = (s.Persona == pk);
                Border pb = new Border
                {
                    Margin = new Thickness(0, 0, 5, 0),
                    Padding = new Thickness(4, 6, 4, 6),
                    CornerRadius = new CornerRadius(10),
                    Background = _palette.Surface,
                    BorderBrush = sel ? _palette.Accent : _palette.BorderSoft,
                    BorderThickness = new Thickness(sel ? 2 : 1),
                    Cursor = Cursors.Hand
                };
                StackPanel ps = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                ps.Children.Add(CompanionWindow.BuildMiniPreview(pk, _palette, 44));
                ps.Children.Add(new TextBlock
                {
                    Text = pNames[i],
                    FontSize = 10.2,
                    FontWeight = sel ? FontWeights.Bold : FontWeights.Medium,
                    Foreground = sel ? _palette.Accent : _palette.Ink,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 2, 0, 0)
                });
                pb.Child = ps;
                pb.MouseEnter += delegate { if (!sel) pb.BorderBrush = _palette.Accent; };
                pb.MouseLeave += delegate { if (!sel) pb.BorderBrush = _palette.BorderSoft; };
                pb.MouseLeftButtonUp += delegate
                {
                    s.Persona = pk;
                    _app.SaveAndApplyAppearance();
                };
                AttachTactilePress(pb, 0.95, 65, 130);
                pGrid.Children.Add(pb);
            }
            _settingsPanel.Children.Add(pGrid);

            // Theme picker
            _settingsPanel.Children.Add(MakeSectionHeading("THEME"));
            UniformGrid tGrid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 12) };
            string[] tKeys = new[] { "paper", "carbon", "classic98" };
            string[] tNames = new[] { "Paper", "Carbon", "Classic 98" };
            for (int i = 0; i < tKeys.Length; i++)
            {
                string tk = tKeys[i];
                bool sel = (s.Theme == tk);
                ThemePalette previewPal = Themes.Get(tk);
                Border tb = new Border
                {
                    Margin = new Thickness(0, 0, 6, 0),
                    Padding = new Thickness(8, 7, 8, 7),
                    CornerRadius = new CornerRadius(9),
                    Background = previewPal.Bg,
                    BorderBrush = sel ? _palette.Accent : previewPal.BorderSoft,
                    BorderThickness = new Thickness(sel ? 2 : 1),
                    Cursor = Cursors.Hand
                };
                StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                row.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = previewPal.Accent, Margin = new Thickness(0, 0, 6, 0) });
                row.Children.Add(new TextBlock { Text = tNames[i], FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = previewPal.Ink });
                tb.Child = row;
                tb.MouseEnter += delegate { if (!sel) tb.BorderBrush = _palette.Accent; };
                tb.MouseLeave += delegate { if (!sel) tb.BorderBrush = previewPal.BorderSoft; };
                tb.MouseLeftButtonUp += delegate
                {
                    s.Theme = tk;
                    _app.SaveAndApplyAppearance();
                };
                AttachTactilePress(tb, 0.95, 65, 130);
                tGrid.Children.Add(tb);
            }
            _settingsPanel.Children.Add(tGrid);

            // Behavior switches
            _settingsPanel.Children.Add(MakeSectionHeading("BEHAVIOR"));
            _settingsPanel.Children.Add(MakeToggleRow("Always on top across windows", s.AlwaysOnTop, delegate(bool v) { s.AlwaysOnTop = v; _app.SaveAndApplyAppearance(); }));
            _settingsPanel.Children.Add(MakeToggleRow("Auto-hide during fullscreen apps & video", s.AutoHideFullscreen, delegate(bool v) { s.AutoHideFullscreen = v; _app.SaveSettings(); }));
            _settingsPanel.Children.Add(MakeToggleRow("Quiet / Do Not Disturb mode", s.QuietMode, delegate(bool v) { s.QuietMode = v; _app.SaveAndApplyAppearance(); }));
            _settingsPanel.Children.Add(MakeToggleRow("Start AgyDeck with Windows", s.StartWithWindows, delegate(bool v)
            {
                s.StartWithWindows = v;
                Storage.SetStartWithWindows(v);
                _app.SaveSettings();
            }));
            _settingsPanel.Children.Add(MakeToggleRow("Warm persistent ACP daemon on launch", s.AutoStartServer, delegate(bool v) { s.AutoStartServer = v; _app.SaveSettings(); }));

            // Sliders (live zero-rebuild companion transform + debounced disk save)
            _settingsPanel.Children.Add(MakeSectionHeading("APPEARANCE & TIMING"));
            _settingsPanel.Children.Add(MakeSliderRow("Companion scale", s.Scale, 0.75, 1.45, "0.00\"x\"", delegate(double v) { _app.ApplyCompanionLive(v, s.IdleOpacity); }));
            _settingsPanel.Children.Add(MakeSliderRow("Idle opacity", s.IdleOpacity, 0.45, 1.0, "P0", delegate(double v) { _app.ApplyCompanionLive(s.Scale, v); }));
            _settingsPanel.Children.Add(MakeSliderRow("Bubble duration", s.BubbleSeconds, 2, 12, "0\"s\"", delegate(double v)
            {
                int iv = (int)Math.Round(v);
                if (iv != s.BubbleSeconds) { s.BubbleSeconds = iv; _app.SaveSettings(); }
            }));
            _settingsPanel.Children.Add(MakeSliderRow("Max parallel tasks", s.MaxParallel, 1, 6, "0", delegate(double v)
            {
                int iv = (int)Math.Round(v);
                if (iv != s.MaxParallel) { s.MaxParallel = iv; _app.SaveSettings(); }
            }));

            // Notification selectors
            _settingsPanel.Children.Add(MakeSectionHeading("NOTIFICATIONS & HOTKEY"));
            _settingsPanel.Children.Add(MakeChoiceRow("Speech bubble", s.BubbleVerbosity,
                new[] { "off", "whisper", "balanced", "live" },
                new[] { "Off", "Start & Done", "Milestones", "Every Step" },
                delegate(string v) { s.BubbleVerbosity = v; _app.SaveSettings(); }));
            _settingsPanel.Children.Add(MakeChoiceRow("Windows tray toast", s.OsToastMode,
                new[] { "when_closed", "always", "off" },
                new[] { "When closed", "Always", "Off" },
                delegate(string v) { s.OsToastMode = v; _app.SaveSettings(); }));
            _settingsPanel.Children.Add(MakeChoiceRow("Sound cue", s.SoundMode,
                new[] { "chime", "blip", "off" },
                new[] { "Soft chime", "Retro blip", "Silent" },
                delegate(string v)
                {
                    s.SoundMode = v;
                    _app.SaveSettings();
                    if (v != "off") SoundFx.Play(v, false);
                }));
            _settingsPanel.Children.Add(MakeChoiceRow("Global hotkey", s.Hotkey,
                new[] { "Ctrl+Alt+Space", "Alt+Shift+A", "Ctrl+Shift+A", "Off" },
                new[] { "Ctrl+Alt+Space", "Alt+Shift+A", "Ctrl+Shift+A", "Off" },
                delegate(string v) { s.Hotkey = v; _app.SaveSettings(); _app.RegisterGlobalHotkey(); }));

            // Engine Diagnostics
            _settingsPanel.Children.Add(MakeSectionHeading("ANTIGRAVITY ENGINE"));
            Border diagCard = new Border
            {
                Padding = new Thickness(10, 8, 10, 8),
                CornerRadius = new CornerRadius(9),
                Background = _palette.Surface,
                BorderBrush = _palette.BorderSoft,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 10)
            };
            StackPanel ds = new StackPanel();
            _engineDiagText = new TextBlock { Text = "Checking agy CLI\u2026", FontFamily = Themes.MonoFont(), FontSize = 10, Foreground = _palette.InkSoft, TextWrapping = TextWrapping.Wrap };
            _acpStatusText = new TextBlock { Text = "ACP daemon: " + _app.GetAcpStatusSummary(), FontFamily = Themes.MonoFont(), FontSize = 10, Foreground = _palette.Muted, Margin = new Thickness(0, 2, 0, 0) };
            _serverStatusText = new TextBlock { Text = "", FontFamily = Themes.MonoFont(), FontSize = 10, Foreground = _palette.Muted, Margin = new Thickness(0, 2, 0, 6) };
            ds.Children.Add(_engineDiagText);
            ds.Children.Add(_acpStatusText);
            ds.Children.Add(_serverStatusText);
            WrapPanel dbRow = new WrapPanel();
            dbRow.Children.Add(MakeTinyAction("Start Server", _palette.Accent, delegate
            {
                _serverStatusText.Text = "Starting shared server\u2026";
                ThreadPool.QueueUserWorkItem(delegate
                {
                    string res = AgyRunner.StartServer();
                    Dispatcher.BeginInvoke(new Action(delegate { _serverStatusText.Text = res; }));
                });
            }));
            dbRow.Children.Add(MakeTinyAction("Reset Position", _palette.InkSoft, delegate { _app.ResetToBottomRight(); }));
            dbRow.Children.Add(MakeTinyAction("Test Bubble", _palette.InkSoft, delegate { _app.ShowTestBubble(); }));
            dbRow.Children.Add(MakeTinyAction("Data Folder", _palette.InkSoft, delegate
            {
                try { Process.Start("explorer.exe", StoragePaths.GetDataDir()); } catch { }
            }));
            dbRow.Children.Add(MakeTinyAction("Exit AgyDeck", _palette.Err, delegate { _app.ExitApp(); }));
            ds.Children.Add(dbRow);
            diagCard.Child = ds;
            _settingsPanel.Children.Add(diagCard);

            sv.Content = _settingsPanel;
            return sv;
        }

        private void RefreshEngineDiagAsync()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                string path = AgyRunner.ResolveAgyPath() ?? "Not found";
                string ver = AgyRunner.GetVersion();
                string srv = AgyRunner.GetServerStatus();
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_engineDiagText != null)
                        _engineDiagText.Text = "agy.exe: " + ver + "  (" + System.IO.Path.GetFileName(path) + ")";
                    if (_acpStatusText != null)
                        _acpStatusText.Text = "ACP daemon: " + _app.GetAcpStatusSummary();
                    if (_serverStatusText != null)
                        _serverStatusText.Text = "Shared server: " + srv;
                }));
            });
        }

        // =========================================================================
        //  UI BUILDER HELPERS
        // =========================================================================
        private TextBlock MakeSectionHeading(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontFamily = Themes.MonoFont(),
                FontSize = 9.3,
                FontWeight = FontWeights.Bold,
                Foreground = _palette.Muted,
                Margin = new Thickness(2, 6, 0, 5)
            };
        }

        private static void AttachTactilePress(Border b, double pressedScale, int downMs, int upMs)
        {
            b.RenderTransformOrigin = new Point(0.5, 0.5);
            ScaleTransform st = new ScaleTransform(1.0, 1.0);
            b.RenderTransform = st;
            Action<double, int> anim = delegate(double to, int ms)
            {
                if (SystemParameters.ClientAreaAnimation)
                {
                    CubicEase ce = new CubicEase { EasingMode = EasingMode.EaseOut };
                    st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ce });
                    st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ce });
                }
                else
                {
                    st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    st.ScaleX = 1.0;
                    st.ScaleY = 1.0;
                }
            };
            b.MouseLeftButtonDown += delegate { anim(pressedScale, downMs); };
            b.MouseLeftButtonUp += delegate { anim(1.0, upMs); };
            b.MouseLeave += delegate { anim(1.0, upMs); };
            b.LostMouseCapture += delegate { anim(1.0, Math.Max(90, upMs - 20)); };
        }

        private Border MakeToggleRow(string label, bool initial, Action<bool> onChanged)
        {
            bool state = initial;
            Border row = new Border
            {
                Padding = new Thickness(0, 4, 0, 4),
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent
            };
            DockPanel dp = new DockPanel();
            Border pill = new Border
            {
                Width = 34, Height = 18, CornerRadius = new CornerRadius(9),
                Background = state ? _palette.Accent : _palette.SurfaceAlt,
                BorderBrush = state ? _palette.Accent : _palette.BorderSoft,
                BorderThickness = new Thickness(1)
            };
            TranslateTransform knobTx = new TranslateTransform(state ? 16.0 : 0.0, 0.0);
            Ellipse knob = new Ellipse
            {
                Width = 12, Height = 12, Fill = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 0, 0),
                RenderTransform = knobTx
            };
            pill.Child = knob;
            DockPanel.SetDock(pill, Dock.Right);
            dp.Children.Add(pill);
            dp.Children.Add(new TextBlock { Text = label, FontSize = 11.4, Foreground = _palette.InkSoft, VerticalAlignment = VerticalAlignment.Center });
            row.Child = dp;
            row.MouseEnter += delegate { if (!state) pill.BorderBrush = _palette.Accent; };
            row.MouseLeave += delegate { pill.BorderBrush = state ? _palette.Accent : _palette.BorderSoft; };
            row.MouseLeftButtonUp += delegate
            {
                state = !state;
                pill.Background = state ? _palette.Accent : _palette.SurfaceAlt;
                pill.BorderBrush = state ? _palette.Accent : _palette.BorderSoft;
                double targetX = state ? 16.0 : 0.0;
                if (SystemParameters.ClientAreaAnimation)
                {
                    CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    knobTx.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
                }
                else
                {
                    knobTx.BeginAnimation(TranslateTransform.XProperty, null);
                    knobTx.X = targetX;
                }
                if (onChanged != null) onChanged(state);
            };
            return row;
        }

        private StackPanel MakeSliderRow(string label, double val, double min, double max, string fmt, Action<double> onChanged)
        {
            StackPanel sp = new StackPanel { Margin = new Thickness(0, 2, 0, 5) };
            DockPanel hdr = new DockPanel();
            TextBlock valLbl = new TextBlock
            {
                Text = val.ToString(fmt, CultureInfo.InvariantCulture),
                FontFamily = Themes.MonoFont(), FontSize = 10, Foreground = _palette.Muted
            };
            DockPanel.SetDock(valLbl, Dock.Right);
            hdr.Children.Add(valLbl);
            hdr.Children.Add(new TextBlock { Text = label, FontSize = 11.2, Foreground = _palette.InkSoft });
            sp.Children.Add(hdr);

            Slider sl = new Slider { Minimum = min, Maximum = max, Value = val, Margin = new Thickness(0, 1, 0, 0) };
            sl.ValueChanged += delegate(object s, RoutedPropertyChangedEventArgs<double> e)
            {
                valLbl.Text = e.NewValue.ToString(fmt, CultureInfo.InvariantCulture);
                if (onChanged != null) onChanged(e.NewValue);
            };
            sp.Children.Add(sl);
            return sp;
        }

        private DockPanel MakeChoiceRow(string label, string current, string[] vals, string[] labels, Action<string> onChanged)
        {
            DockPanel dp = new DockPanel { Margin = new Thickness(0, 3, 0, 4) };
            ComboBox cb = new ComboBox { Width = 148, Height = 26 };
            DockPanel.SetDock(cb, Dock.Right);
            for (int i = 0; i < vals.Length; i++)
            {
                ComboBoxItem ci = new ComboBoxItem { Content = labels[i], Tag = vals[i] };
                cb.Items.Add(ci);
                if (vals[i] == current) cb.SelectedItem = ci;
            }
            if (cb.SelectedItem == null) cb.SelectedIndex = 0;
            SmoothScroll.AttachComboBox(cb);
            cb.SelectionChanged += delegate
            {
                ComboBoxItem ci = cb.SelectedItem as ComboBoxItem;
                if (ci != null && ci.Tag != null && onChanged != null) onChanged(ci.Tag.ToString());
            };
            dp.Children.Add(cb);
            dp.Children.Add(new TextBlock { Text = label, FontSize = 11.2, Foreground = _palette.InkSoft, VerticalAlignment = VerticalAlignment.Center });
            return dp;
        }

        private Border MakePrimaryButton(string text, Action onClick)
        {
            Border b = new Border
            {
                CornerRadius = new CornerRadius(7),
                Background = _palette.Accent,
                Padding = new Thickness(12, 5, 12, 5),
                Cursor = Cursors.Hand
            };
            b.Child = new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = _palette.AccentText, VerticalAlignment = VerticalAlignment.Center };
            b.MouseEnter += delegate { b.Opacity = 0.90; };
            b.MouseLeave += delegate { b.Opacity = 1.0; };
            b.MouseLeftButtonUp += delegate { if (onClick != null) onClick(); };
            AttachTactilePress(b, 0.94, 65, 130);
            return b;
        }

        private Border MakeSecondaryButton(string text, Action onClick)
        {
            Border b = new Border
            {
                CornerRadius = new CornerRadius(7),
                Background = _palette.SurfaceAlt,
                BorderBrush = _palette.BorderSoft,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 4, 10, 4),
                Cursor = Cursors.Hand
            };
            b.Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.Medium, Foreground = _palette.Ink, VerticalAlignment = VerticalAlignment.Center };
            b.MouseEnter += delegate { b.BorderBrush = _palette.Accent; };
            b.MouseLeave += delegate { b.BorderBrush = _palette.BorderSoft; };
            b.MouseLeftButtonUp += delegate { if (onClick != null) onClick(); };
            AttachTactilePress(b, 0.95, 65, 130);
            return b;
        }

        private Border MakeChipSvgButton(string pathData, string tooltip, Action onClick)
        {
            return MakeChipSvgButton(pathData, tooltip, onClick, false);
        }

        private Border MakeChipSvgButton(string pathData, string tooltip, Action onClick, bool ghost)
        {
            Border b = new Border
            {
                Width = 28, Height = 28,
                CornerRadius = new CornerRadius(7),
                Background = ghost ? Brushes.Transparent : _palette.InputBg,
                BorderBrush = ghost ? Brushes.Transparent : _palette.BorderSoft,
                BorderThickness = new Thickness(ghost ? 0 : 1),
                Cursor = Cursors.Hand,
                ToolTip = tooltip
            };
            System.Windows.Shapes.Path ico = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(pathData),
                Stroke = ghost ? _palette.Muted : _palette.InkSoft,
                StrokeThickness = 1.4,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = 14,
                Height = 14,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            b.Child = ico;
            b.MouseEnter += delegate
            {
                if (ghost) { b.Background = _palette.SurfaceAlt; ico.Stroke = _palette.Ink; }
                else { b.BorderBrush = _palette.Accent; ico.Stroke = _palette.Accent; }
            };
            b.MouseLeave += delegate
            {
                if (ghost) { b.Background = Brushes.Transparent; ico.Stroke = _palette.Muted; }
                else { b.BorderBrush = _palette.BorderSoft; ico.Stroke = _palette.InkSoft; }
            };
            b.MouseLeftButtonUp += delegate { if (onClick != null) onClick(); };
            AttachTactilePress(b, 0.90, 65, 125);
            return b;
        }

        private Border MakeCopyAction(string label, SolidColorBrush color, Func<string> getText)
        {
            TextBlock tb = new TextBlock { Text = label, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = color };
            Border b = new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = _palette.SurfaceAlt,
                Padding = new Thickness(7, 2.5, 7, 2.5),
                Margin = new Thickness(0, 2, 5, 2),
                Cursor = Cursors.Hand,
                Child = tb
            };
            DispatcherTimer resetTimer = null;
            SolidColorBrush okColor = _palette.Ok;
            b.MouseEnter += delegate { b.Opacity = 0.80; };
            b.MouseLeave += delegate { b.Opacity = 1.0; };
            b.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                try
                {
                    string txt = getText != null ? getText() : "";
                    if (!string.IsNullOrEmpty(txt))
                    {
                        Clipboard.SetText(txt);
                        tb.Text = "Copied \u2713";
                        tb.Foreground = okColor;
                        if (resetTimer == null)
                        {
                            resetTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
                            resetTimer.Tick += delegate
                            {
                                resetTimer.Stop();
                                tb.Text = label;
                                tb.Foreground = color;
                            };
                        }
                        resetTimer.Stop();
                        resetTimer.Start();
                    }
                }
                catch { }
                e.Handled = true;
            };
            AttachTactilePress(b, 0.94, 65, 125);
            return b;
        }

        private Border MakeTinyAction(string text, SolidColorBrush color, Action onClick)
        {
            Border b = new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = _palette.SurfaceAlt,
                Padding = new Thickness(7, 2.5, 7, 2.5),
                Margin = new Thickness(0, 2, 5, 2),
                Cursor = Cursors.Hand
            };
            b.Child = new TextBlock { Text = text, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = color };
            b.MouseEnter += delegate { b.Opacity = 0.80; };
            b.MouseLeave += delegate { b.Opacity = 1.0; };
            b.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                if (onClick != null) onClick();
                e.Handled = true;
            };
            AttachTactilePress(b, 0.94, 65, 125);
            return b;
        }

        private static string ShortFolderName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "No folder";
            string trimmed = path.TrimEnd('\\', '/');
            string leaf = System.IO.Path.GetFileName(trimmed);
            return string.IsNullOrEmpty(leaf) ? trimmed : leaf;
        }

        private static string ShortModelName(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            if (id.StartsWith("gemini-4-", StringComparison.OrdinalIgnoreCase)) id = id.Substring(9);
            else if (id.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase)) id = id.Substring(7);
            return id;
        }
    }
}
