using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;

namespace XCraft.Themes
{
    internal sealed class FrostedBackdropEffect : ShaderEffect
    {
        private static readonly PixelShader Shader = new PixelShader
        {
            UriSource = new Uri("pack://application:,,,/Themes/FrostedBackdrop.ps")
        };

        private static readonly DependencyProperty InputProperty =
            RegisterPixelShaderSamplerProperty("Input", typeof(FrostedBackdropEffect), 0, SamplingMode.Bilinear);

        internal static readonly DependencyProperty RadiusProperty =
            DependencyProperty.Register("Radius", typeof(Point), typeof(FrostedBackdropEffect),
                new UIPropertyMetadata(new Point(0.01, 0.01), PixelShaderConstantCallback(0)));

        public FrostedBackdropEffect()
        {
            PixelShader = Shader;
            UpdateShaderValue(InputProperty);
            UpdateShaderValue(RadiusProperty);
        }

        internal void Resize(double width, double height) =>
            SetValue(RadiusProperty, new Point(4 / Math.Max(1, width), 4 / Math.Max(1, height)));
    }

    internal sealed class LiquidBackdropEffect : ShaderEffect
    {
        private static readonly PixelShader Shader = new PixelShader
        {
            UriSource = new Uri("pack://application:,,,/Themes/LiquidBackdrop.ps")
        };

        private static readonly DependencyProperty InputProperty =
            RegisterPixelShaderSamplerProperty("Input", typeof(LiquidBackdropEffect), 0, SamplingMode.Bilinear);

        private static DependencyProperty Constant(string name, int slot) =>
            DependencyProperty.Register(name, typeof(Point4D), typeof(LiquidBackdropEffect),
                new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(slot)));

        private static readonly DependencyProperty SizeProperty = Constant("Size", 0);
        private static readonly DependencyProperty LensProperty = Constant("Lens", 1);
        private static readonly DependencyProperty TintProperty = Constant("Tint", 2);
        private static readonly DependencyProperty LightProperty = Constant("Light", 3);
        private static readonly DependencyProperty PointerProperty = Constant("Pointer", 4);

        private Size _size;
        private double _bevel;
        private double _tintLuma;
        private bool _pressed;

        public LiquidBackdropEffect()
        {
            PixelShader = Shader;
            UpdateShaderValue(InputProperty);
        }

        internal void Configure(Size size, Color tint, Vector? pointer = null, bool pressed = false)
        {
            _size = size;
            _pressed = pressed;
            double radius = Math.Min(32, Math.Min(size.Width, size.Height) / 2);
            _bevel = Math.Min(16, radius * 0.62);
            _tintLuma = (0.213 * tint.R + 0.715 * tint.G + 0.072 * tint.B) / 255;
            SetValue(LensProperty, new Point4D(radius, 1 / _bevel, size.Width / 2 - radius, size.Height / 2 - radius));
            SetValue(TintProperty, new Point4D(tint.R / 255.0, tint.G / 255.0, tint.B / 255.0, tint.A / 255.0));
            UpdateDepth();
            SetLight(pointer, pressed);
        }

        private void UpdateDepth()
        {
            double depth = _bevel * (_pressed ? 2.64 : 1.84);
            SetValue(SizeProperty, new Point4D(_size.Width, _size.Height, depth / _size.Width, depth / _size.Height));
        }

