using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AgyDeck
{
    public enum CompanionMood
    {
        Idle,
        Working,
        Done,
        Error,
        Quiet
    }

    public class CompanionWindow : Window
    {
        private readonly Canvas _stage;
        private readonly Grid _root;
        private readonly Border _dropHalo;
        private readonly Border _badge;
        private readonly TextBlock _badgeText;
        private readonly TextBlock _zzzText;
        private readonly ScaleTransform _scaleTransform;
        private readonly DispatcherTimer _idleTimer;
        private bool _renderingHooked = false;
        private TimeSpan _lastRenderingStamp = TimeSpan.MinValue;

        private ThemePalette _palette;
        private string _persona = "clip98";
        private CompanionMood _mood = CompanionMood.Idle;
        private int _badgeCount = 0;
        private double _userScale = 1.0;
        private double _idleOpacity = 0.88;
        private bool _isHovered = false;
        private bool _isDragging = false;
        private bool _dragMoved = false;
        private bool _isDragOverFile = false;
        private Point _dragStartScreen;
        private Point _winStartPos;

        // Animation state
        private double _phase = 0;
        private double _spinAngle = 0;
        private double _bounceTimer = 0;
        private double _nextBlinkIn = 4.2;
        private double _pupilX = 0;
        private double _pupilY = 0;
        private double _lastTickSec = 0;

        // Dynamic visual parts
        private Canvas _avatarHost;
        private TranslateTransform _bodyBob;
        private RotateTransform _bodyTilt;
        private RotateTransform _orbitRot;
        private TranslateTransform _leftPupilTx;
        private TranslateTransform _rightPupilTx;
        private ScaleTransform _leftEyeBlink;
        private ScaleTransform _rightEyeBlink;
        private RotateTransform _leftBrowRot;
        private RotateTransform _rightBrowRot;
        private Path _progressArc;
        private UIElement _sparkEl;
        private ScaleTransform _sparkScale;
        private UIElement _mouthEl;
        private Ellipse _antennaLed;
        private FrameworkElement _ringBackdrop;

        // Smart idle tracking (avoids unnecessary DWM/GPU redraws when untouched!)
        private int _lastCursorX = int.MinValue;
        private int _lastCursorY = int.MinValue;
        private double _targetPupilX = 0;
        private double _targetPupilY = 0;
        private bool _inBlink = false;
        private double _blinkElapsed = 0;
        private double _idleElapsed = 0;
        private double _lastZzzOpacity = -1;

        public event Action Clicked;
        public event Action DoubleClicked;
        public event Action<Point> Moved;
        public event Action<string[]> FilesDropped;
        public event Action ContextMenuRequested;

        private DateTime _lastClickAt = DateTime.MinValue;

        public CompanionWindow(ThemePalette palette, string persona, double scale, double idleOpacity)
        {
            _palette = palette;
            _persona = persona ?? "clip98";
            _userScale = scale;
            _idleOpacity = idleOpacity;

            Title = "AgyDeck Companion";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            AllowDrop = true;
            Width = 112 * _userScale;
            Height = 112 * _userScale;
            Opacity = _idleOpacity;

            _root = new Grid
            {
                Width = 112,
                Height = 112,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand
            };
            _scaleTransform = new ScaleTransform(_userScale, _userScale);
            _root.LayoutTransform = _scaleTransform;

            // File-drop highlight ring
            _dropHalo = new Border
            {
                Width = 96,
                Height = 96,
                CornerRadius = new CornerRadius(48),
                BorderThickness = new Thickness(2.5),
                BorderBrush = _palette.Accent,
                Background = ThemePalette.MakeAlpha(_palette.AccentColor, 30),
                Visibility = Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _root.Children.Add(_dropHalo);

            // Stage for avatar
            _stage = new Canvas
            {
                Width = 112,
                Height = 112,
                Background = Brushes.Transparent
            };
            _root.Children.Add(_stage);

            // Progress spinning arc (visible while working)
            _progressArc = new Path
            {
                Stroke = _palette.Running,
                StrokeThickness = 3.0,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Visibility = Visibility.Collapsed,
                Data = Geometry.Parse("M 56,11 A 45,45 0 0 1 97,38")
            };
            _orbitRot = new RotateTransform(0, 56, 56);
            _progressArc.RenderTransform = _orbitRot;
            _stage.Children.Add(_progressArc);

            // Soft radial ambient ground shadow (zero pixel-shader overhead!)
            Ellipse softShadow = new Ellipse
            {
                Width = 90,
                Height = 90,
                Fill = new RadialGradientBrush(
                    Color.FromArgb(88, 12, 10, 8),
                    Color.FromArgb(0, 12, 10, 8))
            };
            Canvas.SetLeft(softShadow, 11);
            Canvas.SetTop(softShadow, 16);
            _stage.Children.Add(softShadow);

            _avatarHost = new Canvas
            {
                Width = 112,
                Height = 112
            };
            _bodyBob = new TranslateTransform(0, 0);
            _bodyTilt = new RotateTransform(0, 56, 62);
            TransformGroup tg = new TransformGroup();
            tg.Children.Add(_bodyTilt);
            tg.Children.Add(_bodyBob);
            _avatarHost.RenderTransform = tg;
            _stage.Children.Add(_avatarHost);

            // Sleepy 'z' badge for Quiet/DND mode
            _zzzText = new TextBlock
            {
                Text = "z",
                FontFamily = Themes.DisplayFont(),
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = _palette.Muted,
                Visibility = Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 10, 16, 0)
            };
            _root.Children.Add(_zzzText);

            // Status / count badge pill (crisp flat border, zero pixel-shader DropShadowEffect overhead)
            _badge = new Border
            {
                MinWidth = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(5, 0, 5, 0),
                Background = _palette.Accent,
                BorderBrush = _palette.Surface,
                BorderThickness = new Thickness(2),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 11, 10, 0),
                Visibility = Visibility.Collapsed
            };
            _badgeText = new TextBlock
            {
                Text = "",
                Foreground = Brushes.White,
                FontFamily = Themes.UiFont(),
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _badge.Child = _badgeText;
            _root.Children.Add(_badge);

            Content = _root;
            RebuildAvatar();
            WireEvents();

            _idleTimer = new DispatcherTimer(DispatcherPriority.Background);
            // Low-frequency idle poll (blink scheduling + cursor dead-zone check); the high-Hz render loop
            // only attaches while hovered/working/bouncing/blinking or while pupils are catching up.
            _idleTimer.Interval = TimeSpan.FromMilliseconds(250);
            _idleTimer.Tick += OnIdlePollTick;

            IsVisibleChanged += delegate
            {
                if (IsVisible)
                {
                    _lastTickSec = RenderPerf.NowSeconds();
                    SyncAnimationDriver();
                }
                else
                {
                    DetachRenderLoop();
                    _idleTimer.Stop();
                }
            };
        }

        private bool NeedsHighHzFrame()
        {
            if (_isHovered || _mood == CompanionMood.Working || _bounceTimer > 0 || _inBlink)
                return true;
            if (_leftPupilTx != null && _rightPupilTx != null)
            {
                if (Math.Abs(_targetPupilX - _pupilX) > 0.02 || Math.Abs(_targetPupilY - _pupilY) > 0.02)
                    return true;
            }
            return false;
        }

        private void AttachRenderLoop()
        {
            _idleTimer.Stop();
            if (!_renderingHooked && IsVisible)
            {
                _renderingHooked = true;
                _lastTickSec = RenderPerf.NowSeconds();
                _lastRenderingStamp = TimeSpan.MinValue;
                CompositionTarget.Rendering += OnRenderFrame;
            }
        }

        private void DetachRenderLoop()
        {
            if (_renderingHooked)
            {
                _renderingHooked = false;
                CompositionTarget.Rendering -= OnRenderFrame;
            }
        }

        private void SyncAnimationDriver()
        {
            if (!IsVisible)
            {
                DetachRenderLoop();
                _idleTimer.Stop();
                return;
            }

            if (NeedsHighHzFrame())
            {
                AttachRenderLoop();
            }
            else
            {
                DetachRenderLoop();
                if (_mood == CompanionMood.Quiet || (_leftEyeBlink == null && _leftPupilTx == null))
                {
                    _idleTimer.Stop();
                }
                else if (!_idleTimer.IsEnabled)
                {
                    _lastTickSec = RenderPerf.NowSeconds();
                    _idleTimer.Start();
                }
            }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            NativeWin.ApplyToolNoActivate(hwnd);
            _lastTickSec = RenderPerf.NowSeconds();
            SyncAnimationDriver();
        }

        public void ApplyLiveTransform(double scale, double idleOpacity)
        {
            _userScale = scale;
            _idleOpacity = idleOpacity;
            _scaleTransform.ScaleX = _userScale;
            _scaleTransform.ScaleY = _userScale;
            Width = 112 * _userScale;
            Height = 112 * _userScale;
            Opacity = _isHovered || _isDragOverFile || _mood == CompanionMood.Working ? Math.Max(0.95, _idleOpacity) : _idleOpacity;
        }

        public void ApplyVisuals(ThemePalette palette, string persona, double scale, double idleOpacity, bool alwaysOnTop)
        {
            bool rebuild = (_persona != persona) || (_palette == null) || (_palette.Key != palette.Key);
            _palette = palette;
            _persona = persona ?? "clip98";
            _userScale = scale;
            _idleOpacity = idleOpacity;
            Topmost = alwaysOnTop;

            _scaleTransform.ScaleX = _userScale;
            _scaleTransform.ScaleY = _userScale;
            Width = 112 * _userScale;
            Height = 112 * _userScale;
            Opacity = _isHovered || _isDragOverFile || _mood == CompanionMood.Working ? Math.Max(0.95, _idleOpacity) : _idleOpacity;

            _dropHalo.BorderBrush = _palette.Accent;
            _dropHalo.Background = ThemePalette.MakeAlpha(_palette.AccentColor, 35);
            _badge.BorderBrush = _palette.Surface;
            _zzzText.Foreground = _palette.Muted;

            if (rebuild) RebuildAvatar();
            UpdateMoodVisuals();
        }

        public void SetMood(CompanionMood mood, int count, bool celebrateBounce)
        {
            CompanionMood prev = _mood;
            _mood = mood;
            _badgeCount = count;
            if (celebrateBounce || (mood == CompanionMood.Done && prev != CompanionMood.Done))
                _bounceTimer = 1.1;
            UpdateMoodVisuals();
        }

        public void TriggerHop()
        {
            // Subtle trigger hop on demand
            _bounceTimer = 0.75;
            SyncAnimationDriver();
        }

        public void SetTooltipText(string text)
        {
            _root.ToolTip = text;
        }

        private void UpdateMoodVisuals()
        {
            _progressArc.Visibility = _mood == CompanionMood.Working ? Visibility.Visible : Visibility.Collapsed;
            _progressArc.Stroke = _palette.Running;
            _zzzText.Visibility = _mood == CompanionMood.Quiet ? Visibility.Visible : Visibility.Collapsed;

            if (_mood == CompanionMood.Working)
            {
                _badge.Visibility = Visibility.Visible;
                _badge.Background = _palette.Running;
                _badgeText.Text = _badgeCount > 0 ? _badgeCount.ToString() : "...";
                if (_leftBrowRot != null) _leftBrowRot.Angle = 8;
                if (_rightBrowRot != null) _rightBrowRot.Angle = -8;
                if (_antennaLed != null) _antennaLed.Fill = _palette.Running;
                if (_ringBackdrop != null) _ringBackdrop.Opacity = 0.96;
            }
            else if (_mood == CompanionMood.Done && _badgeCount > 0)
            {
                _badge.Visibility = Visibility.Visible;
                _badge.Background = _palette.Ok;
                _badgeText.Text = _badgeCount.ToString();
                if (_leftBrowRot != null) _leftBrowRot.Angle = -10;
                if (_rightBrowRot != null) _rightBrowRot.Angle = 10;
                if (_antennaLed != null) _antennaLed.Fill = _palette.Ok;
                if (_ringBackdrop != null) _ringBackdrop.Opacity = 0.96;
            }
            else if (_mood == CompanionMood.Error)
            {
                _badge.Visibility = Visibility.Visible;
                _badge.Background = _palette.Err;
                _badgeText.Text = "!";
                if (_leftBrowRot != null) _leftBrowRot.Angle = 14;
                if (_rightBrowRot != null) _rightBrowRot.Angle = -14;
                if (_antennaLed != null) _antennaLed.Fill = _palette.Err;
                if (_ringBackdrop != null) _ringBackdrop.Opacity = 0.96;
            }
            else if (_mood == CompanionMood.Quiet)
            {
                _badge.Visibility = Visibility.Collapsed;
                if (_leftBrowRot != null) _leftBrowRot.Angle = -4;
                if (_rightBrowRot != null) _rightBrowRot.Angle = 4;
                if (_antennaLed != null) _antennaLed.Fill = _palette.Muted;
                if (_ringBackdrop != null) _ringBackdrop.Opacity = 0.72;
            }
            else
            {
                _badge.Visibility = Visibility.Collapsed;
                if (_leftBrowRot != null) _leftBrowRot.Angle = 0;
                if (_rightBrowRot != null) _rightBrowRot.Angle = 0;
                if (_antennaLed != null) _antennaLed.Fill = _palette.Accent;
                if (_ringBackdrop != null) _ringBackdrop.Opacity = 0.92;
            }

            if (!_isHovered && !_isDragOverFile && _mood == CompanionMood.Idle)
                Opacity = _idleOpacity;
            else
                Opacity = Math.Max(0.95, _idleOpacity);

            // Reset resting transforms cleanly when calm
            if (_mood == CompanionMood.Idle || _mood == CompanionMood.Quiet)
            {
                if (_bodyBob.Y != 0) _bodyBob.Y = 0;
                if (_bodyTilt.Angle != 0) _bodyTilt.Angle = 0;
                if (_sparkScale != null && (_sparkScale.ScaleX != 1.0 || _sparkScale.ScaleY != 1.0))
                {
                    _sparkScale.ScaleX = 1.0;
                    _sparkScale.ScaleY = 1.0;
                }
            }
            if (_mood == CompanionMood.Quiet && _lastZzzOpacity != 0.65)
            {
                _zzzText.Opacity = 0.65;
                _lastZzzOpacity = 0.65;
            }
            SyncAnimationDriver();
        }

        private void RebuildAvatar()
        {
            _avatarHost.Children.Clear();
            _leftPupilTx = null;
            _rightPupilTx = null;
            _leftEyeBlink = null;
            _rightEyeBlink = null;
            _leftBrowRot = null;
            _rightBrowRot = null;
            _sparkEl = null;
            _sparkScale = null;
            _mouthEl = null;
            _antennaLed = null;
            _ringBackdrop = null;

            // Soft circular desk medallion backing so the mascot reads crisply over ANY wallpaper/window
            Border med = new Border
            {
                Width = 82,
                Height = 82,
                CornerRadius = new CornerRadius(41),
                Background = ThemePalette.MakeAlpha(_palette.SurfaceColor, (byte)(_palette.IsDark ? 236 : 244)),
                BorderBrush = ThemePalette.MakeAlpha(_palette.BorderColor, (byte)(_palette.IsDark ? 190 : 210)),
                BorderThickness = new Thickness(_palette.Key == "classic98" ? 2.0 : 1.5)
            };
            Canvas.SetLeft(med, 15);
            Canvas.SetTop(med, 15);
            _ringBackdrop = med;
            _avatarHost.Children.Add(med);

            if (_persona == "spark") BuildSparkAvatar();
            else if (_persona == "bytebot") BuildByteBotAvatar();
            else if (_persona == "orb") BuildOrbAvatar();
            else BuildClip98Avatar();
        }

        private void BuildClip98Avatar()
        {
            // Subtle warm inner paper highlight
            Ellipse halo = new Ellipse
            {
                Width = 68,
                Height = 68,
                Fill = ThemePalette.MakeAlpha(_palette.AccentColor, 16)
            };
            Canvas.SetLeft(halo, 22);
            Canvas.SetTop(halo, 22);
            _avatarHost.Children.Add(halo);

            // Stylized bent-wire paperclip silhouette (nostalgic 90s soul!)
            Canvas clipGroup = new Canvas { Width = 112, Height = 112 };
            clipGroup.RenderTransform = new RotateTransform(-11, 56, 56);

            string wireGeom = "M 42,46 L 42,72 A 13,13 0 0 0 68,72 L 68,36 A 11.5,11.5 0 0 0 45,36 L 45,65 A 7.5,7.5 0 0 0 60,65 L 60,44";
            Path wireShade = new Path
            {
                Data = Geometry.Parse(wireGeom),
                Stroke = _palette.ClipWireShade,
                StrokeThickness = 7.4,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            Canvas.SetLeft(wireShade, 1.2);
            Canvas.SetTop(wireShade, 1.8);
            clipGroup.Children.Add(wireShade);

            Path wireMain = new Path
            {
                Data = Geometry.Parse(wireGeom),
                Stroke = _palette.ClipWire,
                StrokeThickness = 4.9,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            clipGroup.Children.Add(wireMain);

            Path wireGleam = new Path
            {
                Data = Geometry.Parse("M 42,47 L 42,72 M 70,37 L 70,68"),
                Stroke = ThemePalette.MakeAlpha(Colors.White, 150),
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            Canvas.SetLeft(wireGleam, -1.0);
            clipGroup.Children.Add(wireGleam);
            _avatarHost.Children.Add(clipGroup);

            // Expressive raised eyebrows
            AddEyebrows(41, 37, 61, 36);
            // Expressive eyes that track your mouse cursor!
            AddEyes(40, 42, 60, 41, 14, 16);

            // Tiny corner Antigravity 4-point spark (reused ScaleTransform = zero GC!)
            Path spark = MakeSparkShape(10.5, 3.2, _palette.Accent);
            _sparkScale = new ScaleTransform(1.0, 1.0);
            spark.RenderTransform = _sparkScale;
            Canvas.SetLeft(spark, 77);
            Canvas.SetTop(spark, 29);
            _sparkEl = spark;
            _avatarHost.Children.Add(spark);
        }

        private void BuildSparkAvatar()
        {
            Path body = MakeSparkShape(29, 10.5, _palette.Accent);
            body.Stroke = _palette.Border;
            body.StrokeThickness = 1.6;
            Canvas.SetLeft(body, 56);
            Canvas.SetTop(body, 56);
            _avatarHost.Children.Add(body);

            // Origami facet line
            Path shine = MakeSparkShape(18, 6.2, ThemePalette.MakeAlpha(Colors.White, 55));
            Canvas.SetLeft(shine, 56);
            Canvas.SetTop(shine, 54);
            _avatarHost.Children.Add(shine);

            AddEyebrows(44, 44, 62, 44);
            AddEyes(43, 49, 60, 49, 11, 12);

            _sparkEl = body;
        }

        private void BuildByteBotAvatar()
        {
            // Antenna
            Line stem = new Line
            {
                X1 = 56, Y1 = 27, X2 = 56, Y2 = 36,
                Stroke = _palette.Border, StrokeThickness = 2.2
            };
            _avatarHost.Children.Add(stem);

            _antennaLed = new Ellipse
            {
                Width = 8, Height = 8,
                Fill = _palette.Accent,
                Stroke = _palette.Border,
                StrokeThickness = 1.2
            };
            Canvas.SetLeft(_antennaLed, 52);
            Canvas.SetTop(_antennaLed, 21);
            _avatarHost.Children.Add(_antennaLed);

            // Retro monitor shell
            Border shell = new Border
            {
                Width = 52, Height = 42,
                CornerRadius = new CornerRadius(10),
                Background = _palette.SurfaceAlt,
                BorderBrush = _palette.Border,
                BorderThickness = new Thickness(1.8)
            };
            Canvas.SetLeft(shell, 30);
            Canvas.SetTop(shell, 35);
            _avatarHost.Children.Add(shell);

            // Screen bezel
            Border screen = new Border
            {
                Width = 40, Height = 26,
                CornerRadius = new CornerRadius(6),
                Background = ThemePalette.Make(ThemePalette.Parse("#151A1E")),
                BorderBrush = _palette.Border,
                BorderThickness = new Thickness(1)
            };
            Canvas.SetLeft(screen, 36);
            Canvas.SetTop(screen, 41);
            _avatarHost.Children.Add(screen);

            // Glowing phosphor eyes
            Ellipse le = new Ellipse { Width = 7, Height = 9, Fill = _palette.Ok };
            _leftEyeBlink = new ScaleTransform(1, 1, 3.5, 4.5);
            le.RenderTransform = _leftEyeBlink;
            _leftPupilTx = new TranslateTransform(0, 0);
            Canvas.SetLeft(le, 44);
            Canvas.SetTop(le, 48);
            TransformGroup lg = new TransformGroup();
            lg.Children.Add(_leftEyeBlink);
            lg.Children.Add(_leftPupilTx);
            le.RenderTransform = lg;
            _avatarHost.Children.Add(le);

            Ellipse re = new Ellipse { Width = 7, Height = 9, Fill = _palette.Ok };
            _rightEyeBlink = new ScaleTransform(1, 1, 3.5, 4.5);
            _rightPupilTx = new TranslateTransform(0, 0);
            TransformGroup rg = new TransformGroup();
            rg.Children.Add(_rightEyeBlink);
            rg.Children.Add(_rightPupilTx);
            re.RenderTransform = rg;
            Canvas.SetLeft(re, 61);
            Canvas.SetTop(re, 48);
            _avatarHost.Children.Add(re);

            // Tiny smile line
            Path smile = new Path
            {
                Data = Geometry.Parse("M 51,60 Q 56,64 61,60"),
                Stroke = _palette.Ok,
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            _mouthEl = smile;
            _avatarHost.Children.Add(smile);
        }

        private void BuildOrbAvatar()
        {
            Ellipse outer = new Ellipse
            {
                Width = 54, Height = 54,
                Fill = new RadialGradientBrush(
                    Color.FromArgb(255, _palette.AccentColor.R, _palette.AccentColor.G, _palette.AccentColor.B),
                    Color.FromArgb(180, (byte)(_palette.AccentColor.R / 2), (byte)(_palette.AccentColor.G / 2), (byte)(_palette.AccentColor.B / 2))),
                Stroke = ThemePalette.MakeAlpha(Colors.White, 120),
                StrokeThickness = 1.5
            };
            Canvas.SetLeft(outer, 29);
            Canvas.SetTop(outer, 29);
            _avatarHost.Children.Add(outer);

            Ellipse spec = new Ellipse
            {
                Width = 18, Height = 11,
                Fill = ThemePalette.MakeAlpha(Colors.White, 120)
            };
            Canvas.SetLeft(spec, 39);
            Canvas.SetTop(spec, 36);
            spec.RenderTransform = new RotateTransform(-26, 9, 5.5);
            _avatarHost.Children.Add(spec);

            Path coreSpark = MakeSparkShape(11, 3.2, Brushes.White);
            _sparkScale = new ScaleTransform(1.0, 1.0);
            coreSpark.RenderTransform = _sparkScale;
            Canvas.SetLeft(coreSpark, 56);
            Canvas.SetTop(coreSpark, 56);
            _sparkEl = coreSpark;
            _avatarHost.Children.Add(coreSpark);
        }

        private void AddEyebrows(double lx, double ly, double rx, double ry)
        {
            Path lb = new Path
            {
                Data = Geometry.Parse("M 0,2 Q 6,-2 12,2"),
                Stroke = _palette.Ink,
                StrokeThickness = 2.0,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            _leftBrowRot = new RotateTransform(0, 6, 1);
            lb.RenderTransform = _leftBrowRot;
            Canvas.SetLeft(lb, lx);
            Canvas.SetTop(lb, ly);
            _avatarHost.Children.Add(lb);

            Path rb = new Path
            {
                Data = Geometry.Parse("M 0,2 Q 6,-2 12,2"),
                Stroke = _palette.Ink,
                StrokeThickness = 2.0,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            _rightBrowRot = new RotateTransform(0, 6, 1);
            rb.RenderTransform = _rightBrowRot;
            Canvas.SetLeft(rb, rx);
            Canvas.SetTop(rb, ry);
            _avatarHost.Children.Add(rb);
        }

        private void AddEyes(double lx, double ly, double rx, double ry, double ew, double eh)
        {
            _leftPupilTx = new TranslateTransform(0, 0);
            _rightPupilTx = new TranslateTransform(0, 0);
            _leftEyeBlink = new ScaleTransform(1, 1, ew / 2.0, eh / 2.0);
            _rightEyeBlink = new ScaleTransform(1, 1, ew / 2.0, eh / 2.0);

            _avatarHost.Children.Add(MakeSingleEye(lx, ly, ew, eh, _leftEyeBlink, _leftPupilTx));
            _avatarHost.Children.Add(MakeSingleEye(rx, ry, ew, eh, _rightEyeBlink, _rightPupilTx));
        }

        private Grid MakeSingleEye(double x, double y, double w, double h, ScaleTransform blink, TranslateTransform pupilTx)
        {
            Grid g = new Grid { Width = w, Height = h, RenderTransform = blink };
            Ellipse sclera = new Ellipse
            {
                Width = w, Height = h,
                Fill = Brushes.White,
                Stroke = _palette.Ink,
                StrokeThickness = 1.6
            };
            g.Children.Add(sclera);

            double ps = Math.Max(5.5, w * 0.48);
            Ellipse pupil = new Ellipse
            {
                Width = ps, Height = ps + 1.0,
                Fill = ThemePalette.Make(ThemePalette.Parse("#151412")),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = pupilTx
            };
            g.Children.Add(pupil);

            Ellipse glint = new Ellipse
            {
                Width = 2.6, Height = 2.6,
                Fill = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2.2, -2.5, 0, 0),
                RenderTransform = pupilTx
            };
            g.Children.Add(glint);

            Canvas.SetLeft(g, x);
            Canvas.SetTop(g, y);
            return g;
        }

        private static Path MakeSparkShape(double r, double ri, Brush fill)
        {
            string d = string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                "M 0,{0:0.##} L {1:0.##},{2:0.##} L {3:0.##},0 L {1:0.##},{1:0.##} L 0,{3:0.##} L {2:0.##},{1:0.##} L {0:0.##},0 L {2:0.##},{2:0.##} Z",
                -r, ri, -ri, r);
            return new Path { Data = Geometry.Parse(d), Fill = fill };
        }

        public static FrameworkElement BuildMiniPreview(string persona, ThemePalette palette, double size)
        {
            Canvas c = new Canvas { Width = 112, Height = 112 };
            Border med = new Border
            {
                Width = 82, Height = 82, CornerRadius = new CornerRadius(41),
                Background = palette.Surface,
                BorderBrush = palette.BorderSoft,
                BorderThickness = new Thickness(1.6)
            };
            Canvas.SetLeft(med, 15);
            Canvas.SetTop(med, 15);
            c.Children.Add(med);

            if (persona == "spark")
            {
                Path body = MakeSparkShape(28, 10, palette.Accent);
                body.Stroke = palette.Border; body.StrokeThickness = 1.6;
                Canvas.SetLeft(body, 56); Canvas.SetTop(body, 56);
                c.Children.Add(body);
                c.Children.Add(MakeStaticEye(43, 49, 10, 11, palette));
                c.Children.Add(MakeStaticEye(59, 49, 10, 11, palette));
            }
            else if (persona == "bytebot")
            {
                Border sh = new Border { Width = 50, Height = 38, CornerRadius = new CornerRadius(9), Background = palette.SurfaceAlt, BorderBrush = palette.Border, BorderThickness = new Thickness(1.6) };
                Canvas.SetLeft(sh, 31); Canvas.SetTop(sh, 37);
                c.Children.Add(sh);
                Border sc = new Border { Width = 38, Height = 24, CornerRadius = new CornerRadius(5), Background = ThemePalette.Make(ThemePalette.Parse("#151A1E")) };
                Canvas.SetLeft(sc, 37); Canvas.SetTop(sc, 44);
                c.Children.Add(sc);
                Ellipse le = new Ellipse { Width = 6, Height = 8, Fill = palette.Ok };
                Canvas.SetLeft(le, 45); Canvas.SetTop(le, 51);
                c.Children.Add(le);
                Ellipse re = new Ellipse { Width = 6, Height = 8, Fill = palette.Ok };
                Canvas.SetLeft(re, 61); Canvas.SetTop(re, 51);
                c.Children.Add(re);
            }
            else if (persona == "orb")
            {
                Ellipse o = new Ellipse { Width = 50, Height = 50, Fill = palette.Accent };
                Canvas.SetLeft(o, 31); Canvas.SetTop(o, 31);
                c.Children.Add(o);
                Path s = MakeSparkShape(11, 3, Brushes.White);
                Canvas.SetLeft(s, 56); Canvas.SetTop(s, 56);
                c.Children.Add(s);
            }
            else
            {
                Path w = new Path
                {
                    Data = Geometry.Parse("M 42,46 L 42,74 A 14,14 0 0 0 70,74 L 70,35 A 12.5,12.5 0 0 0 45,35 L 45,67 A 8,8 0 0 0 61,67 L 61,44"),
                    Stroke = palette.ClipWire, StrokeThickness = 5.4,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
                };
                w.RenderTransform = new RotateTransform(-11, 56, 56);
                c.Children.Add(w);
                c.Children.Add(MakeStaticEye(40, 42, 14, 15, palette));
                c.Children.Add(MakeStaticEye(60, 41, 14, 15, palette));
                Path sp = MakeSparkShape(9.5, 3, palette.Accent);
                Canvas.SetLeft(sp, 77); Canvas.SetTop(sp, 29);
                c.Children.Add(sp);
            }

            Viewbox vb = new Viewbox { Width = size, Height = size, Child = c };
            return vb;
        }

        private static Grid MakeStaticEye(double x, double y, double w, double h, ThemePalette p)
        {
            Grid g = new Grid { Width = w, Height = h };
            g.Children.Add(new Ellipse { Width = w, Height = h, Fill = Brushes.White, Stroke = p.Ink, StrokeThickness = 1.4 });
            g.Children.Add(new Ellipse { Width = w * 0.45, Height = h * 0.45, Fill = p.Ink });
            Canvas.SetLeft(g, x); Canvas.SetTop(g, y);
            return g;
        }

        private void UpdateCursorTarget()
        {
            if (_leftPupilTx == null || _rightPupilTx == null) return;
            NativeWin.POINT pt;
            if (!NativeWin.GetCursorPos(out pt)) return;
            if (Math.Abs(pt.X - _lastCursorX) > 6 || Math.Abs(pt.Y - _lastCursorY) > 6)
            {
                _lastCursorX = pt.X;
                _lastCursorY = pt.Y;
                Point curDip = ScreenDpi.PxToDip(this, pt.X, pt.Y);
                double cx = Left + Width * 0.5;
                double cy = Top + Height * 0.5;
                double dx = curDip.X - cx;
                double dy = curDip.Y - cy;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                double maxMove = 2.6;
                _targetPupilX = dist > 1 ? (dx / dist) * Math.Min(maxMove, dist / 90.0 * maxMove) : 0;
                _targetPupilY = dist > 1 ? (dy / dist) * Math.Min(maxMove, dist / 90.0 * maxMove) : 0;
            }
        }

        private void OnIdlePollTick(object sender, EventArgs e)
        {
            if (!IsVisible) { _idleTimer.Stop(); return; }

            double nowSec = RenderPerf.NowSeconds();
            double dt = Math.Min(0.25, Math.Max(0.001, nowSec - _lastTickSec));
            _lastTickSec = nowSec;

            if (_mood == CompanionMood.Quiet && !_isHovered && _bounceTimer <= 0)
            {
                if (_leftEyeBlink != null && Math.Abs(_leftEyeBlink.ScaleY - 0.28) > 0.01)
                {
                    _leftEyeBlink.ScaleY = 0.28;
                    if (_rightEyeBlink != null) _rightEyeBlink.ScaleY = 0.28;
                }
                SyncAnimationDriver();
                return;
            }

            if (_leftEyeBlink != null && !_inBlink)
            {
                _idleElapsed += dt;
                if (_idleElapsed >= _nextBlinkIn)
                {
                    _inBlink = true;
                    _blinkElapsed = 0;
                }
            }

            UpdateCursorTarget();
            if (NeedsHighHzFrame())
                AttachRenderLoop();
        }

        private void OnRenderFrame(object sender, EventArgs e)
        {
            if (!IsVisible)
            {
                DetachRenderLoop();
                return;
            }

            RenderingEventArgs rea = e as RenderingEventArgs;
            if (rea != null)
            {
                if (rea.RenderingTime == _lastRenderingStamp) return;
                _lastRenderingStamp = rea.RenderingTime;
            }

            double nowSec = RenderPerf.NowSeconds();
            double dt = nowSec - _lastTickSec;
            _lastTickSec = nowSec;
            if (dt <= 0.0001) return;
            if (dt > 0.05) dt = 0.05;

            bool highActivity = _isHovered || _mood == CompanionMood.Working || _bounceTimer > 0;

            if (_mood == CompanionMood.Quiet && !highActivity)
            {
                if (_leftEyeBlink != null && Math.Abs(_leftEyeBlink.ScaleY - 0.28) > 0.01)
                {
                    _leftEyeBlink.ScaleY = 0.28;
                    if (_rightEyeBlink != null) _rightEyeBlink.ScaleY = 0.28;
                }
                SyncAnimationDriver();
                return;
            }

            if (highActivity)
            {
                _phase += dt;
                double speed = _mood == CompanionMood.Working ? 4.4 : 2.1;
                double amp = _mood == CompanionMood.Working ? 3.0 : 1.6;
                double bobY = Math.Sin(_phase * speed) * amp;
                double tilt = _mood == CompanionMood.Working ? Math.Sin(_phase * 3.1) * 4.2 : Math.Sin(_phase * 1.1) * 1.3;

                if (_bounceTimer > 0)
                {
                    _bounceTimer = Math.Max(0, _bounceTimer - dt);
                    double b = Math.Abs(Math.Sin(_bounceTimer * 13.0)) * Math.Min(1.0, _bounceTimer * 1.6);
                    bobY -= b * 12.0;
                    tilt += Math.Sin(_bounceTimer * 18.0) * 5.0 * Math.Min(1.0, _bounceTimer);
                }

                _bodyBob.Y = bobY;
                _bodyTilt.Angle = tilt;

                if (_mood == CompanionMood.Working)
                {
                    _spinAngle = (_spinAngle + dt * 210.0) % 360.0;
                    _orbitRot.Angle = _spinAngle;
                }

                if (_sparkScale != null)
                {
                    double sPulse = 1.0 + Math.Sin(_phase * (_mood == CompanionMood.Working ? 7.0 : 2.6)) * (_mood == CompanionMood.Working ? 0.16 : 0.06);
                    _sparkScale.ScaleX = sPulse;
                    _sparkScale.ScaleY = sPulse;
                }
            }
            else
            {
                if (Math.Abs(_bodyBob.Y) > 0.02) _bodyBob.Y = 0;
                if (Math.Abs(_bodyTilt.Angle) > 0.02) _bodyTilt.Angle = 0;
                if (_sparkScale != null && Math.Abs(_sparkScale.ScaleX - 1.0) > 0.005)
                {
                    _sparkScale.ScaleX = 1.0;
                    _sparkScale.ScaleY = 1.0;
                }
            }

            // Smooth 120/144Hz natural blink
            if (_leftEyeBlink != null && _mood != CompanionMood.Quiet)
            {
                if (_inBlink)
                {
                    _blinkElapsed += dt;
                    double eyeScaleY = 1.0;
                    if (_blinkElapsed < 0.07) eyeScaleY = 1.0 - (_blinkElapsed / 0.07) * 0.88;
                    else if (_blinkElapsed < 0.15) eyeScaleY = 0.12 + ((_blinkElapsed - 0.07) / 0.08) * 0.88;
                    else
                    {
                        _inBlink = false;
                        _blinkElapsed = 0;
                        _idleElapsed = 0;
                        int jitter = (int)(nowSec * 1000.0) % 35;
                        _nextBlinkIn = _mood == CompanionMood.Working ? 2.8 : (4.5 + (jitter / 10.0));
                    }
                    _leftEyeBlink.ScaleY = eyeScaleY;
                    if (_rightEyeBlink != null) _rightEyeBlink.ScaleY = eyeScaleY;
                }
                else
                {
                    _idleElapsed += dt;
                    if (_idleElapsed >= _nextBlinkIn)
                    {
                        _inBlink = true;
                        _blinkElapsed = 0;
                    }
                }
            }

            // Frame-rate-independent exponential pupil tracking
            if (_leftPupilTx != null && _rightPupilTx != null)
            {
                UpdateCursorTarget();
                double diffX = _targetPupilX - _pupilX;
                double diffY = _targetPupilY - _pupilY;
                if (Math.Abs(diffX) > 0.02 || Math.Abs(diffY) > 0.02)
                {
                    double alpha = 1.0 - Math.Exp(-(highActivity ? 14.0 : 18.0) * dt);
                    _pupilX += diffX * alpha;
                    _pupilY += diffY * alpha;
                    _leftPupilTx.X = _pupilX;
                    _leftPupilTx.Y = _pupilY;
                    _rightPupilTx.X = _pupilX;
                    _rightPupilTx.Y = _pupilY;
                }
                else if (Math.Abs(diffX) > 0.0 || Math.Abs(diffY) > 0.0)
                {
                    _pupilX = _targetPupilX;
                    _pupilY = _targetPupilY;
                    _leftPupilTx.X = _pupilX;
                    _leftPupilTx.Y = _pupilY;
                    _rightPupilTx.X = _pupilX;
                    _rightPupilTx.Y = _pupilY;
                }
            }

            if (!NeedsHighHzFrame())
                SyncAnimationDriver();
        }

        private void WireEvents()
        {
            MouseEnter += delegate
            {
                _isHovered = true;
                Opacity = 1.0;
                SyncAnimationDriver();
            };
            MouseLeave += delegate
            {
                _isHovered = false;
                if (!_isDragging && !_isDragOverFile && _mood == CompanionMood.Idle)
                    Opacity = _idleOpacity;
                SyncAnimationDriver();
            };

            MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                _isDragging = true;
                _dragMoved = false;
                NativeWin.POINT pt;
                NativeWin.GetCursorPos(out pt);
                _dragStartScreen = ScreenDpi.PxToDip(this, pt.X, pt.Y);
                _winStartPos = new Point(Left, Top);
                CaptureMouse();
                e.Handled = true;
            };

            MouseMove += delegate(object s, MouseEventArgs e)
            {
                if (!_isDragging) return;
                NativeWin.POINT pt;
                if (!NativeWin.GetCursorPos(out pt)) return;
                Point curDip = ScreenDpi.PxToDip(this, pt.X, pt.Y);
                double dx = curDip.X - _dragStartScreen.X;
                double dy = curDip.Y - _dragStartScreen.Y;
                if (!_dragMoved && Math.Sqrt(dx * dx + dy * dy) > 5.0)
                    _dragMoved = true;
                if (_dragMoved)
                {
                    Left = _winStartPos.X + dx;
                    Top = _winStartPos.Y + dy;
                    if (Moved != null) Moved(new Point(Left, Top));
                }
            };

            MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                if (!_isDragging) return;
                _isDragging = false;
                ReleaseMouseCapture();
                if (_dragMoved)
                {
                    SnapToNearestEdge();
                    if (Moved != null) Moved(new Point(Left, Top));
                }
                else
                {
                    DateTime now = DateTime.UtcNow;
                    if ((now - _lastClickAt).TotalMilliseconds < 320)
                    {
                        _lastClickAt = DateTime.MinValue;
                        if (DoubleClicked != null) DoubleClicked();
                    }
                    else
                    {
                        _lastClickAt = now;
                        if (Clicked != null) Clicked();
                    }
                }
                e.Handled = true;
            };

            MouseRightButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                if (ContextMenuRequested != null) ContextMenuRequested();
                e.Handled = true;
            };

            DragEnter += delegate(object s, DragEventArgs e)
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    e.Effects = DragDropEffects.Copy;
                    _isDragOverFile = true;
                    _dropHalo.Visibility = Visibility.Visible;
                    Opacity = 1.0;
                }
                else e.Effects = DragDropEffects.None;
                e.Handled = true;
            };

            DragLeave += delegate
            {
                _isDragOverFile = false;
                _dropHalo.Visibility = Visibility.Collapsed;
            };

            Drop += delegate(object s, DragEventArgs e)
            {
                _isDragOverFile = false;
                _dropHalo.Visibility = Visibility.Collapsed;
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                    if (files != null && files.Length > 0 && FilesDropped != null)
                        FilesDropped(files);
                }
                e.Handled = true;
            };
        }

        private void SnapToNearestEdge()
        {
            Point centerPx = ScreenDpi.DipToPx(this, Left + Width * 0.5, Top + Height * 0.5);
            Rect wa = ScreenDpi.GetWorkAreaDip(this, centerPx);

            double margin = 12;
            double nx = Left;
            double ny = Top;

            if (nx < wa.Left + margin) nx = wa.Left + margin;
            if (nx + Width > wa.Right - margin) nx = wa.Right - Width - margin;
            if (ny < wa.Top + margin) ny = wa.Top + margin;
            if (ny + Height > wa.Bottom - margin) ny = wa.Bottom - Height - margin;

            // Gentle magnetic edge snap
            if (Math.Abs(nx - (wa.Left + margin)) < 26) nx = wa.Left + margin;
            if (Math.Abs((wa.Right - margin) - (nx + Width)) < 26) nx = wa.Right - Width - margin;
            if (Math.Abs(ny - (wa.Top + margin)) < 26) ny = wa.Top + margin;
            if (Math.Abs((wa.Bottom - margin) - (ny + Height)) < 26) ny = wa.Bottom - Height - margin;

            Left = nx;
            Top = ny;
        }
    }

    public static class ScreenDpi
    {
        public static Point PxToDip(Visual visual, double px, double py)
        {
            try
            {
                PresentationSource src = visual != null ? PresentationSource.FromVisual(visual) : null;
                if (src != null && src.CompositionTarget != null)
                {
                    Matrix m = src.CompositionTarget.TransformFromDevice;
                    return m.Transform(new Point(px, py));
                }
            }
            catch { }
            return new Point(px, py);
        }

        public static Point DipToPx(Visual visual, double dx, double dy)
        {
            try
            {
                PresentationSource src = visual != null ? PresentationSource.FromVisual(visual) : null;
                if (src != null && src.CompositionTarget != null)
                {
                    Matrix m = src.CompositionTarget.TransformToDevice;
                    return m.Transform(new Point(dx, dy));
                }
            }
            catch { }
            return new Point(dx, dy);
        }

        public static Rect GetWorkAreaDip(Visual visual, Point refPx)
        {
            System.Drawing.Rectangle r = System.Windows.Forms.Screen.FromPoint(
                new System.Drawing.Point((int)Math.Round(refPx.X), (int)Math.Round(refPx.Y))).WorkingArea;
            Point tl = PxToDip(visual, r.Left, r.Top);
            Point br = PxToDip(visual, r.Right, r.Bottom);
            return new Rect(tl, br);
        }

        public static Rect GetPrimaryWorkAreaDip(Visual visual)
        {
            System.Drawing.Rectangle r = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
            Point tl = PxToDip(visual, r.Left, r.Top);
            Point br = PxToDip(visual, r.Right, r.Bottom);
            return new Rect(tl, br);
        }
    }
}
