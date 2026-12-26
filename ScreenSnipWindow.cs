using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using Path = System.IO.Path;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace AgyDeck
{
    /// <summary>
    /// Lightweight borderless virtual-screen region snip overlay.
    /// Captures exact physical pixels across monitors, displays a clean dimmed preview with
    /// an accent selection box, and saves a PNG into StoragePaths.GetAttachmentsDir().
    /// </summary>
    public sealed class ScreenSnipWindow : Window
    {
        private readonly Bitmap _screenBmp;
        private readonly System.Drawing.Rectangle _virtBoundsPx;
        private readonly Canvas _canvas;
        private readonly Rectangle _dimTop;
        private readonly Rectangle _dimBottom;
        private readonly Rectangle _dimLeft;
        private readonly Rectangle _dimRight;
        private readonly Border _selBorder;
        private readonly Border _sizePill;
        private readonly TextBlock _sizeText;
        private readonly Border _hintPill;

        private bool _dragging = false;
        private bool _completed = false;
        private Point _startDip;
        private Point _endDip;

        public event Action<string> Captured;
        public event Action Cancelled;

        public ScreenSnipWindow(ThemePalette palette)
        {
            _virtBoundsPx = SystemInformation.VirtualScreen;
            _screenBmp = CaptureVirtualScreen(_virtBoundsPx);

            WindowStyle = WindowStyle.None;
            AllowsTransparency = false;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Cursor = Cursors.Cross;
            Background = Brushes.Black;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;

            Left = SystemParameters.VirtualScreenLeft;
            Top = SystemParameters.VirtualScreenTop;
            Width = SystemParameters.VirtualScreenWidth;
            Height = SystemParameters.VirtualScreenHeight;

            _canvas = new Canvas { Width = Width, Height = Height, ClipToBounds = true };

            if (_screenBmp != null)
            {
                System.Windows.Controls.Image bg = new System.Windows.Controls.Image
                {
                    Source = ConvertBitmapToSource(_screenBmp),
                    Width = Width,
                    Height = Height,
                    Stretch = Stretch.Fill,
                    IsHitTestVisible = false
                };
                _canvas.Children.Add(bg);
            }

            Brush dim = ThemePalette.MakeAlpha(Color.FromRgb(10, 12, 16), 118);
            _dimTop = new Rectangle { Fill = dim, Width = Width, Height = Height, IsHitTestVisible = false };
            _dimBottom = new Rectangle { Fill = dim, Width = 0, Height = 0, IsHitTestVisible = false };
            _dimLeft = new Rectangle { Fill = dim, Width = 0, Height = 0, IsHitTestVisible = false };
            _dimRight = new Rectangle { Fill = dim, Width = 0, Height = 0, IsHitTestVisible = false };
            _canvas.Children.Add(_dimTop);
            _canvas.Children.Add(_dimBottom);
            _canvas.Children.Add(_dimLeft);
            _canvas.Children.Add(_dimRight);

            _selBorder = new Border
            {
                BorderBrush = palette != null ? palette.Accent : Brushes.Coral,
                BorderThickness = new Thickness(2),
                Background = Brushes.Transparent,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            _canvas.Children.Add(_selBorder);

            _sizeText = new TextBlock
            {
                FontFamily = Themes.MonoFont(),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            };
            _sizePill = new Border
            {
                Background = ThemePalette.MakeAlpha(Color.FromRgb(18, 20, 24), 220),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 2, 6, 2),
                Child = _sizeText,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            _canvas.Children.Add(_sizePill);

            _hintPill = new Border
            {
                Background = ThemePalette.MakeAlpha(Color.FromRgb(18, 20, 24), 225),
                BorderBrush = ThemePalette.MakeAlpha(Colors.White, 40),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 6, 12, 6),
                Child = new TextBlock
                {
                    Text = "Drag to capture region  \u00B7  Esc or Right-click to cancel",
                    FontFamily = Themes.UiFont(),
                    FontSize = 11.8,
                    Foreground = Brushes.White
                },
                IsHitTestVisible = false
            };
            double primaryCenter = SystemParameters.PrimaryScreenWidth * 0.5 - Left - 170;
            Canvas.SetLeft(_hintPill, Math.Max(16, primaryCenter));
            Canvas.SetTop(_hintPill, Math.Max(16, -Top + 26));
            _canvas.Children.Add(_hintPill);

            Content = _canvas;

            MouseLeftButtonDown += OnMouseDown;
            MouseMove += OnMouseMove;
            MouseLeftButtonUp += OnMouseUp;
            MouseRightButtonUp += delegate { CancelAndClose(); };
            KeyDown += OnKeyDown;
            _canvas.LostMouseCapture += delegate
            {
                if (_dragging && !_completed)
                {
                    _dragging = false;
                    Canvas.SetLeft(_dimTop, 0); Canvas.SetTop(_dimTop, 0);
                    _dimTop.Width = Width; _dimTop.Height = Height;
                    _dimBottom.Width = 0; _dimBottom.Height = 0;
                    _dimLeft.Width = 0; _dimLeft.Height = 0;
                    _dimRight.Width = 0; _dimRight.Height = 0;
                    _selBorder.Visibility = Visibility.Collapsed;
                    _sizePill.Visibility = Visibility.Collapsed;
                    _hintPill.Visibility = Visibility.Visible;
                }
            };
            Closed += delegate
            {
                if (_screenBmp != null) _screenBmp.Dispose();
                if (!_completed)
                {
                    _completed = true;
                    if (Cancelled != null) Cancelled();
                }
            };
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelAndClose();
            }
        }

        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            _dragging = true;
            _startDip = e.GetPosition(_canvas);
            _endDip = _startDip;
            _hintPill.Visibility = Visibility.Collapsed;
            _canvas.CaptureMouse();
            UpdateSelectionVisual();
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            _endDip = e.GetPosition(_canvas);
            UpdateSelectionVisual();
        }

        private void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            _canvas.ReleaseMouseCapture();
            _endDip = e.GetPosition(_canvas);

            double x = Math.Min(_startDip.X, _endDip.X);
            double y = Math.Min(_startDip.Y, _endDip.Y);
            double w = Math.Abs(_endDip.X - _startDip.X);
            double h = Math.Abs(_endDip.Y - _startDip.Y);

            if (w < 8 || h < 8 || _screenBmp == null)
            {
                CancelAndClose();
                return;
            }

            string savedPath = CropAndSavePng(x, y, w, h);
            _completed = true;
            Close();
            if (!string.IsNullOrEmpty(savedPath))
            {
                if (Captured != null) Captured(savedPath);
            }
            else
            {
                if (Cancelled != null) Cancelled();
            }
        }

        private void UpdateSelectionVisual()
        {
            double x = Math.Max(0, Math.Min(_startDip.X, _endDip.X));
            double y = Math.Max(0, Math.Min(_startDip.Y, _endDip.Y));
            double r = Math.Min(Width, Math.Max(_startDip.X, _endDip.X));
            double b = Math.Min(Height, Math.Max(_startDip.Y, _endDip.Y));
            double w = Math.Max(0, r - x);
            double h = Math.Max(0, b - y);

            // 4-rect spotlight mask around selection (crisp & zero PathGeometry allocations!)
            Canvas.SetLeft(_dimTop, 0); Canvas.SetTop(_dimTop, 0);
            _dimTop.Width = Width; _dimTop.Height = y;

            Canvas.SetLeft(_dimBottom, 0); Canvas.SetTop(_dimBottom, b);
            _dimBottom.Width = Width; _dimBottom.Height = Math.Max(0, Height - b);

            Canvas.SetLeft(_dimLeft, 0); Canvas.SetTop(_dimLeft, y);
            _dimLeft.Width = x; _dimLeft.Height = h;

            Canvas.SetLeft(_dimRight, r); Canvas.SetTop(_dimRight, y);
            _dimRight.Width = Math.Max(0, Width - r); _dimRight.Height = h;

            _selBorder.Visibility = w >= 2 && h >= 2 ? Visibility.Visible : Visibility.Collapsed;
            Canvas.SetLeft(_selBorder, x);
            Canvas.SetTop(_selBorder, y);
            _selBorder.Width = w;
            _selBorder.Height = h;

            int pxW = (int)Math.Round(w * (_virtBoundsPx.Width / Math.Max(1.0, Width)));
            int pxH = (int)Math.Round(h * (_virtBoundsPx.Height / Math.Max(1.0, Height)));
            _sizeText.Text = pxW + " \u00D7 " + pxH;
            _sizePill.Visibility = w >= 12 && h >= 12 ? Visibility.Visible : Visibility.Collapsed;
            Canvas.SetLeft(_sizePill, Math.Min(Width - 76, x));
            Canvas.SetTop(_sizePill, y >= 28 ? y - 24 : b + 6);
        }

        private string CropAndSavePng(double dipX, double dipY, double dipW, double dipH)
        {
            try
            {
                double sx = _virtBoundsPx.Width / Math.Max(1.0, Width);
                double sy = _virtBoundsPx.Height / Math.Max(1.0, Height);
                int px = Math.Max(0, (int)Math.Round(dipX * sx));
                int py = Math.Max(0, (int)Math.Round(dipY * sy));
                int pw = Math.Min(_screenBmp.Width - px, Math.Max(1, (int)Math.Round(dipW * sx)));
                int ph = Math.Min(_screenBmp.Height - py, Math.Max(1, (int)Math.Round(dipH * sy)));

                string outFile = Path.Combine(
                    StoragePaths.GetAttachmentsDir(),
                    "snip-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".png");

                using (Bitmap crop = _screenBmp.Clone(new System.Drawing.Rectangle(px, py, pw, ph), _screenBmp.PixelFormat))
                {
                    crop.Save(outFile, ImageFormat.Png);
                }
                return outFile;
            }
            catch (Exception ex)
            {
                Storage.Log("ScreenSnip save error: " + ex.Message);
                return "";
            }
        }

        private void CancelAndClose()
        {
            if (_completed) return;
            _completed = true;
            Close();
            if (Cancelled != null) Cancelled();
        }

        private static Bitmap CaptureVirtualScreen(System.Drawing.Rectangle bounds)
        {
            try
            {
                Bitmap bmp = new Bitmap(Math.Max(1, bounds.Width), Math.Max(1, bounds.Height), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
                }
                return bmp;
            }
            catch (Exception ex)
            {
                Storage.Log("CaptureVirtualScreen error: " + ex.Message);
                return null;
            }
        }

        private static BitmapSource ConvertBitmapToSource(Bitmap bmp)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Bmp);
                ms.Position = 0;
                BitmapImage img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.StreamSource = ms;
                img.EndInit();
                img.Freeze();
                return img;
            }
        }
    }
}
