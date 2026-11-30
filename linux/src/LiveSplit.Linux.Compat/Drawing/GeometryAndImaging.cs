using System;
using System.Collections.Generic;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace System.Drawing.Drawing2D
{
    public sealed class Matrix : IDisposable
    {
        // GDI+ 3x2 affine matrix: [m11, m12, m21, m22, dx, dy]
        // Row-vector multiplication: x' = x*m11 + y*m21 + dx; y' = x*m12 + y*m22 + dy
        private float _m11, _m12, _m21, _m22, _dx, _dy;

        public Matrix()
        {
            _m11 = 1f; _m12 = 0f;
            _m21 = 0f; _m22 = 1f;
            _dx = 0f;  _dy = 0f;
        }

        public Matrix(float m11, float m12, float m21, float m22, float dx, float dy)
        {
            _m11 = m11; _m12 = m12;
            _m21 = m21; _m22 = m22;
            _dx = dx;   _dy = dy;
        }

        public float[] Elements => [_m11, _m12, _m21, _m22, _dx, _dy];
        public float OffsetX => _dx;
        public float OffsetY => _dy;
        public bool IsIdentity =>
            Math.Abs(_m11 - 1f) < 1e-6f && Math.Abs(_m12) < 1e-6f &&
            Math.Abs(_m21) < 1e-6f && Math.Abs(_m22 - 1f) < 1e-6f &&
            Math.Abs(_dx) < 1e-6f && Math.Abs(_dy) < 1e-6f;

        public bool IsInvertible => Math.Abs((_m11 * _m22) - (_m12 * _m21)) > 1e-9f;

        internal SKMatrix ToSKMatrix() => new()
        {
            ScaleX = _m11,
            SkewY = _m12,
            SkewX = _m21,
            ScaleY = _m22,
            TransX = _dx,
            TransY = _dy,
            Persp0 = 0f,
            Persp1 = 0f,
            Persp2 = 1f
        };

        internal static Matrix FromSKMatrix(SKMatrix m) => new(m.ScaleX, m.SkewY, m.SkewX, m.ScaleY, m.TransX, m.TransY);

        public void Reset()
        {
            _m11 = 1f; _m12 = 0f;
            _m21 = 0f; _m22 = 1f;
            _dx = 0f;  _dy = 0f;
        }

        public Matrix Clone() => new(_m11, _m12, _m21, _m22, _dx, _dy);

        public void Multiply(Matrix matrix, MatrixOrder order = MatrixOrder.Prepend)
        {
            if (matrix == null) return;
            float a11, a12, a21, a22, adx, ady;
            float b11, b12, b21, b22, bdx, bdy;

            if (order == MatrixOrder.Prepend)
            {
                // this = matrix * this (row-vector convention)
                a11 = matrix._m11; a12 = matrix._m12; a21 = matrix._m21; a22 = matrix._m22; adx = matrix._dx; ady = matrix._dy;
                b11 = _m11; b12 = _m12; b21 = _m21; b22 = _m22; bdx = _dx; bdy = _dy;
            }
            else
            {
                // this = this * matrix
                a11 = _m11; a12 = _m12; a21 = _m21; a22 = _m22; adx = _dx; ady = _dy;
                b11 = matrix._m11; b12 = matrix._m12; b21 = matrix._m21; b22 = matrix._m22; bdx = matrix._dx; bdy = matrix._dy;
            }

            _m11 = (a11 * b11) + (a12 * b21);
            _m12 = (a11 * b12) + (a12 * b22);
            _m21 = (a21 * b11) + (a22 * b21);
            _m22 = (a21 * b12) + (a22 * b22);
            _dx = (adx * b11) + (ady * b21) + bdx;
            _dy = (adx * b12) + (ady * b22) + bdy;
        }

        public void Translate(float offsetX, float offsetY, MatrixOrder order = MatrixOrder.Prepend)
        {
            Multiply(new Matrix(1f, 0f, 0f, 1f, offsetX, offsetY), order);
        }

        public void Scale(float scaleX, float scaleY, MatrixOrder order = MatrixOrder.Prepend)
        {
            Multiply(new Matrix(scaleX, 0f, 0f, scaleY, 0f, 0f), order);
        }

        public void Rotate(float angle, MatrixOrder order = MatrixOrder.Prepend)
        {
            double rad = angle * Math.PI / 180.0;
            float cos = (float)Math.Cos(rad);
            float sin = (float)Math.Sin(rad);
            Multiply(new Matrix(cos, sin, -sin, cos, 0f, 0f), order);
        }

        public void RotateAt(float angle, PointF point, MatrixOrder order = MatrixOrder.Prepend)
        {
            var m = new Matrix();
            m.Translate(-point.X, -point.Y, MatrixOrder.Append);
            m.Rotate(angle, MatrixOrder.Append);
            m.Translate(point.X, point.Y, MatrixOrder.Append);
            Multiply(m, order);
        }

        public void Shear(float shearX, float shearY, MatrixOrder order = MatrixOrder.Prepend)
        {
            Multiply(new Matrix(1f, shearY, shearX, 1f, 0f, 0f), order);
        }

        public void Invert()
        {
            float det = (_m11 * _m22) - (_m12 * _m21);
            if (Math.Abs(det) < 1e-9f) return;
            float inv = 1f / det;
            float nm11 = _m22 * inv;
            float nm12 = -_m12 * inv;
            float nm21 = -_m21 * inv;
            float nm22 = _m11 * inv;
            float ndx = ((_m21 * _dy) - (_m22 * _dx)) * inv;
            float ndy = ((_m12 * _dx) - (_m11 * _dy)) * inv;
            _m11 = nm11; _m12 = nm12; _m21 = nm21; _m22 = nm22; _dx = ndx; _dy = ndy;
        }

        public void TransformPoints(PointF[] pts)
        {
            if (pts == null) return;
            for (int i = 0; i < pts.Length; i++)
            {
                float x = pts[i].X;
                float y = pts[i].Y;
                pts[i] = new PointF((x * _m11) + (y * _m21) + _dx, (x * _m12) + (y * _m22) + _dy);
            }
        }

        public void TransformPoints(Point[] pts)
        {
            if (pts == null) return;
            for (int i = 0; i < pts.Length; i++)
            {
                float x = pts[i].X;
                float y = pts[i].Y;
                pts[i] = new Point((int)Math.Round((x * _m11) + (y * _m21) + _dx), (int)Math.Round((x * _m12) + (y * _m22) + _dy));
            }
        }

        public void TransformVectors(PointF[] pts)
        {
            if (pts == null) return;
            for (int i = 0; i < pts.Length; i++)
            {
                float x = pts[i].X;
                float y = pts[i].Y;
                pts[i] = new PointF((x * _m11) + (y * _m21), (x * _m12) + (y * _m22));
            }
        }

        public void Dispose() { }
    }

    public sealed class GraphicsPath : ICloneable, IDisposable
    {
        internal SKPath SkPath { get; private set; }
        public FillMode FillMode { get; set; }

        public GraphicsPath(FillMode fillMode = FillMode.Alternate)
        {
            FillMode = fillMode;
            SkPath = new SKPath
            {
                FillType = fillMode == FillMode.Winding ? SKPathFillType.Winding : SKPathFillType.EvenOdd
            };
        }

        public void Reset()
        {
            SkPath.Reset();
            SkPath.FillType = FillMode == FillMode.Winding ? SKPathFillType.Winding : SKPathFillType.EvenOdd;
        }

        public void StartFigure() { }
        public void CloseFigure() => SkPath.Close();
        public void CloseAllFigures() => SkPath.Close();

        public void AddLine(float x1, float y1, float x2, float y2)
        {
            SkPath.MoveTo(x1, y1);
            SkPath.LineTo(x2, y2);
        }

        public void AddLine(PointF pt1, PointF pt2) => AddLine(pt1.X, pt1.Y, pt2.X, pt2.Y);

        public void AddLines(PointF[] points)
        {
            if (points == null || points.Length == 0) return;
            SkPath.MoveTo(points[0].X, points[0].Y);
            for (int i = 1; i < points.Length; i++)
                SkPath.LineTo(points[i].X, points[i].Y);
        }

        public void AddRectangle(RectangleF rect) => SkPath.AddRect(rect.ToSKRect());
        public void AddRectangle(Rectangle rect) => SkPath.AddRect(rect.ToSKRect());
        public void AddEllipse(RectangleF rect) => SkPath.AddOval(rect.ToSKRect());
        public void AddEllipse(float x, float y, float width, float height) => SkPath.AddOval(new SKRect(x, y, x + width, y + height));

        public void AddPolygon(PointF[] points)
        {
            if (points == null || points.Length == 0) return;
            SkPath.AddPoly(Array.ConvertAll(points, p => p.ToSKPoint()), true);
        }

        public void AddArc(RectangleF rect, float startAngle, float sweepAngle) =>
            SkPath.AddArc(rect.ToSKRect(), startAngle, sweepAngle);

        public void AddArc(float x, float y, float width, float height, float startAngle, float sweepAngle) =>
            SkPath.AddArc(new SKRect(x, y, x + width, y + height), startAngle, sweepAngle);

        public void AddBezier(PointF pt1, PointF pt2, PointF pt3, PointF pt4)
        {
            SkPath.MoveTo(pt1.X, pt1.Y);
            SkPath.CubicTo(pt2.X, pt2.Y, pt3.X, pt3.Y, pt4.X, pt4.Y);
        }

        public void AddString(string s, FontFamily family, int style, float emSize, PointF origin, StringFormat format)
        {
            AddString(s, family, style, emSize, new RectangleF(origin.X, origin.Y, float.MaxValue / 4f, float.MaxValue / 4f), format);
        }

        public void AddString(string s, FontFamily family, int style, float emSize, RectangleF layoutRect, StringFormat format)
        {
            if (string.IsNullOrEmpty(s)) return;

            var fontStyle = (FontStyle)style;
            var typeface = LinuxFontResolver.Resolve(family?.Name ?? "Sans", fontStyle);
            using var paint = new SKPaint
            {
                Typeface = typeface,
                TextSize = emSize,
                IsAntialias = true
            };

            string text = Graphics.PrepareTextForLayout(s, paint, layoutRect.Width, format);
            var (drawX, drawY) = Graphics.ComputeTextOrigin(text, paint, layoutRect, format);

            using var textPath = paint.GetTextPath(text, drawX, drawY);
            if (textPath != null)
            {
                SkPath.AddPath(textPath);
            }
        }

        public void AddString(string s, FontFamily family, int style, float emSize, Rectangle layoutRect, StringFormat format) =>
            AddString(s, family, style, emSize, new RectangleF(layoutRect.X, layoutRect.Y, layoutRect.Width, layoutRect.Height), format);

        public void AddPath(GraphicsPath addingPath, bool connect)
        {
            if (addingPath?.SkPath != null)
            {
                SkPath.AddPath(addingPath.SkPath, connect ? SKPathAddMode.Extend : SKPathAddMode.Append);
            }
        }

        public void Transform(Matrix matrix)
        {
            if (matrix != null)
            {
                SkPath.Transform(matrix.ToSKMatrix());
            }
        }

        public RectangleF GetBounds()
        {
            SKRect b = SkPath.Bounds;
            return new RectangleF(b.Left, b.Top, b.Width, b.Height);
        }

        public object Clone()
        {
            var copy = new GraphicsPath(FillMode);
            copy.SkPath.AddPath(SkPath);
            return copy;
        }

        public void Dispose()
        {
            SkPath?.Dispose();
            SkPath = null;
        }
    }
}