        internal void SetLight(Vector? pointer, bool pressed)
        {
            if (_bevel <= 0) return;
            if (_pressed != pressed)
            {
                _pressed = pressed;
                UpdateDepth();
            }
            Vector position = pointer.GetValueOrDefault();
            var direction = new Vector(-0.6, -0.8) + position * 0.55;
            direction.Normalize();
            const double spotRadius = 92;
            SetValue(LightProperty, new Point4D(direction.X, direction.Y, _tintLuma, pointer.HasValue ? 1 / spotRadius : 0));
            SetValue(PointerProperty, pointer.HasValue
                ? new Point4D(position.X * _size.Width / (2 * spotRadius), position.Y * _size.Height / (2 * spotRadius), 0, 0)
                : new Point4D(1, 1, 0, 0));
        }
    }

    // Source must be a separate background visual, never a parent of the lens.
    // A live VisualBrush also follows videos without taking window screenshots.
    public sealed class LiquidLens : Decorator
    {
        public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
            "Source", typeof(FrameworkElement), typeof(LiquidLens), new PropertyMetadata(null, OnSourceChanged));

        public static void SetSource(DependencyObject target, FrameworkElement value) => target.SetValue(SourceProperty, value);
        public static FrameworkElement GetSource(DependencyObject target) => (FrameworkElement)target.GetValue(SourceProperty);
        public FrameworkElement Source { get => GetSource(this); set => SetSource(this, value); }

        public static readonly DependencyProperty TintProperty = DependencyProperty.RegisterAttached(
            "Tint", typeof(Color), typeof(LiquidLens), new PropertyMetadata(Colors.Transparent,
                (target, e) => (target as LiquidLens)?.Configure()));

        public static void SetTint(DependencyObject target, Color value) => target.SetValue(TintProperty, value);
        public static Color GetTint(DependencyObject target) => (Color)target.GetValue(TintProperty);
        public Color Tint { get => GetTint(this); set => SetTint(this, value); }

        public static readonly DependencyProperty PressedProperty = DependencyProperty.Register(
            nameof(Pressed), typeof(bool), typeof(LiquidLens), new PropertyMetadata(false,
                (target, e) => ((LiquidLens)target).UpdateLight()));

        public bool Pressed
        {
            get => (bool)GetValue(PressedProperty);
            set => SetValue(PressedProperty, value);
        }

        private readonly VisualBrush _sample = new VisualBrush
        {
            AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill
        };
        private LiquidBackdropEffect _effect;
        private FrameworkElement _host;
        private Vector? _pointer;

        public LiquidLens()
        {
            IsHitTestVisible = false;
            Loaded += (s, e) => UpdateSource();
            Unloaded += (s, e) => Disconnect();
            IsVisibleChanged += (s, e) => UpdateSource();
            SizeChanged += (s, e) => Configure();
        }

        private static void OnSourceChanged(DependencyObject target, DependencyPropertyChangedEventArgs e) =>
            (target as LiquidLens)?.UpdateSource();

        private void UpdateSource()
        {
            var source = Source;
            if (!IsLoaded || !IsVisible || source == null)
            {
                Disconnect();
                return;
            }
            if (_sample.Visual == source) return;
            Disconnect();
            if (_effect == null)
            {
                _effect = new LiquidBackdropEffect();
                // 透明的轨道与隐藏图片的横幅只在镜片内补底色，避免整条轨道出现色块。
                var backdrop = new Border { Child = new Border { Background = _sample }, Effect = _effect };
                backdrop.SetResourceReference(Border.BackgroundProperty, "BgBrush");
                Child = backdrop;
                Effect = new DropShadowEffect { Color = Color.FromRgb(12, 12, 39), Opacity = 0.24,
                    BlurRadius = 13, ShadowDepth = 3, Direction = 270 };
            }
            _sample.Visual = source;
            _host = TemplatedParent as ButtonBase ?? Parent as FrameworkElement;
            if (_host != null)
            {
                _host.MouseMove += OnPointerMove;
                _host.MouseLeave += OnPointerLeave;
            }
            LayoutUpdated += AlignSample;
            Configure();
            AlignSample(null, EventArgs.Empty);
        }

        private void Disconnect()
        {
            if (_sample.Visual == null) return;
            LayoutUpdated -= AlignSample;
            if (_host != null)
            {
                _host.MouseMove -= OnPointerMove;
                _host.MouseLeave -= OnPointerLeave;
                _host = null;
            }
            _sample.Visual = null;
            _pointer = null;
        }

        private void Configure()
        {
            if (_sample.Visual == null || ActualWidth < 1 || ActualHeight < 1) return;
            _effect.Configure(RenderSize, Tint, Motion.Enabled ? _pointer : null, Motion.Enabled && Pressed);
        }

        private void AlignSample(object sender, EventArgs args)
        {
            if (!(_sample.Visual is FrameworkElement source) || ActualWidth < 1 || ActualHeight < 1) return;
            // Absolute VisualBrush coordinates include the source's own layout
            // offset (e.g. the extra space on either side of a slider track).
            var rect = new Rect(TranslatePoint(new Point(), source) + VisualTreeHelper.GetOffset(source), RenderSize);
            if (_sample.Viewbox != rect) _sample.Viewbox = rect;
        }

        private void OnPointerMove(object sender, MouseEventArgs e)
        {
            if (!Motion.Enabled || ActualWidth < 1 || ActualHeight < 1) return;
            Point p = e.GetPosition(this);
            _pointer = new Vector(Math.Max(-1, Math.Min(1, p.X * 2 / ActualWidth - 1)),
                Math.Max(-1, Math.Min(1, p.Y * 2 / ActualHeight - 1)));
            UpdateLight();
        }

        private void OnPointerLeave(object sender, MouseEventArgs e)
        {
            _pointer = null;
            UpdateLight();
        }

        private void UpdateLight() => _effect?.SetLight(Motion.Enabled ? _pointer : null, Motion.Enabled && Pressed);
    }

    internal static class LiquidGlass
    {
        internal static ResourceDictionary NavigationPalette(bool light) => new ResourceDictionary
        {
            ["ChoiceRadius"] = new CornerRadius(23),
            ["SubBrush"] = new SolidColorBrush(light ? Color.FromRgb(25, 53, 65) : Color.FromRgb(235, 232, 255)),
            ["AccentBrush"] = new SolidColorBrush(light ? Color.FromRgb(0, 94, 89) : Color.FromRgb(243, 237, 255)),
            ["AccentTintBrush"] = new SolidColorBrush(light ? Color.FromArgb(0xAF, 250, 255, 255) : Color.FromArgb(0xB2, 93, 73, 157))
        };

        // 普通控件透出下层的毛玻璃。只有显式使用 LiquidLens 的控件采样原图。
        internal static ResourceDictionary CreatePalette(bool light, bool reduceTransparency)
        {
            Color surface = light ? Color.FromRgb(248, 255, 254) : Color.FromRgb(28, 23, 48);
            Color start = WithAlpha(surface, (byte)(light ? 0xA0 : 0xA8));
            Color middle = WithAlpha(surface, (byte)(light ? 0x61 : 0x78));
            Color end = WithAlpha(surface, (byte)(light ? 0x82 : 0x8C));
            byte density = (byte)(reduceTransparency ? 0xBA : light ? 0x87 : 0x72);
            byte accent = (byte)(reduceTransparency ? 0xD0 : 0x92);
            return new ResourceDictionary
            {
                ["GlassVisibility"] = Visibility.Visible,
                ["PlainVisibility"] = Visibility.Collapsed,
                ["CardBrush"] = Vertical(start, middle, end),
                ["SidebarBrush"] = Vertical(WithAlpha(surface, 0xDA), WithAlpha(surface, 0xA0), WithAlpha(surface, 0xBD)),
                ["ControlBrush"] = Vertical(WithAlpha(surface, 0xD9), WithAlpha(surface, 0x90), WithAlpha(surface, 0xA8)),
                ["InputBrush"] = Vertical(WithAlpha(surface, 0xD6), WithAlpha(surface, 0xAD), WithAlpha(surface, 0xC0)),
                ["CardLineBrush"] = Rim(light),
                ["CardCornerRadius"] = new CornerRadius(24),
                ["ButtonCornerRadius"] = new CornerRadius(18),
                ["ButtonSheen"] = Vertical(Color.FromArgb(0x30, 255, 255, 255), Colors.Transparent,
                    Color.FromArgb(0x10, 255, 255, 255)),
                ["GlassTint"] = light ? Color.FromArgb(density, 239, 251, 252) : Color.FromArgb(density, 24, 20, 48),
                ["GlassActionTint"] = light ? Color.FromArgb(accent, 0, 119, 115) : Color.FromArgb(accent, 105, 69, 225),
                ["GlassFolderTint"] = Color.FromArgb(density, 35, 36, 60),
                ["GlassGripTint"] = light ? Color.FromArgb(0x28, 134, 232, 218) : Color.FromArgb(0x38, 201, 186, 255)
            };
        }

        private static Brush Rim(bool light)
        {
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(light ? (byte)0xEF : (byte)0x85, 255, 255, 255), 0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x36, 255, 150, 190), 0.31));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x20, 255, 255, 255), 0.57));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x63, 120, 205, 255), 1));
            brush.Freeze();
            return brush;
        }

        private static Brush Vertical(Color start, Color middle, Color end)
        {
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            brush.GradientStops.Add(new GradientStop(start, 0));
            brush.GradientStops.Add(new GradientStop(middle, 0.46));
            brush.GradientStops.Add(new GradientStop(end, 1));
            brush.Freeze();
            return brush;
        }

        private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);
    }
}
