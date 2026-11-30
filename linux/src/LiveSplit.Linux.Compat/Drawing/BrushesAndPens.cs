using System;
using System.Drawing.Drawing2D;
using System.Globalization;
using SkiaSharp;

namespace System.Drawing
{
    public abstract class Brush : ICloneable, IDisposable
    {
        public abstract object Clone();
        public virtual void Dispose() { }
        internal abstract void ApplyToPaint(SKPaint paint);
    }

    public sealed class SolidBrush : Brush
    {
        public Color Color { get; set; }

        public SolidBrush(Color color)
        {
            Color = color;
        }

        public override object Clone() => new SolidBrush(Color);

        internal override void ApplyToPaint(SKPaint paint)
        {
            paint.Shader = null;
            paint.Color = Color.ToSKColor();
        }
    }

    public sealed class TextureBrush : Brush
    {
        public Image Image { get; }
        public WrapMode WrapMode { get; set; }
        public Matrix Transform { get; set; } = new();

        public TextureBrush(Image bitmap, WrapMode wrapMode = WrapMode.Tile)
        {
            Image = bitmap;
            WrapMode = wrapMode;
        }

        public TextureBrush(Image image, RectangleF dstRect) : this(image) { }
        public TextureBrush(Image image, Rectangle dstRect) : this(image) { }

        public override object Clone() => new TextureBrush(Image, WrapMode);

        internal override void ApplyToPaint(SKPaint paint)
        {
            if (Image?.SkBitmap != null)
            {
                var tileX = WrapMode switch
                {
                    WrapMode.Clamp => SKShaderTileMode.Clamp,
                    WrapMode.TileFlipX or WrapMode.TileFlipXY => SKShaderTileMode.Mirror,
                    _ => SKShaderTileMode.Repeat
                };
                var tileY = WrapMode switch
                {
                    WrapMode.Clamp => SKShaderTileMode.Clamp,
                    WrapMode.TileFlipY or WrapMode.TileFlipXY => SKShaderTileMode.Mirror,
                    _ => SKShaderTileMode.Repeat
                };
                paint.Shader = SKShader.CreateBitmap(Image.SkBitmap, tileX, tileY);
            }
            else
            {
                paint.Color = SKColors.Transparent;
            }
        }
    }

    public sealed class Pen : ICloneable, IDisposable
    {
        public Color Color { get; set; }
        public Brush Brush { get; set; }
        public float Width { get; set; }
        public LineJoin LineJoin { get; set; } = LineJoin.Miter;
        public LineCap StartCap { get; set; } = LineCap.Flat;
        public LineCap EndCap { get; set; } = LineCap.Flat;
        public DashStyle DashStyle { get; set; } = DashStyle.Solid;
        public DashCap DashCap { get; set; } = DashCap.Flat;
        public float[] DashPattern { get; set; }
        public float DashOffset { get; set; }
        public float MiterLimit { get; set; } = 10f;
        public PenAlignment Alignment { get; set; } = PenAlignment.Center;

        public Pen(Color color, float width = 1f)
        {
            Color = color;
            Width = width;
        }

        public Pen(Brush brush, float width = 1f)
        {
            Brush = brush;
            Color = brush is SolidBrush sb ? sb.Color : Color.Black;
            Width = width;
        }

        internal void ApplyToPaint(SKPaint paint)
        {
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = Width <= 0 ? 1f : Width;
            paint.StrokeJoin = LineJoin switch
            {
                LineJoin.Round => SKStrokeJoin.Round,
                LineJoin.Bevel => SKStrokeJoin.Bevel,
                _ => SKStrokeJoin.Miter
            };
            paint.StrokeCap = StartCap switch
            {
                LineCap.Round => SKStrokeCap.Round,
                LineCap.Square => SKStrokeCap.Square,
                _ => SKStrokeCap.Butt
            };
            paint.StrokeMiter = MiterLimit;

            if (Brush != null)
            {
                Brush.ApplyToPaint(paint);
            }
            else
            {
                paint.Shader = null;
                paint.Color = Color.ToSKColor();
            }

            if (DashStyle != DashStyle.Solid)
            {
                float w = Math.Max(1f, Width);
                float[] intervals = DashStyle switch
                {
                    DashStyle.Dash => [3f * w, 1f * w],
                    DashStyle.Dot => [1f * w, 1f * w],
                    DashStyle.DashDot => [3f * w, 1f * w, 1f * w, 1f * w],
                    DashStyle.DashDotDot => [3f * w, 1f * w, 1f * w, 1f * w, 1f * w, 1f * w],
                    DashStyle.Custom when DashPattern != null && DashPattern.Length >= 2 => Array.ConvertAll(DashPattern, v => v * w),
                    _ => null
                };
                if (intervals != null)
                {
                    paint.PathEffect = SKPathEffect.CreateDash(intervals, DashOffset * w);
                }
            }
        }