namespace System.Drawing
{
    public sealed class Region : IDisposable
    {
        internal bool IsInfiniteRegion { get; private set; }
        internal bool IsEmptyRegion { get; private set; }
        internal RectangleF Bounds { get; private set; }

        public Region()
        {
            IsInfiniteRegion = true;
            IsEmptyRegion = false;
            Bounds = new RectangleF(-1e7f, -1e7f, 2e7f, 2e7f);
        }

        public Region(RectangleF rect)
        {
            IsInfiniteRegion = false;
            IsEmptyRegion = rect.Width <= 0 || rect.Height <= 0;
            Bounds = rect;
        }

        public Region(Rectangle rect) : this(new RectangleF(rect.X, rect.Y, rect.Width, rect.Height)) { }

        public Region(GraphicsPath path)
        {
            IsInfiniteRegion = false;
            Bounds = path?.GetBounds() ?? RectangleF.Empty;
            IsEmptyRegion = Bounds.Width <= 0 || Bounds.Height <= 0;
        }

        public Region Clone()
        {
            if (IsInfiniteRegion) return new Region();
            if (IsEmptyRegion)
            {
                var r = new Region();
                r.MakeEmpty();
                return r;
            }
            return new Region(Bounds);
        }

        public void MakeInfinite()
        {
            IsInfiniteRegion = true;
            IsEmptyRegion = false;
            Bounds = new RectangleF(-1e7f, -1e7f, 2e7f, 2e7f);
        }

