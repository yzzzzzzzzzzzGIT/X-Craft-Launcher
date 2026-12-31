using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace XCraft.Themes
{
    internal sealed class LiquidBackdropEffect : ShaderEffect
    {
        private static readonly PixelShader Shader = new PixelShader
        {
            UriSource = new Uri("pack://application:,,,/Themes/LiquidBackdrop.ps")
        };

        private static readonly DependencyProperty InputProperty =
            RegisterPixelShaderSamplerProperty("Input", typeof(LiquidBackdropEffect), 0, SamplingMode.Bilinear);

        internal static readonly DependencyProperty RadiusProperty =
            DependencyProperty.Register("Radius", typeof(Point), typeof(LiquidBackdropEffect),
                new UIPropertyMetadata(new Point(0.01, 0.01), PixelShaderConstantCallback(0)));

        public LiquidBackdropEffect()
        {
            PixelShader = Shader;
            UpdateShaderValue(InputProperty);
            UpdateShaderValue(RadiusProperty);
        }

        internal void Resize(double width, double height) =>
            SetValue(RadiusProperty, new Point(4 / Math.Max(1, width), 4 / Math.Max(1, height)));
    }

    internal static class LiquidGlass
    {
        // Port of ZenithPC Pre 1.1.0.3's liquid-mode surface, sheen and warm/cool edges.
        internal static ResourceDictionary CreatePalette(bool light)
        {
            Color surface = light ? Color.FromRgb(248, 255, 254) : Color.FromRgb(28, 23, 48);
            Color start = WithAlpha(surface, (byte)(light ? 0xA0 : 0xA8));
            Color middle = WithAlpha(surface, (byte)(light ? 0x61 : 0x78));
            Color end = WithAlpha(surface, (byte)(light ? 0x82 : 0x8C));
            var palette = new ResourceDictionary
            {
                ["CardBrush"] = Vertical(start, middle, end),
                ["SidebarBrush"] = Vertical(WithAlpha(surface, 0xDA), WithAlpha(surface, 0xA0), WithAlpha(surface, 0xBD)),
                ["ControlBrush"] = Vertical(WithAlpha(surface, 0xD9), WithAlpha(surface, 0x90), WithAlpha(surface, 0xA8)),
                ["InputBrush"] = Vertical(WithAlpha(surface, 0xD6), WithAlpha(surface, 0xAD), WithAlpha(surface, 0xC0)),
                ["CardLineBrush"] = Rim(light),
                ["CardCornerRadius"] = new CornerRadius(24),
                ["ButtonCornerRadius"] = new CornerRadius(18),
                ["ButtonSheen"] = Vertical(Color.FromArgb(0x30, 255, 255, 255), Colors.Transparent,
                    Color.FromArgb(0x10, 255, 255, 255))
            };
            return palette;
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
