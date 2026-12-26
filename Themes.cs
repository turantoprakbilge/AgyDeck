using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;

namespace AgyDeck
{
    public sealed class MotionSettings : INotifyPropertyChanged
    {
        public static readonly MotionSettings Instance = new MotionSettings();
        public event PropertyChangedEventHandler PropertyChanged;

        private MotionSettings()
        {
            SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
        }

        public bool AnimationsEnabled
        {
            get { return SystemParameters.ClientAreaAnimation; }
        }

        public PopupAnimation EffectivePopupAnimation
        {
            get { return AnimationsEnabled ? PopupAnimation.Slide : PopupAnimation.None; }
        }

        private void OnSystemParameterChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "ClientAreaAnimation" || string.IsNullOrEmpty(e.PropertyName))
            {
                PropertyChangedEventHandler h = PropertyChanged;
                if (h != null)
                {
                    h(this, new PropertyChangedEventArgs("AnimationsEnabled"));
                    h(this, new PropertyChangedEventArgs("EffectivePopupAnimation"));
                }
            }
        }
    }

    public class ThemePalette
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public bool IsDark { get; set; }

        public Color BgColor { get; set; }
        public Color SurfaceColor { get; set; }
        public Color SurfaceAltColor { get; set; }
        public Color InputBgColor { get; set; }
        public Color InkColor { get; set; }
        public Color InkSoftColor { get; set; }
        public Color MutedColor { get; set; }
        public Color BorderColor { get; set; }
        public Color BorderSoftColor { get; set; }
        public Color AccentColor { get; set; }
        public Color AccentTextColor { get; set; }
        public Color OkColor { get; set; }
        public Color WarnColor { get; set; }
        public Color ErrColor { get; set; }
        public Color RunningColor { get; set; }
        public Color BubbleBgColor { get; set; }
        public Color BubbleBorderColor { get; set; }
        public Color CodeBgColor { get; set; }
        public Color CodeInkColor { get; set; }
        public Color HeaderBgColor { get; set; }
        public Color HeaderInkColor { get; set; }
        public Color ClipWireColor { get; set; }
        public Color ClipWireShadeColor { get; set; }
        public Color ShadowColor { get; set; }

        public SolidColorBrush Bg { get { return Make(BgColor); } }
        public SolidColorBrush Surface { get { return Make(SurfaceColor); } }
        public SolidColorBrush SurfaceAlt { get { return Make(SurfaceAltColor); } }
        public SolidColorBrush InputBg { get { return Make(InputBgColor); } }
        public SolidColorBrush Ink { get { return Make(InkColor); } }
        public SolidColorBrush InkSoft { get { return Make(InkSoftColor); } }
        public SolidColorBrush Muted { get { return Make(MutedColor); } }
        public SolidColorBrush Border { get { return Make(BorderColor); } }
        public SolidColorBrush BorderSoft { get { return Make(BorderSoftColor); } }
        public SolidColorBrush Accent { get { return Make(AccentColor); } }
        public SolidColorBrush AccentText { get { return Make(AccentTextColor); } }
        public SolidColorBrush Ok { get { return Make(OkColor); } }
        public SolidColorBrush Warn { get { return Make(WarnColor); } }
        public SolidColorBrush Err { get { return Make(ErrColor); } }
        public SolidColorBrush Running { get { return Make(RunningColor); } }
        public SolidColorBrush BubbleBg { get { return Make(BubbleBgColor); } }
        public SolidColorBrush BubbleBorder { get { return Make(BubbleBorderColor); } }
        public SolidColorBrush CodeBg { get { return Make(CodeBgColor); } }
        public SolidColorBrush CodeInk { get { return Make(CodeInkColor); } }
        public SolidColorBrush HeaderBg { get { return Make(HeaderBgColor); } }
        public SolidColorBrush HeaderInk { get { return Make(HeaderInkColor); } }
        public SolidColorBrush ClipWire { get { return Make(ClipWireColor); } }
        public SolidColorBrush ClipWireShade { get { return Make(ClipWireShadeColor); } }

        public static SolidColorBrush Make(Color c)
        {
            SolidColorBrush b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public static SolidColorBrush MakeAlpha(Color c, byte alpha)
        {
            SolidColorBrush b = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
            b.Freeze();
            return b;
        }

        public static SolidColorBrush ContrastOn(Color bg)
        {
            double lum = (0.2126 * bg.R + 0.7152 * bg.G + 0.0722 * bg.B) / 255.0;
            return Make(lum > 0.56 ? Parse("#151412") : Colors.White);
        }

        public static string Hex(Color c)
        {
            return string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
        }

        public static Color Parse(string hex)
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }
    }

    public static class Themes
    {
        public static ThemePalette Get(string key)
        {
            if (key == "carbon") return Carbon();
            if (key == "classic98") return Classic98();
            return Paper();
        }

        public static ThemePalette Paper()
        {
            return new ThemePalette
            {
                Key = "paper",
                Name = "Paper",
                IsDark = false,
                BgColor = ThemePalette.Parse("#F2EEE4"),
                SurfaceColor = ThemePalette.Parse("#F9F7F1"),
                SurfaceAltColor = ThemePalette.Parse("#E7E1D3"),
                InputBgColor = ThemePalette.Parse("#FFFFFF"),
                InkColor = ThemePalette.Parse("#151412"),
                InkSoftColor = ThemePalette.Parse("#3D3932"),
                MutedColor = ThemePalette.Parse("#6E685D"),
                BorderColor = ThemePalette.Parse("#1E1C18"),
                BorderSoftColor = ThemePalette.Parse("#D5CEBE"),
                AccentColor = ThemePalette.Parse("#C84B31"),
                AccentTextColor = ThemePalette.Parse("#FFFFFF"),
                OkColor = ThemePalette.Parse("#2B7250"),
                WarnColor = ThemePalette.Parse("#B7791F"),
                ErrColor = ThemePalette.Parse("#B83227"),
                RunningColor = ThemePalette.Parse("#2A648F"),
                BubbleBgColor = ThemePalette.Parse("#FFFCE9"),
                BubbleBorderColor = ThemePalette.Parse("#1E1C18"),
                CodeBgColor = ThemePalette.Parse("#EAE4D6"),
                CodeInkColor = ThemePalette.Parse("#1E1C18"),
                HeaderBgColor = ThemePalette.Parse("#181715"),
                HeaderInkColor = ThemePalette.Parse("#F2EEE4"),
                ClipWireColor = ThemePalette.Parse("#3E3A33"),
                ClipWireShadeColor = ThemePalette.Parse("#A8A194"),
                ShadowColor = Color.FromArgb(65, 18, 16, 12)
            };
        }

        public static ThemePalette Carbon()
        {
            return new ThemePalette
            {
                Key = "carbon",
                Name = "Carbon",
                IsDark = true,
                BgColor = ThemePalette.Parse("#121417"),
                SurfaceColor = ThemePalette.Parse("#1B1E24"),
                SurfaceAltColor = ThemePalette.Parse("#252A33"),
                InputBgColor = ThemePalette.Parse("#14171C"),
                InkColor = ThemePalette.Parse("#EDE9E0"),
                InkSoftColor = ThemePalette.Parse("#C9C4B9"),
                MutedColor = ThemePalette.Parse("#8D887E"),
                BorderColor = ThemePalette.Parse("#3C4350"),
                BorderSoftColor = ThemePalette.Parse("#2A2F3A"),
                AccentColor = ThemePalette.Parse("#DF7A58"),
                AccentTextColor = ThemePalette.Parse("#121417"),
                OkColor = ThemePalette.Parse("#4CC38A"),
                WarnColor = ThemePalette.Parse("#E9B949"),
                ErrColor = ThemePalette.Parse("#F0645A"),
                RunningColor = ThemePalette.Parse("#6CB4F5"),
                BubbleBgColor = ThemePalette.Parse("#20242B"),
                BubbleBorderColor = ThemePalette.Parse("#4E5666"),
                CodeBgColor = ThemePalette.Parse("#0E1013"),
                CodeInkColor = ThemePalette.Parse("#E8E4DA"),
                HeaderBgColor = ThemePalette.Parse("#0C0E11"),
                HeaderInkColor = ThemePalette.Parse("#EDE9E0"),
                ClipWireColor = ThemePalette.Parse("#EAE4D6"),
                ClipWireShadeColor = ThemePalette.Parse("#7B8291"),
                ShadowColor = Color.FromArgb(130, 0, 0, 0)
            };
        }

        public static ThemePalette Classic98()
        {
            return new ThemePalette
            {
                Key = "classic98",
                Name = "Classic 98",
                IsDark = false,
                BgColor = ThemePalette.Parse("#ECE9D8"),
                SurfaceColor = ThemePalette.Parse("#F8F6EE"),
                SurfaceAltColor = ThemePalette.Parse("#DDD8C2"),
                InputBgColor = ThemePalette.Parse("#FFFFFF"),
                InkColor = ThemePalette.Parse("#141414"),
                InkSoftColor = ThemePalette.Parse("#333333"),
                MutedColor = ThemePalette.Parse("#66655B"),
                BorderColor = ThemePalette.Parse("#222222"),
                BorderSoftColor = ThemePalette.Parse("#B9B49C"),
                AccentColor = ThemePalette.Parse("#225A8C"),
                AccentTextColor = ThemePalette.Parse("#FFFFFF"),
                OkColor = ThemePalette.Parse("#2B7A3B"),
                WarnColor = ThemePalette.Parse("#A86800"),
                ErrColor = ThemePalette.Parse("#B22222"),
                RunningColor = ThemePalette.Parse("#225A8C"),
                BubbleBgColor = ThemePalette.Parse("#FFFFD4"),
                BubbleBorderColor = ThemePalette.Parse("#1A1A1A"),
                CodeBgColor = ThemePalette.Parse("#E2DFCF"),
                CodeInkColor = ThemePalette.Parse("#181818"),
                HeaderBgColor = ThemePalette.Parse("#225A8C"),
                HeaderInkColor = ThemePalette.Parse("#FFFFFF"),
                ClipWireColor = ThemePalette.Parse("#4C545E"),
                ClipWireShadeColor = ThemePalette.Parse("#B8C2CC"),
                ShadowColor = Color.FromArgb(75, 0, 0, 0)
            };
        }

        public static FontFamily UiFont()
        {
            return new FontFamily("Segoe UI Variable Text, Segoe UI, Arial");
        }

        public static FontFamily DisplayFont()
        {
            return new FontFamily("Georgia, Cambria, Segoe UI");
        }

        public static FontFamily MonoFont()
        {
            return new FontFamily("Cascadia Mono, Consolas, Courier New");
        }

        public static ResourceDictionary BuildControlStyles(ThemePalette p)
        {
            return BuildControlStyles(p, MotionSettings.Instance.AnimationsEnabled);
        }

        public static ResourceDictionary BuildControlStyles(ThemePalette p, bool enableAnimations)
        {
            string thumb = ThemePalette.Hex(p.IsDark ? ThemePalette.Parse("#485060") : ThemePalette.Parse("#C4BBA8"));
            string thumbHover = ThemePalette.Hex(p.IsDark ? ThemePalette.Parse("#667085") : ThemePalette.Parse("#9A907E"));
            string surf = ThemePalette.Hex(p.SurfaceColor);
            string surfAlt = ThemePalette.Hex(p.SurfaceAltColor);
            string surfHover = ThemePalette.Hex(p.IsDark ? ThemePalette.Parse("#232730") : ThemePalette.Parse("#ECE6D8"));
            string inputBg = ThemePalette.Hex(p.InputBgColor);
            string ink = ThemePalette.Hex(p.InkColor);
            string muted = ThemePalette.Hex(p.MutedColor);
            string bSoft = ThemePalette.Hex(p.BorderSoftColor);
            string accent = ThemePalette.Hex(p.AccentColor);
            string chevCheckedExtra = enableAnimations
                ? @"
                    <MultiDataTrigger>
                      <MultiDataTrigger.Conditions>
                        <Condition Binding='{Binding IsChecked, RelativeSource={RelativeSource TemplatedParent}}' Value='True'/>
                        <Condition Binding='{Binding AnimationsEnabled, Source={x:Static local:MotionSettings.Instance}}' Value='True'/>
                      </MultiDataTrigger.Conditions>
                      <MultiDataTrigger.EnterActions>
                        <BeginStoryboard>
                          <Storyboard>
                            <DoubleAnimation Storyboard.TargetName='Chev' Storyboard.TargetProperty='(UIElement.RenderTransform).(RotateTransform.Angle)' To='180' Duration='0:0:0.18'>
                              <DoubleAnimation.EasingFunction><CubicEase EasingMode='EaseOut'/></DoubleAnimation.EasingFunction>
                            </DoubleAnimation>
                          </Storyboard>
                        </BeginStoryboard>
                      </MultiDataTrigger.EnterActions>
                      <MultiDataTrigger.ExitActions>
                        <BeginStoryboard>
                          <Storyboard>
                            <DoubleAnimation Storyboard.TargetName='Chev' Storyboard.TargetProperty='(UIElement.RenderTransform).(RotateTransform.Angle)' To='0' Duration='0:0:0.13'>
                              <DoubleAnimation.EasingFunction><CubicEase EasingMode='EaseOut'/></DoubleAnimation.EasingFunction>
                            </DoubleAnimation>
                          </Storyboard>
                        </BeginStoryboard>
                      </MultiDataTrigger.ExitActions>
                    </MultiDataTrigger>
                    <MultiDataTrigger>
                      <MultiDataTrigger.Conditions>
                        <Condition Binding='{Binding IsChecked, RelativeSource={RelativeSource TemplatedParent}}' Value='True'/>
                        <Condition Binding='{Binding AnimationsEnabled, Source={x:Static local:MotionSettings.Instance}}' Value='False'/>
                      </MultiDataTrigger.Conditions>
                      <Setter TargetName='Chev' Property='RenderTransform'>
                        <Setter.Value><RotateTransform Angle='180'/></Setter.Value>
                      </Setter>
                    </MultiDataTrigger>"
                : "";
            string popupAnimAttr = enableAnimations
                ? "PopupAnimation='{Binding EffectivePopupAnimation, Source={x:Static local:MotionSettings.Instance}}'"
                : "PopupAnimation='None'";
            string chevStaticSetter = enableAnimations
                ? ""
                : "\n                      <Setter TargetName='Chev' Property='RenderTransform'><Setter.Value><RotateTransform Angle='180'/></Setter.Value></Setter>";

            string xaml =
@"<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                     xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
                     xmlns:local='clr-namespace:AgyDeck;assembly=AgyDeck'>
  <Style TargetType='{x:Type ScrollBar}'>
    <Setter Property='Width' Value='6'/>
    <Setter Property='MinWidth' Value='6'/>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='Opacity' Value='0.78'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='{x:Type ScrollBar}'>
          <Grid Background='Transparent' SnapsToDevicePixels='true' UseLayoutRounding='True'>
            <Track x:Name='PART_Track' IsDirectionReversed='true' Margin='1,4,1,4'>
              <Track.Thumb>
                <Thumb>
                  <Thumb.Template>
                    <ControlTemplate TargetType='{x:Type Thumb}'>
                      <Border x:Name='Tb' CornerRadius='2.5' Background='" + thumb + @"'/>
                      <ControlTemplate.Triggers>
                        <Trigger Property='IsMouseOver' Value='True'>
                          <Setter TargetName='Tb' Property='Background' Value='" + thumbHover + @"'/>
                        </Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate>
                  </Thumb.Template>
                </Thumb>
              </Track.Thumb>
            </Track>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
    <Style.Triggers>
      <Trigger Property='Orientation' Value='Horizontal'>
        <Setter Property='Width' Value='Auto'/>
        <Setter Property='MinWidth' Value='0'/>
        <Setter Property='Height' Value='6'/>
        <Setter Property='MinHeight' Value='6'/>
        <Setter Property='Template'>
          <Setter.Value>
            <ControlTemplate TargetType='{x:Type ScrollBar}'>
              <Grid Background='Transparent' SnapsToDevicePixels='true' UseLayoutRounding='True'>
                <Track x:Name='PART_Track' IsDirectionReversed='false' Margin='4,1,4,1'>
                  <Track.Thumb>
                    <Thumb>
                      <Thumb.Template>
                        <ControlTemplate TargetType='{x:Type Thumb}'>
                          <Border x:Name='Tb' CornerRadius='2.5' Background='" + thumb + @"'/>
                          <ControlTemplate.Triggers>
                            <Trigger Property='IsMouseOver' Value='True'>
                              <Setter TargetName='Tb' Property='Background' Value='" + thumbHover + @"'/>
                            </Trigger>
                          </ControlTemplate.Triggers>
                        </ControlTemplate>
                      </Thumb.Template>
                    </Thumb>
                  </Track.Thumb>
                </Track>
              </Grid>
            </ControlTemplate>
          </Setter.Value>
        </Setter>
      </Trigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type ScrollViewer}'>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='{x:Type ScrollViewer}'>
          <Grid Background='{TemplateBinding Background}'>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='Auto'/>
            </Grid.ColumnDefinitions>
            <Grid.RowDefinitions>
              <RowDefinition Height='*'/>
              <RowDefinition Height='Auto'/>
            </Grid.RowDefinitions>
            <ScrollContentPresenter Grid.Column='0' Grid.Row='0'
                                    Margin='{TemplateBinding Padding}'
                                    Content='{TemplateBinding Content}'
                                    ContentTemplate='{TemplateBinding ContentTemplate}'
                                    CanContentScroll='{TemplateBinding CanContentScroll}'/>
            <ScrollBar x:Name='PART_VerticalScrollBar'
                       Grid.Column='1' Grid.Row='0'
                       Orientation='Vertical'
                       Margin='1,2,2,2'
                       Value='{TemplateBinding VerticalOffset}'
                       Maximum='{TemplateBinding ScrollableHeight}'
                       ViewportSize='{TemplateBinding ViewportHeight}'
                       Visibility='{TemplateBinding ComputedVerticalScrollBarVisibility}'/>
            <ScrollBar x:Name='PART_HorizontalScrollBar'
                       Grid.Column='0' Grid.Row='1'
                       Orientation='Horizontal'
                       Margin='2,1,2,2'
                       Value='{TemplateBinding HorizontalOffset}'
                       Maximum='{TemplateBinding ScrollableWidth}'
                       ViewportSize='{TemplateBinding ViewportWidth}'
                       Visibility='{TemplateBinding ComputedHorizontalScrollBarVisibility}'/>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='{x:Type ComboBox}'>
    <Setter Property='Foreground' Value='" + ink + @"'/>
    <Setter Property='Background' Value='" + surfAlt + @"'/>
    <Setter Property='BorderBrush' Value='Transparent'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='FontSize' Value='11.2'/>
    <Setter Property='FontWeight' Value='Medium'/>
    <Setter Property='MinHeight' Value='26'/>
    <Setter Property='Padding' Value='8,0,22,0'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='SnapsToDevicePixels' Value='True'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='{x:Type ComboBox}'>
          <Grid>
            <ToggleButton x:Name='ToggleBtn' ClickMode='Press' Focusable='False'
                          IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>
              <ToggleButton.Template>
                <ControlTemplate TargetType='{x:Type ToggleButton}'>
                  <Border x:Name='Bd' CornerRadius='7' Background='" + surfAlt + @"' BorderBrush='" + bSoft + @"' BorderThickness='1' Padding='8,0,20,0'>
                    <Path x:Name='Chev' Data='M 0 0 L 3.5 3.5 L 7 0' Stroke='" + muted + @"' StrokeThickness='1.4'
                          StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round'
                          RenderTransformOrigin='0.5,0.5'
                          HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,-12,0'>
                      <Path.RenderTransform>
                        <RotateTransform x:Name='ChevRot' Angle='0'/>
                      </Path.RenderTransform>
                    </Path>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property='IsMouseOver' Value='True'>
                      <Setter TargetName='Bd' Property='Background' Value='" + surfHover + @"'/>
                      <Setter TargetName='Bd' Property='BorderBrush' Value='" + accent + @"'/>
                      <Setter TargetName='Chev' Property='Stroke' Value='" + ink + @"'/>
                    </Trigger>
                    <Trigger Property='IsChecked' Value='True'>
                      <Setter TargetName='Bd' Property='Background' Value='" + surfHover + @"'/>
                      <Setter TargetName='Bd' Property='BorderBrush' Value='" + accent + @"'/>
                      <Setter TargetName='Chev' Property='Stroke' Value='" + accent + @"'/>" + chevStaticSetter + @"
                    </Trigger>" + chevCheckedExtra + @"
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </ToggleButton.Template>
            </ToggleButton>
            <ContentPresenter IsHitTestVisible='False' Margin='9,0,21,0' VerticalAlignment='Center' HorizontalAlignment='Left'
                              Content='{TemplateBinding SelectionBoxItem}'
                              ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'>
              <ContentPresenter.Resources>
                <Style TargetType='{x:Type TextBlock}'>
                  <Setter Property='TextTrimming' Value='CharacterEllipsis'/>
                </Style>
              </ContentPresenter.Resources>
            </ContentPresenter>
            <Popup x:Name='Popup' Placement='Bottom' IsOpen='{TemplateBinding IsDropDownOpen}'
                   AllowsTransparency='True' Focusable='False' " + popupAnimAttr + @">
              <Border Margin='0,4,0,0' MinWidth='{TemplateBinding ActualWidth}' MaxHeight='260'
                      CornerRadius='9' Background='" + surf + @"' BorderBrush='" + bSoft + @"' BorderThickness='1'>
                <ScrollViewer VerticalScrollBarVisibility='Auto' CanContentScroll='False' PanningMode='VerticalOnly' Margin='3'>
                  <StackPanel IsItemsHost='True'/>
                </ScrollViewer>
              </Border>
            </Popup>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='{x:Type ComboBoxItem}'>
    <Setter Property='Foreground' Value='" + ink + @"'/>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='Padding' Value='9,5.5'/>
    <Setter Property='FontSize' Value='11.4'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='{x:Type ComboBoxItem}'>
          <Border x:Name='Bd' CornerRadius='6' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'>
            <ContentPresenter/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsHighlighted' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='" + surfAlt + @"'/>
            </Trigger>
            <Trigger Property='IsSelected' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='" + surfAlt + @"'/>
              <Setter Property='FontWeight' Value='SemiBold'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='{x:Type Slider}'>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Height' Value='20'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='{x:Type Slider}'>
          <Grid VerticalAlignment='Center'>
            <Border Height='4' CornerRadius='2' Background='" + surfAlt + @"'/>
            <Track x:Name='PART_Track'>
              <Track.Thumb>
                <Thumb Width='14' Height='14' Cursor='Hand'>
                  <Thumb.Template>
                    <ControlTemplate TargetType='{x:Type Thumb}'>
                      <Ellipse Fill='" + accent + @"' Stroke='" + surf + @"' StrokeThickness='2'/>
                    </ControlTemplate>
                  </Thumb.Template>
                </Thumb>
              </Track.Thumb>
            </Track>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='{x:Type TextBox}'>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='VerticalContentAlignment' Value='Top'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='{x:Type TextBox}'>
          <Border x:Name='Bd' CornerRadius='8' Background='{TemplateBinding Background}'
                  BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'
                  SnapsToDevicePixels='True'>
            <Grid>
              <ScrollViewer x:Name='PART_ContentHost' Padding='{TemplateBinding Padding}'
                            VerticalAlignment='{TemplateBinding VerticalContentAlignment}'/>
              <TextBlock x:Name='Placeholder'
                         Text='{TemplateBinding Tag}'
                         Margin='{TemplateBinding Padding}'
                         Padding='2,0,2,0'
                         FontFamily='{TemplateBinding FontFamily}'
                         FontSize='{TemplateBinding FontSize}'
                         Foreground='" + muted + @"'
                         Opacity='0.72'
                         TextWrapping='{TemplateBinding TextWrapping}'
                         VerticalAlignment='{TemplateBinding VerticalContentAlignment}'
                         HorizontalAlignment='Left'
                         IsHitTestVisible='False'
                         Visibility='Collapsed'/>
            </Grid>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='Text' Value=''>
              <Setter TargetName='Placeholder' Property='Visibility' Value='Visible'/>
            </Trigger>
            <Trigger Property='Text' Value='{x:Null}'>
              <Setter TargetName='Placeholder' Property='Visibility' Value='Visible'/>
            </Trigger>
            <Trigger Property='Tag' Value='{x:Null}'>
              <Setter TargetName='Placeholder' Property='Visibility' Value='Collapsed'/>
            </Trigger>
            <Trigger Property='Tag' Value=''>
              <Setter TargetName='Placeholder' Property='Visibility' Value='Collapsed'/>
            </Trigger>
            <Trigger Property='IsReadOnly' Value='True'>
              <Setter TargetName='Placeholder' Property='Visibility' Value='Collapsed'/>
              <Setter TargetName='Bd' Property='CornerRadius' Value='4'/>
            </Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'>
              <Setter TargetName='Bd' Property='BorderBrush' Value='" + accent + @"'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='{x:Type ToolTip}'>
    <Setter Property='Background' Value='" + surf + @"'/>
    <Setter Property='Foreground' Value='" + ink + @"'/>
    <Setter Property='BorderBrush' Value='" + bSoft + @"'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='8,4'/>
    <Setter Property='FontSize' Value='11'/>
  </Style>

  <Style TargetType='{x:Type ContextMenu}'>
    <Setter Property='Background' Value='" + surf + @"'/>
    <Setter Property='Foreground' Value='" + ink + @"'/>
    <Setter Property='BorderBrush' Value='" + bSoft + @"'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='3'/>
    <Setter Property='HasDropShadow' Value='True'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='{x:Type ContextMenu}'>
          <Border CornerRadius='9' Background='{TemplateBinding Background}'
                  BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'
                  Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <StackPanel IsItemsHost='True' KeyboardNavigation.DirectionalNavigation='Cycle'/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='{x:Type MenuItem}'>
    <Setter Property='Foreground' Value='" + ink + @"'/>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='FontSize' Value='11.2'/>
    <Setter Property='Padding' Value='9,5'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='{x:Type MenuItem}'>
          <Border x:Name='Bd' CornerRadius='6' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}' Margin='0,1'>
            <Grid>
              <Grid.ColumnDefinitions>
                <ColumnDefinition Width='16'/>
                <ColumnDefinition Width='*'/>
              </Grid.ColumnDefinitions>
              <TextBlock x:Name='Chk' Grid.Column='0' Text='&#x2713;' FontSize='10.5' FontWeight='Bold'
                         Foreground='" + accent + @"' VerticalAlignment='Center' Visibility='Collapsed'/>
              <ContentPresenter Grid.Column='1' ContentSource='Header' VerticalAlignment='Center' RecognizesAccessKey='True'/>
            </Grid>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='Chk' Property='Visibility' Value='Visible'/>
            </Trigger>
            <Trigger Property='IsHighlighted' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='" + surfAlt + @"'/>
            </Trigger>
            <Trigger Property='IsEnabled' Value='False'>
              <Setter Property='Foreground' Value='" + muted + @"'/>
              <Setter Property='Opacity' Value='0.65'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='{x:Type Separator}'>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='{x:Type Separator}'>
          <Border Height='1' Background='" + bSoft + @"' Margin='6,3'/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";

            return (ResourceDictionary)XamlReader.Parse(xaml);
        }
    }
}