        public void MakeEmpty()
        {
            IsInfiniteRegion = false;
            IsEmptyRegion = true;
            Bounds = RectangleF.Empty;
        }

        public void Intersect(RectangleF rect)
        {
            if (IsEmptyRegion) return;
            if (IsInfiniteRegion)
            {
                IsInfiniteRegion = false;
                Bounds = rect;
                IsEmptyRegion = rect.Width <= 0 || rect.Height <= 0;
                return;
            }

            RectangleF inter = RectangleF.Intersect(Bounds, rect);
            Bounds = inter;
            IsEmptyRegion = inter.Width <= 0 || inter.Height <= 0;
        }

        public void Intersect(Region region)
        {
            if (region == null || region.IsInfiniteRegion) return;
            if (region.IsEmptyRegion) { MakeEmpty(); return; }
            Intersect(region.Bounds);
        }

        public void Union(RectangleF rect)
        {
            if (IsInfiniteRegion) return;
            if (IsEmptyRegion)
            {
                Bounds = rect;
                IsEmptyRegion = rect.Width <= 0 || rect.Height <= 0;
                return;
            }
            Bounds = RectangleF.Union(Bounds, rect);
        }

        public bool IsInfinite(Graphics g) => IsInfiniteRegion;
        public bool IsEmpty(Graphics g) => IsEmptyRegion;

