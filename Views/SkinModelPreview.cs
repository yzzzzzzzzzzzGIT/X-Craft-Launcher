using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using XCraft.Core;

namespace XCraft.Views
{
    public sealed class SkinModelPreview : Border
    {
        private const int TargetAtlasWidth = 512;
        private readonly ModelVisual3D _character = new ModelVisual3D();
        private readonly AxisAngleRotation3D _yaw = new AxisAngleRotation3D(new Vector3D(0, 1, 0), -25);
        private readonly AxisAngleRotation3D _pitch = new AxisAngleRotation3D(new Vector3D(1, 0, 0), 8);
        private SkinPreview _skin;
        private Point _lastDrag;

        public SkinModelPreview()
        {
            Background = Brushes.Transparent;
            Focusable = true;
            Cursor = Cursors.Hand;
            ClipToBounds = true;
            var viewport = new Viewport3D
            {
                IsHitTestVisible = false,
                Camera = new OrthographicCamera(new Point3D(0, 0, 50), new Vector3D(0, 0, -1), new Vector3D(0, 1, 0), 22)
            };
            var lights = new Model3DGroup();
            lights.Children.Add(new AmbientLight(Color.FromRgb(192, 192, 192)));
            lights.Children.Add(new DirectionalLight(Color.FromRgb(63, 63, 63), new Vector3D(-0.6, -0.8, -1)));
            viewport.Children.Add(new ModelVisual3D { Content = lights });
            var rotation = new Transform3DGroup();
            rotation.Children.Add(new RotateTransform3D(_yaw));
            rotation.Children.Add(new RotateTransform3D(_pitch));
            _character.Transform = rotation;
            viewport.Children.Add(_character);
            Child = viewport;
        }

        internal void SetSkin(SkinPreview skin)
        {
            if (_skin == skin) return;
            _character.Content = BuildModel(skin);
            _skin = skin;
        }

        private static Model3DGroup BuildModel(SkinPreview skin)
        {
            var atlas = UpscaleAtlas(skin.Texture);
            bool modern = atlas.PixelHeight == atlas.PixelWidth;
            int arm = skin.Slim ? 3 : 4;
            var model = new Model3DGroup();

            // Each box uses the six-face Minecraft UV layout starting at its atlas origin.
            AddBox(model, atlas, -4, 8, 8, 8, 8, 0, 0);
            AddBox(model, atlas, -4, -4, 8, 12, 4, 16, 16);
            AddBox(model, atlas, -4 - arm, -4, arm, 12, 4, 40, 16);
            AddBox(model, atlas, 4, -4, arm, 12, 4, modern ? 32 : 40, modern ? 48 : 16, mirror: !modern);
            AddBox(model, atlas, -4, -16, 4, 12, 4, 0, 16);
            AddBox(model, atlas, 0, -16, 4, 12, 4, modern ? 16 : 0, modern ? 48 : 16, mirror: !modern);

            AddBox(model, atlas, -4, 8, 8, 8, 8, 32, 0, inflate: 0.5);
            if (modern)
            {
                AddBox(model, atlas, -4, -4, 8, 12, 4, 16, 32, inflate: 0.24);
                AddBox(model, atlas, -4 - arm, -4, arm, 12, 4, 40, 32, inflate: 0.27);
                AddBox(model, atlas, 4, -4, arm, 12, 4, 48, 48, inflate: 0.27);
                AddBox(model, atlas, -4, -16, 4, 12, 4, 0, 32, inflate: 0.24);
                AddBox(model, atlas, 0, -16, 4, 12, 4, 0, 48, inflate: 0.24);
            }
            model.Freeze();
            return model;
        }