        public object Clone() => new Pen(Color, Width)
        {
            Brush = Brush?.Clone() as Brush,
            LineJoin = LineJoin,
            StartCap = StartCap,
            EndCap = EndCap,
            DashStyle = DashStyle,
            DashCap = DashCap,
            DashPattern = DashPattern?.Clone() as float[],
            DashOffset = DashOffset,
            MiterLimit = MiterLimit,
            Alignment = Alignment
        };

        public void Dispose() { }
    }

    public static class Brushes
    {
        public static Brush Transparent => new SolidBrush(Color.Transparent);
        public static Brush Black => new SolidBrush(Color.Black);
        public static Brush White => new SolidBrush(Color.White);
        public static Brush Red => new SolidBrush(Color.Red);
        public static Brush Green => new SolidBrush(Color.Green);
        public static Brush Blue => new SolidBrush(Color.Blue);
        public static Brush Yellow => new SolidBrush(Color.Yellow);
        public static Brush Gray => new SolidBrush(Color.Gray);
        public static Brush DarkGray => new SolidBrush(Color.DarkGray);
        public static Brush LightGray => new SolidBrush(Color.LightGray);
    }

    public static class Pens
    {
        public static Pen Transparent => new(Color.Transparent);
        public static Pen Black => new(Color.Black);
        public static Pen White => new(Color.White);
        public static Pen Red => new(Color.Red);
        public static Pen Green => new(Color.Green);
        public static Pen Blue => new(Color.Blue);
        public static Pen Gray => new(Color.Gray);
    }

    public static class SystemBrushes
    {
        public static Brush Control => new SolidBrush(SystemColors.Control);
        public static Brush ControlText => new SolidBrush(SystemColors.ControlText);
        public static Brush Window => new SolidBrush(SystemColors.Window);
        public static Brush WindowText => new SolidBrush(SystemColors.WindowText);
        public static Brush Highlight => new SolidBrush(SystemColors.Highlight);
        public static Brush HighlightText => new SolidBrush(SystemColors.HighlightText);
    }

    public static class SystemPens
    {
        public static Pen ControlText => new(SystemColors.ControlText);
        public static Pen WindowText => new(SystemColors.WindowText);
        public static Pen ControlDark => new(SystemColors.ControlDark);
    }

    public static class ColorTranslator
    {
        public static Color FromHtml(string htmlColor)
        {
            if (string.IsNullOrWhiteSpace(htmlColor))
            {
                return Color.Empty;
            }

            htmlColor = htmlColor.Trim();
            if (htmlColor.StartsWith('#'))
            {
                string hex = htmlColor[1..];
                if (hex.Length == 6 && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
                {
                    return Color.FromArgb(unchecked((int)(0xFF000000 | (uint)rgb)));
                }
                if (hex.Length == 8 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint argb))
                {
                    return Color.FromArgb(unchecked((int)argb));
                }
                if (hex.Length == 3)
                {
                    int r = Convert.ToInt32(new string(hex[0], 2), 16);
                    int g = Convert.ToInt32(new string(hex[1], 2), 16);
                    int b = Convert.ToInt32(new string(hex[2], 2), 16);
                    return Color.FromArgb(255, r, g, b);
                }
            }

            return Color.FromName(htmlColor);
        }

        public static string ToHtml(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        public static int ToWin32(Color c) => c.R | (c.G << 8) | (c.B << 16);
        public static Color FromWin32(int win32Color) => Color.FromArgb(255, win32Color & 0xFF, (win32Color >> 8) & 0xFF, (win32Color >> 16) & 0xFF);
    }

    internal static class SkiaDrawingExtensions
    {
        public static SKColor ToSKColor(this Color c) => new(c.R, c.G, c.B, c.A);
        public static SKRect ToSKRect(this RectangleF r) => new(r.Left, r.Top, r.Right, r.Bottom);
        public static SKRect ToSKRect(this Rectangle r) => new(r.Left, r.Top, r.Right, r.Bottom);
        public static SKPoint ToSKPoint(this PointF p) => new(p.X, p.Y);
        public static SKPoint ToSKPoint(this Point p) => new(p.X, p.Y);
    }
}

namespace System.Drawing.Drawing2D
{
    public sealed class ColorBlend
    {
        public Color[] Colors { get; set; }
        public float[] Positions { get; set; }

        public ColorBlend() : this(1) { }
        public ColorBlend(int count)
        {
            Colors = new Color[count];
            Positions = new float[count];
        }
    }

    public sealed class Blend
    {
        public float[] Factors { get; set; }
        public float[] Positions { get; set; }

        public Blend() : this(1) { }
        public Blend(int count)
        {
            Factors = new float[count];
            Positions = new float[count];
        }
    }

    public sealed class LinearGradientBrush : Brush
    {
        public PointF StartPoint { get; }
        public PointF EndPoint { get; }
        public RectangleF Rectangle { get; }
        public Color[] LinearColors { get; set; }
        public ColorBlend InterpolationColors { get; set; }
        public Blend Blend { get; set; }
        public WrapMode WrapMode { get; set; } = WrapMode.Tile;
        public bool GammaCorrection { get; set; }
        public Matrix Transform { get; set; } = new();