        public bool IsVisible(RectangleF rect)
        {
            if (IsEmptyRegion) return false;
            if (IsInfiniteRegion) return true;
            return Bounds.IntersectsWith(rect);
        }

        public bool IsVisible(Rectangle rect) => IsVisible(new RectangleF(rect.X, rect.Y, rect.Width, rect.Height));
        public bool IsVisible(float x, float y, float width, float height) => IsVisible(new RectangleF(x, y, width, height));
        public bool IsVisible(PointF point) => IsEmptyRegion ? false : (IsInfiniteRegion || Bounds.Contains(point));
        public RectangleF GetBounds(Graphics g) => Bounds;

        public void Dispose() { }
    }

    public abstract class Image : ICloneable, IDisposable
    {
        internal SKBitmap SkBitmap { get; set; }

        public int Width => SkBitmap?.Width ?? 0;
        public int Height => SkBitmap?.Height ?? 0;
        public Size Size => new(Width, Height);
        public float HorizontalResolution => 96f;
        public float VerticalResolution => 96f;
        public PixelFormat PixelFormat => PixelFormat.Format32bppArgb;
        public ImageFormat RawFormat { get; protected set; } = ImageFormat.Png;
        public object Tag { get; set; }
        public Guid[] FrameDimensionsList => [FrameDimension.Time.Guid];
        public int GetFrameCount(FrameDimension dimension) => 1;