        private static BitmapSource UpscaleAtlas(BitmapSource texture)
        {
            // Replicate texels before WPF samples the 3D material so pixel edges stay sharp.
            int factor = TargetAtlasWidth / texture.PixelWidth;
            if (factor == 1) return texture;
            int width = texture.PixelWidth * factor;
            int stride = texture.PixelWidth * 4;
            int height = texture.PixelHeight * factor;
            int atlasStride = width * 4;
            var source = new byte[stride * texture.PixelHeight];
            var pixels = new byte[atlasStride * height];
            texture.CopyPixels(source, stride, 0);
            for (int y = 0; y < texture.PixelHeight; y++)
            {
                int row = y * factor * atlasStride;
                for (int x = 0; x < width; x++)
                    Buffer.BlockCopy(source, y * stride + (x / factor) * 4, pixels, row + x * 4, 4);
                for (int repeat = 1; repeat < factor; repeat++)
                    Buffer.BlockCopy(pixels, row, pixels, row + repeat * atlasStride, atlasStride);
            }
            return BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, atlasStride);
        }

        private static void AddBox(Model3DGroup model, BitmapSource atlas, double left, double bottom,
            int width, int height, int depth, int u, int v, double inflate = 0, bool mirror = false)
        {
            double right = left + width + inflate;
            double top = bottom + height + inflate;
            double front = depth / 2.0 + inflate;
            left -= inflate;
            bottom -= inflate;
            double back = -front;
            var lbf = new Point3D(left, bottom, front);
            var rbf = new Point3D(right, bottom, front);
            var rtf = new Point3D(right, top, front);
            var ltf = new Point3D(left, top, front);
            var lbb = new Point3D(left, bottom, back);
            var rbb = new Point3D(right, bottom, back);
            var rtb = new Point3D(right, top, back);
            var ltb = new Point3D(left, top, back);
            void Face(Point3D a, Point3D b, Point3D c, Point3D d, int x, int y, int w, int h, bool flipVertical = false)
            {
                int scale = atlas.PixelWidth / 64;
                var bitmap = new CroppedBitmap(atlas, new Int32Rect(x * scale, y * scale, w * scale, h * scale));
                int u0 = mirror ? 1 : 0;
                int u1 = 1 - u0;
                int v0 = flipVertical ? 1 : 0;
                int v1 = 1 - v0;
                var mesh = new MeshGeometry3D
                {
                    Positions = new Point3DCollection { a, b, c, d },
                    TextureCoordinates = new PointCollection
                    {
                        new Point(u0, v1), new Point(u1, v1), new Point(u1, v0), new Point(u0, v0)
                    },
                    TriangleIndices = new Int32Collection { 0, 1, 2, 0, 2, 3 }
                };
                model.Children.Add(new GeometryModel3D(mesh, new DiffuseMaterial(new ImageBrush(bitmap))));
            }

            Face(lbf, rbf, rtf, ltf, u + depth, v + depth, width, height);
            Face(rbb, lbb, ltb, rtb, u + 2 * depth + width, v + depth, width, height);
            Face(lbb, lbf, ltf, ltb, mirror ? u + depth + width : u, v + depth, depth, height);
            Face(rbf, rbb, rtb, rtf, mirror ? u : u + depth + width, v + depth, depth, height);
            Face(ltf, rtf, rtb, ltb, u + depth, v, width, depth);
            Face(lbb, rbb, rbf, lbf, u + depth + width, v, width, depth, flipVertical: true);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            if (e.ClickCount == 2)
            {
                _yaw.Angle = -25;
                _pitch.Angle = 8;
            }
            else
            {
                _lastDrag = e.GetPosition(this);
                CaptureMouse();
            }
            e.Handled = true;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!IsMouseCaptured) return;
            ReleaseMouseCapture();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!IsMouseCaptured) return;
            Point current = e.GetPosition(this);
            Rotate((current.X - _lastDrag.X) * 2.5, (current.Y - _lastDrag.Y) * 1.2);
            _lastDrag = current;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            switch (e.Key)
            {
                case Key.Left: Rotate(-15, 0); break;
                case Key.Right: Rotate(15, 0); break;
                case Key.Up: Rotate(0, -10); break;
                case Key.Down: Rotate(0, 10); break;
                default: return;
            }
            e.Handled = true;
        }

        private void Rotate(double yaw, double pitch)
        {
            _yaw.Angle = (_yaw.Angle + yaw) % 360;
            _pitch.Angle = Math.Max(-35, Math.Min(35, _pitch.Angle + pitch));
        }
    }
}
