using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AgyDeck
{
    public class SpeechBubbleWindow : Window
    {
        private readonly Border _card;
        private readonly Border _accentBar;
        private readonly TextBlock _kicker;
        private readonly TextBlock _title;
        private readonly TextBlock _body;
        private readonly TextBlock _hint;
        private readonly Path _tailFill;
        private readonly Path _tailStroke;
        private readonly Grid _outer;
        private readonly TranslateTransform _riseTransform;
        private readonly DispatcherTimer _hideTimer;

        private ThemePalette _palette;
        private string _taskId = "";
        private bool _hovered = false;
        private bool _fadingOut = false;
        private bool _fadeHooked = false;
        private double _fadeStartSec = 0;
        private double _fadeFrom = 0;
        private double _fadeDuration = 0.16;
        private double _targetOpacity = 1.0;
        private TimeSpan _lastRenderingStamp = TimeSpan.MinValue;

        public event Action<string> BubbleClicked;

        public SpeechBubbleWindow(ThemePalette palette)
        {
            _palette = palette;

            Title = "AgyDeck Bubble";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            MaxWidth = 320;
            Opacity = 0;

            _outer = new Grid { Margin = new Thickness(6) };
            _riseTransform = new TranslateTransform(0, 0);
            _outer.RenderTransform = _riseTransform;
            _outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _card = new Border
            {
                Width = 286,
                CornerRadius = new CornerRadius(12),
                Background = _palette.BubbleBg,
                BorderBrush = _palette.BubbleBorder,
                BorderThickness = new Thickness(1.5),
                Cursor = Cursors.Hand
            };
            Grid.SetRow(_card, 0);

            Grid cardGrid = new Grid();
            cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _accentBar = new Border
            {
                Width = 3.5,
                Background = _palette.Accent,
                CornerRadius = new CornerRadius(2),
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 10, 0, 10)
            };
            Grid.SetColumn(_accentBar, 0);
            cardGrid.Children.Add(_accentBar);

            StackPanel content = new StackPanel { Margin = new Thickness(9, 9, 10, 9) };
            Grid.SetColumn(content, 1);

            DockPanel topRow = new DockPanel();
            TextBlock closeBtn = new TextBlock
            {
                Text = "\u00D7",
                FontSize = 15,
                FontWeight = FontWeights.Medium,
                Foreground = _palette.Muted,
                Cursor = Cursors.Hand,
                Margin = new Thickness(6, -3, 0, 0),
                Padding = new Thickness(3, 0, 3, 0),
                VerticalAlignment = VerticalAlignment.Top
            };
            DockPanel.SetDock(closeBtn, Dock.Right);
            closeBtn.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                Dismiss();
                e.Handled = true;
            };
            closeBtn.MouseEnter += delegate { closeBtn.Foreground = _palette.Ink; };
            closeBtn.MouseLeave += delegate { closeBtn.Foreground = _palette.Muted; };
            topRow.Children.Add(closeBtn);

            _kicker = new TextBlock
            {
                Text = "ANTIGRAVITY",
                FontFamily = Themes.MonoFont(),
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = _palette.Accent,
                VerticalAlignment = VerticalAlignment.Center
            };
            topRow.Children.Add(_kicker);
            content.Children.Add(topRow);

            _title = new TextBlock
            {
                Text = "",
                FontFamily = Themes.UiFont(),
                FontSize = 12.2,
                FontWeight = FontWeights.SemiBold,
                Foreground = _palette.Ink,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0)
            };
            content.Children.Add(_title);

            _body = new TextBlock
            {
                Text = "",
                FontFamily = Themes.UiFont(),
                FontSize = 11.4,
                Foreground = _palette.InkSoft,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 16.0,
                Margin = new Thickness(0, 3, 0, 0),
                MaxHeight = 68,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            content.Children.Add(_body);

            _hint = new TextBlock
            {
                Text = "Click to view details",
                FontFamily = Themes.UiFont(),
                FontSize = 9.8,
                Foreground = _palette.Muted,
                Margin = new Thickness(0, 5, 0, 0)
            };
            content.Children.Add(_hint);

            cardGrid.Children.Add(content);
            _card.Child = cardGrid;
            _outer.Children.Add(_card);

            // Classic Office-Assistant speech pointer tail (seamless fill + open V stroke!)
            Grid tailHost = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, -2.0, 34, 0)
            };
            _tailFill = new Path
            {
                Data = Geometry.Parse("M 0,0 L 16,0 L 11,11 Z"),
                Fill = _palette.BubbleBg
            };
            _tailStroke = new Path
            {
                Data = Geometry.Parse("M 0,0 L 11,11 L 16,0"),
                Stroke = _palette.BubbleBorder,
                StrokeThickness = 1.5,
                StrokeLineJoin = PenLineJoin.Round
            };
            tailHost.Children.Add(_tailFill);
            tailHost.Children.Add(_tailStroke);
            Grid.SetRow(tailHost, 1);
            _outer.Children.Add(tailHost);

            Content = _outer;

            MouseEnter += delegate
            {
                _hovered = true;
                _fadingOut = false;
                StopFade();
                Opacity = 1.0;
                _riseTransform.Y = 0;
                _hideTimer.Stop();
            };
            MouseLeave += delegate
            {
                _hovered = false;
                if (IsVisible) _hideTimer.Start();
            };
            _card.MouseLeftButtonUp += delegate
            {
                string id = _taskId;
                Dismiss();
                if (BubbleClicked != null) BubbleClicked(id);
            };

            _hideTimer = new DispatcherTimer();
            _hideTimer.Interval = TimeSpan.FromSeconds(5);
            _hideTimer.Tick += delegate
            {
                _hideTimer.Stop();
                if (!_hovered) BeginFadeOut();
            };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            NativeWin.ApplyToolNoActivate(new WindowInteropHelper(this).Handle);
        }

        public void ApplyTheme(ThemePalette palette, bool alwaysOnTop)
        {
            _palette = palette;
            Topmost = alwaysOnTop;
            _card.Background = _palette.BubbleBg;
            _card.BorderBrush = _palette.BubbleBorder;
            _tailFill.Fill = _palette.BubbleBg;
            _tailStroke.Stroke = _palette.BubbleBorder;
            _title.Foreground = _palette.Ink;
            _body.Foreground = _palette.InkSoft;
            _hint.Foreground = _palette.Muted;
        }

        public void ShowMessage(string taskId, string kicker, string title, string body, string kind, int durationSec, Rect companionRect, Rect workArea)
        {
            _taskId = taskId ?? "";
            _kicker.Text = (kicker ?? "AGYDECK").ToUpperInvariant();
            _title.Text = title ?? "";
            _title.Visibility = string.IsNullOrEmpty(title) ? Visibility.Collapsed : Visibility.Visible;
            MarkdownView.PopulateInlinePreview(_body.Inlines, body ?? "", _palette);
            _body.Visibility = string.IsNullOrEmpty(body) ? Visibility.Collapsed : Visibility.Visible;
            _hint.Visibility = string.IsNullOrEmpty(_taskId) ? Visibility.Collapsed : Visibility.Visible;

            SolidColorBrush tone = _palette.Accent;
            if (kind == "done") tone = _palette.Ok;
            else if (kind == "error") tone = _palette.Err;
            else if (kind == "running") tone = _palette.Running;
            _accentBar.Background = tone;
            _kicker.Foreground = tone;

            _hideTimer.Stop();
            _hideTimer.Interval = TimeSpan.FromSeconds(Math.Max(2, durationSec));
            _fadingOut = false;

            if (!IsVisible) Show();
            UpdateLayout();

            PositionNear(companionRect, workArea);
            StartFade(1.0, SystemParameters.ClientAreaAnimation ? 0.16 : 0.09, false);
            _hideTimer.Start();
        }

        public void PositionNear(Rect comp, Rect wa)
        {
            double w = ActualWidth > 0 ? ActualWidth : 298;
            double h = ActualHeight > 0 ? ActualHeight : 110;
            double cx = comp.Left + comp.Width * 0.5;
            double cy = comp.Top + comp.Height * 0.5;

            bool placeAbove = (cy - wa.Top) > (h + 24);
            bool alignRight = (cx - wa.Left) > (wa.Width * 0.5);

            Grid tailHost = _tailFill.Parent as Grid;
            if (placeAbove)
            {
                if (tailHost != null)
                {
                    tailHost.Visibility = Visibility.Visible;
                    tailHost.HorizontalAlignment = alignRight ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                    tailHost.Margin = alignRight ? new Thickness(0, -2.0, 34, 0) : new Thickness(34, -2.0, 0, 0);
                }
                _tailFill.Data = Geometry.Parse(alignRight ? "M 0,0 L 16,0 L 11,11 Z" : "M 0,0 L 16,0 L 5,11 Z");
                _tailStroke.Data = Geometry.Parse(alignRight ? "M 0,0 L 11,11 L 16,0" : "M 0,0 L 5,11 L 16,0");
                Top = comp.Top - h + 6;
            }
            else
            {
                if (tailHost != null) tailHost.Visibility = Visibility.Collapsed;
                Top = comp.Bottom + 4;
            }

            if (alignRight) Left = comp.Right - w + 4;
            else Left = comp.Left - 4;

            if (Left < wa.Left + 8) Left = wa.Left + 8;
            if (Left + w > wa.Right - 8) Left = wa.Right - w - 8;
            if (Top < wa.Top + 8) Top = wa.Top + 8;
            if (Top + h > wa.Bottom - 8) Top = wa.Bottom - h - 8;
        }

        public void Dismiss()
        {
            _hideTimer.Stop();
            _fadingOut = false;
            StopFade();
            Opacity = 0;
            Hide();
        }

        private void BeginFadeOut()
        {
            StartFade(0.0, SystemParameters.ClientAreaAnimation ? 0.22 : 0.09, true);
        }

        private void StartFade(double target, double durationSec, bool fadingOut)
        {
            _fadingOut = fadingOut;
            _fadeFrom = Opacity;
            _targetOpacity = target;
            _fadeDuration = Math.Max(0.05, durationSec);
            _fadeStartSec = RenderPerf.NowSeconds();
            _lastRenderingStamp = TimeSpan.MinValue;
            if (!_fadeHooked)
            {
                _fadeHooked = true;
                CompositionTarget.Rendering += OnFadeRenderFrame;
            }
        }

        private void StopFade()
        {
            if (_fadeHooked)
            {
                _fadeHooked = false;
                CompositionTarget.Rendering -= OnFadeRenderFrame;
            }
        }

        private void OnFadeRenderFrame(object sender, EventArgs e)
        {
            RenderingEventArgs rea = e as RenderingEventArgs;
            if (rea != null)
            {
                if (rea.RenderingTime == _lastRenderingStamp) return;
                _lastRenderingStamp = rea.RenderingTime;
            }

            double t = (RenderPerf.NowSeconds() - _fadeStartSec) / _fadeDuration;
            if (t >= 1.0)
            {
                Opacity = _targetOpacity;
                _riseTransform.Y = (_fadingOut && SystemParameters.ClientAreaAnimation) ? 5.0 : 0.0;
                StopFade();
                if (_fadingOut)
                {
                    _fadingOut = false;
                    Hide();
                }
                return;
            }
            if (t < 0.0) t = 0.0;

            double eased = _fadingOut
                ? (t * t)                                  // smooth ease-in out
                : (1.0 - (1.0 - t) * (1.0 - t) * (1.0 - t)); // crisp cubic ease-out in
            Opacity = _fadeFrom + (_targetOpacity - _fadeFrom) * eased;
            _riseTransform.Y = SystemParameters.ClientAreaAnimation
                ? (_fadingOut ? (5.0 * eased) : (10.0 * (1.0 - eased)))
                : 0.0;
        }
    }
}