        public static Image FromFile(string filename)
        {
            byte[] bytes = File.ReadAllBytes(filename);
            return FromBytes(bytes);
        }

        public static Image FromStream(Stream stream, bool useEmbeddedColorManagement = false, bool validateImageData = true)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            using var ms = new MemoryStream();
            if (stream.CanSeek) stream.Position = 0;
            stream.CopyTo(ms);
            return FromBytes(ms.ToArray());
        }

        internal static Bitmap FromBytes(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
            {
                throw new ArgumentException("Empty image data.");
            }

            // Handle ICO files by extracting PNG or BMP payload if Skia fails directly
            SKBitmap decoded = SKBitmap.Decode(bytes);
            if (decoded == null && bytes.Length >= 6 && bytes[0] == 0 && bytes[1] == 0 && (bytes[2] == 1 || bytes[2] == 2) && bytes[3] == 0)
            {
                decoded = TryDecodeIco(bytes);
            }

            if (decoded == null)
            {
                throw new ArgumentException("Unable to decode image data.");
            }

            if (decoded.ColorType != SKColorType.Bgra8888)
            {
                var bgra = new SKBitmap(new SKImageInfo(decoded.Width, decoded.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
                using (var canvas = new SKCanvas(bgra))
                {
                    canvas.Clear(SKColors.Transparent);
                    canvas.DrawBitmap(decoded, 0, 0);
                }
                decoded.Dispose();
                decoded = bgra;
            }

            return new Bitmap(decoded);
        }

        private static SKBitmap TryDecodeIco(byte[] ico)
        {
            try
            {
                int count = BitConverter.ToUInt16(ico, 4);
                int bestOffset = -1, bestSize = -1, bestDim = -1;
                for (int i = 0; i < count; i++)
                {
                    int entry = 6 + (i * 16);
                    if (entry + 16 > ico.Length) break;
                    int w = ico[entry] == 0 ? 256 : ico[entry];
                    int h = ico[entry + 1] == 0 ? 256 : ico[entry + 1];
                    int size = BitConverter.ToInt32(ico, entry + 8);
                    int offset = BitConverter.ToInt32(ico, entry + 12);
                    if (offset >= 0 && offset + size <= ico.Length && w * h > bestDim)
                    {
                        bestDim = w * h;
                        bestOffset = offset;
                        bestSize = size;
                    }
                }

                if (bestOffset >= 0 && bestSize > 8)
                {
                    // Check PNG header
                    if (ico[bestOffset] == 0x89 && ico[bestOffset + 1] == 0x50 && ico[bestOffset + 2] == 0x4E && ico[bestOffset + 3] == 0x47)
                    {
                        var span = new byte[bestSize];
                        Buffer.BlockCopy(ico, bestOffset, span, 0, bestSize);
                        return SKBitmap.Decode(span);
                    }
                }
            }
            catch { }
            return null;
        }

        public void Save(string filename, ImageFormat format = null)
        {
            using var fs = File.Create(filename);
            Save(fs, format ?? GuessFormat(filename));
        }

        public void Save(Stream stream, ImageFormat format)
        {
            if (SkBitmap == null) return;
            var enc = format == ImageFormat.Jpeg ? SKEncodedImageFormat.Jpeg
                : format == ImageFormat.Webp ? SKEncodedImageFormat.Webp
                : format == ImageFormat.Gif ? SKEncodedImageFormat.Gif
                : SKEncodedImageFormat.Png;
            using var image = SKImage.FromBitmap(SkBitmap);
            using var data = image.Encode(enc, 95);
            data.SaveTo(stream);
        }

        internal byte[] ToPngBytes()
        {
            using var ms = new MemoryStream();
            Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }

        private static ImageFormat GuessFormat(string path)
        {
            string ext = Path.GetExtension(path)?.ToLowerInvariant();
            return ext switch
            {
                ".jpg" or ".jpeg" => ImageFormat.Jpeg,
                ".gif" => ImageFormat.Gif,
                ".bmp" => ImageFormat.Bmp,
                ".webp" => ImageFormat.Webp,
                _ => ImageFormat.Png
            };
        }

        public void RotateFlip(RotateFlipType rotateFlipType) { }

        public abstract object Clone();

        public virtual void Dispose()
        {
            SkBitmap?.Dispose();
            SkBitmap = null;
        }
    }

    public sealed class Bitmap : Image
    {
        public Bitmap(int width, int height, PixelFormat format = PixelFormat.Format32bppArgb)
        {
            width = Math.Max(1, width);
            height = Math.Max(1, height);
            SkBitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
            SkBitmap.Erase(SKColors.Transparent);
        }

        public Bitmap(int width, int height, Graphics g) : this(width, height) { }

        public Bitmap(Image original)
        {
            if (original?.SkBitmap != null)
            {
                SkBitmap = original.SkBitmap.Copy();
            }
            else
            {
                SkBitmap = new SKBitmap(new SKImageInfo(1, 1, SKColorType.Bgra8888, SKAlphaType.Unpremul));
            }
        }

        public Bitmap(Image original, int width, int height)
        {
            width = Math.Max(1, width);
            height = Math.Max(1, height);
            SkBitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
            using var canvas = new SKCanvas(SkBitmap);
            canvas.Clear(SKColors.Transparent);
            if (original?.SkBitmap != null)
            {
                using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
                canvas.DrawBitmap(original.SkBitmap, new SKRect(0, 0, width, height), paint);
            }
        }

        public Bitmap(Image original, Size newSize) : this(original, newSize.Width, newSize.Height) { }

        public Bitmap(string filename)
        {
            using var loaded = FromBytes(File.ReadAllBytes(filename));
            SkBitmap = loaded.SkBitmap.Copy();
        }

        public Bitmap(Stream stream)
        {
            using var ms = new MemoryStream();
            if (stream.CanSeek) stream.Position = 0;
            stream.CopyTo(ms);
            using var loaded = FromBytes(ms.ToArray());
            SkBitmap = loaded.SkBitmap.Copy();
        }

        internal Bitmap(SKBitmap skBitmap)
        {
            SkBitmap = skBitmap;
        }

        public Color GetPixel(int x, int y)
        {
            SKColor c = SkBitmap.GetPixel(x, y);
            return Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue);
        }

        public void SetPixel(int x, int y, Color color)
        {
            SkBitmap.SetPixel(x, y, color.ToSKColor());
        }

        public void SetResolution(float xDpi, float yDpi) { }

        public BitmapData LockBits(Rectangle rect, ImageLockMode flags, PixelFormat format)
        {
            if (SkBitmap.ColorType != SKColorType.Bgra8888)
            {
                var bgra = new SKBitmap(new SKImageInfo(SkBitmap.Width, SkBitmap.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
                using (var canvas = new SKCanvas(bgra))
                {
                    canvas.Clear(SKColors.Transparent);
                    canvas.DrawBitmap(SkBitmap, 0, 0);
                }
                SkBitmap.Dispose();
                SkBitmap = bgra;
            }

            IntPtr basePtr = SkBitmap.GetPixels();
            int stride = SkBitmap.RowBytes;
            IntPtr offsetPtr = basePtr + (rect.Y * stride) + (rect.X * 4);
            return new BitmapData
            {
                Width = rect.Width,
                Height = rect.Height,
                Stride = stride,
                PixelFormat = PixelFormat.Format32bppArgb,
                Scan0 = offsetPtr
            };
        }

        public void UnlockBits(BitmapData bitmapdata)
        {
            SkBitmap?.NotifyPixelsChanged();
        }

        public IntPtr GetHbitmap() => IntPtr.Zero;
        public IntPtr GetHbitmap(Color background) => IntPtr.Zero;

        public override object Clone() => new Bitmap(this);
    }

    public sealed class Icon : ICloneable, IDisposable
    {
        private readonly Bitmap _bitmap;
        public int Width => _bitmap?.Width ?? 32;
        public int Height => _bitmap?.Height ?? 32;
        public Size Size => new(Width, Height);

        public Icon(string fileName)
        {
            try { _bitmap = Image.FromBytes(File.ReadAllBytes(fileName)); }
            catch { _bitmap = new Bitmap(32, 32); }
        }

        public Icon(Stream stream)
        {
            try { _bitmap = (Bitmap)Image.FromStream(stream); }
            catch { _bitmap = new Bitmap(32, 32); }
        }

        public Icon(Icon original, Size size)
        {
            _bitmap = original?._bitmap != null ? new Bitmap(original._bitmap, size) : new Bitmap(size.Width, size.Height);
        }

        internal Icon(Bitmap bmp) { _bitmap = bmp; }

        public Bitmap ToBitmap() => _bitmap != null ? new Bitmap(_bitmap) : new Bitmap(32, 32);
        public object Clone() => new Icon(ToBitmap());
        public void Dispose() => _bitmap?.Dispose();
    }
    public static class ImageAnimator
    {
        public static bool CanAnimate(Image image) => false;
        public static void Animate(Image image, EventHandler onFrameChangedHandler) { }
        public static void StopAnimate(Image image, EventHandler onFrameChangedHandler) { }
        public static void UpdateFrames() { }
        public static void UpdateFrames(Image image) { }
    }
}

namespace System.Drawing.Imaging
{
    public sealed class FrameDimension
    {
        public Guid Guid { get; }
        public FrameDimension(Guid guid) { Guid = guid; }
        public static FrameDimension Time { get; } = new(new Guid("6aedbd6d-3fb5-418a-83a6-7f45229dc872"));
        public static FrameDimension Resolution { get; } = new(new Guid("84236f7b-3bd3-428f-8dab-4ea1439ca315"));
        public static FrameDimension Page { get; } = new(new Guid("7462dc86-6180-4c7e-8e3f-ee7333a7a483"));
    }

    public sealed class BitmapData
    {
        public int Width { get; set; }
        public int Height { get; set; }
        public int Stride { get; set; }
        public PixelFormat PixelFormat { get; set; }
        public IntPtr Scan0 { get; set; }
        public int Reserved { get; set; }
    }

    public sealed class ImageFormat
    {
        public Guid Guid { get; }
        private ImageFormat(Guid guid) { Guid = guid; }

        public static ImageFormat MemoryBmp { get; } = new(new Guid("b96b3caa-0728-11d3-9d7b-0000f81ef32e"));
        public static ImageFormat Bmp { get; } = new(new Guid("b96b3cab-0728-11d3-9d7b-0000f81ef32e"));
        public static ImageFormat Emf { get; } = new(new Guid("b96b3cac-0728-11d3-9d7b-0000f81ef32e"));
        public static ImageFormat Wmf { get; } = new(new Guid("b96b3cad-0728-11d3-9d7b-0000f81ef32e"));
        public static ImageFormat Jpeg { get; } = new(new Guid("b96b3cae-0728-11d3-9d7b-0000f81ef32e"));
        public static ImageFormat Png { get; } = new(new Guid("b96b3caf-0728-11d3-9d7b-0000f81ef32e"));
        public static ImageFormat Gif { get; } = new(new Guid("b96b3cb0-0728-11d3-9d7b-0000f81ef32e"));
        public static ImageFormat Tiff { get; } = new(new Guid("b96b3cb1-0728-11d3-9d7b-0000f81ef32e"));
        public static ImageFormat Icon { get; } = new(new Guid("b96b3cb5-0728-11d3-9d7b-0000f81ef32e"));
        public static ImageFormat Webp { get; } = new(new Guid("b96b3cb6-0728-11d3-9d7b-0000f81ef32e"));

        public override bool Equals(object obj) => obj is ImageFormat other && Guid == other.Guid;
        public override int GetHashCode() => Guid.GetHashCode();
    }

    public sealed class ColorMatrix
    {
        private readonly float[][] _m = new float[5][];

        public ColorMatrix()
        {
            for (int i = 0; i < 5; i++)
            {
                _m[i] = new float[5];
                _m[i][i] = 1f;
            }
        }

        public ColorMatrix(float[][] newColorMatrix) : this()
        {
            if (newColorMatrix == null) return;
            for (int r = 0; r < Math.Min(5, newColorMatrix.Length); r++)
                for (int c = 0; c < Math.Min(5, newColorMatrix[r].Length); c++)
                    _m[r][c] = newColorMatrix[r][c];
        }

        public float this[int row, int column]
        {
            get => _m[row][column];
            set => _m[row][column] = value;
        }

        public float Matrix00 { get => _m[0][0]; set => _m[0][0] = value; }
        public float Matrix01 { get => _m[0][1]; set => _m[0][1] = value; }
        public float Matrix02 { get => _m[0][2]; set => _m[0][2] = value; }
        public float Matrix03 { get => _m[0][3]; set => _m[0][3] = value; }
        public float Matrix04 { get => _m[0][4]; set => _m[0][4] = value; }
        public float Matrix10 { get => _m[1][0]; set => _m[1][0] = value; }
        public float Matrix11 { get => _m[1][1]; set => _m[1][1] = value; }
        public float Matrix12 { get => _m[1][2]; set => _m[1][2] = value; }
        public float Matrix13 { get => _m[1][3]; set => _m[1][3] = value; }
        public float Matrix14 { get => _m[1][4]; set => _m[1][4] = value; }
        public float Matrix20 { get => _m[2][0]; set => _m[2][0] = value; }
        public float Matrix21 { get => _m[2][1]; set => _m[2][1] = value; }
        public float Matrix22 { get => _m[2][2]; set => _m[2][2] = value; }
        public float Matrix23 { get => _m[2][3]; set => _m[2][3] = value; }
        public float Matrix24 { get => _m[2][4]; set => _m[2][4] = value; }
        public float Matrix30 { get => _m[3][0]; set => _m[3][0] = value; }
        public float Matrix31 { get => _m[3][1]; set => _m[3][1] = value; }
        public float Matrix32 { get => _m[3][2]; set => _m[3][2] = value; }
        public float Matrix33 { get => _m[3][3]; set => _m[3][3] = value; }
        public float Matrix34 { get => _m[3][4]; set => _m[3][4] = value; }
        public float Matrix40 { get => _m[4][0]; set => _m[4][0] = value; }
        public float Matrix41 { get => _m[4][1]; set => _m[4][1] = value; }
        public float Matrix42 { get => _m[4][2]; set => _m[4][2] = value; }
        public float Matrix43 { get => _m[4][3]; set => _m[4][3] = value; }
        public float Matrix44 { get => _m[4][4]; set => _m[4][4] = value; }

        internal float[] ToSkiaColorMatrix()
        {
            // GDI+ ColorMatrix is row-vector (c' = c * M), Skia is column-vector (c' = M_sk * c) -> transpose!
            return
            [
                _m[0][0], _m[1][0], _m[2][0], _m[3][0], _m[4][0],
                _m[0][1], _m[1][1], _m[2][1], _m[3][1], _m[4][1],
                _m[0][2], _m[1][2], _m[2][2], _m[3][2], _m[4][2],
                _m[0][3], _m[1][3], _m[2][3], _m[3][3], _m[4][3],
            ];
        }
    }

    public sealed class ImageAttributes : IDisposable
    {
        internal ColorMatrix ColorMatrix { get; private set; }
        internal WrapMode WrapMode { get; private set; } = WrapMode.Clamp;

        public void SetColorMatrix(ColorMatrix newColorMatrix, ColorMatrixFlag flags = ColorMatrixFlag.Default, ColorAdjustType type = ColorAdjustType.Default)
        {
            ColorMatrix = newColorMatrix;
        }

        public void SetWrapMode(WrapMode mode) => WrapMode = mode;
        public void SetWrapMode(WrapMode mode, Color color, bool clamp = false) => WrapMode = mode;
        public void ClearColorMatrix(ColorAdjustType type = ColorAdjustType.Default) => ColorMatrix = null;
        public void Dispose() { }
    }
}