        public LinearGradientBrush(PointF point1, PointF point2, Color color1, Color color2)
        {
            StartPoint = point1;
            EndPoint = point2;
            Rectangle = RectangleF.FromLTRB(
                Math.Min(point1.X, point2.X),
                Math.Min(point1.Y, point2.Y),
                Math.Max(point1.X, point2.X),
                Math.Max(point1.Y, point2.Y));
            LinearColors = [color1, color2];
        }

        public LinearGradientBrush(Point point1, Point point2, Color color1, Color color2)
            : this(new PointF(point1.X, point1.Y), new PointF(point2.X, point2.Y), color1, color2) { }

        public LinearGradientBrush(RectangleF rect, Color color1, Color color2, LinearGradientMode mode)
        {
            Rectangle = rect;
            LinearColors = [color1, color2];
            (StartPoint, EndPoint) = mode switch
            {
                LinearGradientMode.Horizontal => (new PointF(rect.Left, rect.Top), new PointF(rect.Right, rect.Top)),
                LinearGradientMode.Vertical => (new PointF(rect.Left, rect.Top), new PointF(rect.Left, rect.Bottom)),
                LinearGradientMode.ForwardDiagonal => (new PointF(rect.Left, rect.Top), new PointF(rect.Right, rect.Bottom)),
                LinearGradientMode.BackwardDiagonal => (new PointF(rect.Right, rect.Top), new PointF(rect.Left, rect.Bottom)),
                _ => (new PointF(rect.Left, rect.Top), new PointF(rect.Right, rect.Top))
            };
        }

        public LinearGradientBrush(Rectangle rect, Color color1, Color color2, LinearGradientMode mode)
            : this(new RectangleF(rect.X, rect.Y, rect.Width, rect.Height), color1, color2, mode) { }

        public LinearGradientBrush(RectangleF rect, Color color1, Color color2, float angle, bool isAngleScaleable = false)
        {
            Rectangle = rect;
            LinearColors = [color1, color2];
            double rad = angle * Math.PI / 180.0;
            float cx = rect.X + (rect.Width / 2f);
            float cy = rect.Y + (rect.Height / 2f);
            float dx = (float)(Math.Cos(rad) * rect.Width / 2.0);
            float dy = (float)(Math.Sin(rad) * rect.Height / 2.0);
            StartPoint = new PointF(cx - dx, cy - dy);
            EndPoint = new PointF(cx + dx, cy + dy);
        }

        public LinearGradientBrush(Rectangle rect, Color color1, Color color2, float angle, bool isAngleScaleable = false)
            : this(new RectangleF(rect.X, rect.Y, rect.Width, rect.Height), color1, color2, angle, isAngleScaleable) { }

        public void SetBlendTriangularShape(float focus, float scale = 1f) { }
        public void SetSigmaBellShape(float focus, float scale = 1f) { }

        public override object Clone() => new LinearGradientBrush(StartPoint, EndPoint, LinearColors[0], LinearColors[1])
        {
            InterpolationColors = InterpolationColors,
            WrapMode = WrapMode,
            GammaCorrection = GammaCorrection
        };

        internal override void ApplyToPaint(SKPaint paint)
        {
            SKColor[] colors;
            float[] positions;

            if (InterpolationColors?.Colors != null && InterpolationColors.Colors.Length >= 2)
            {
                colors = Array.ConvertAll(InterpolationColors.Colors, c => c.ToSKColor());
                positions = InterpolationColors.Positions;
            }
            else
            {
                colors = [LinearColors[0].ToSKColor(), LinearColors[1].ToSKColor()];
                positions = [0f, 1f];
            }

            var tile = WrapMode switch
            {
                WrapMode.Clamp => SKShaderTileMode.Clamp,
                WrapMode.TileFlipX or WrapMode.TileFlipY or WrapMode.TileFlipXY => SKShaderTileMode.Mirror,
                _ => SKShaderTileMode.Clamp
            };

            paint.Color = SKColors.White;
            paint.Shader = SKShader.CreateLinearGradient(
                StartPoint.ToSKPoint(),
                EndPoint.ToSKPoint(),
                colors,
                positions,
                tile);
        }
    }

    public sealed class HatchBrush : Brush
    {
        public HatchStyle HatchStyle { get; }
        public Color ForegroundColor { get; }
        public Color BackgroundColor { get; }

        public HatchBrush(HatchStyle hatchstyle, Color foreColor, Color backColor = default)
        {
            HatchStyle = hatchstyle;
            ForegroundColor = foreColor;
            BackgroundColor = backColor;
        }

        public override object Clone() => new HatchBrush(HatchStyle, ForegroundColor, BackgroundColor);

        internal override void ApplyToPaint(SKPaint paint)
        {
            paint.Shader = null;
            paint.Color = ForegroundColor.ToSKColor();
        }
    }
}
