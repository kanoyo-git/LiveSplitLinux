using System;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using SkiaSharp;

namespace System.Drawing
{
    public sealed class Graphics : IDisposable
    {
        private readonly SKCanvas _canvas;
        private readonly bool _ownsCanvas;
        private readonly SKMatrix _baseMatrix;
        private readonly int _baseSaveCount;
        private Matrix _transform = new();
        private Region _clip = new();

        public float DpiX { get; set; } = 96f;
        public float DpiY { get; set; } = 96f;
        public SmoothingMode SmoothingMode { get; set; } = SmoothingMode.Default;
        public TextRenderingHint TextRenderingHint { get; set; } = TextRenderingHint.AntiAlias;
        public InterpolationMode InterpolationMode { get; set; } = InterpolationMode.Bilinear;
        public CompositingMode CompositingMode { get; set; } = CompositingMode.SourceOver;
        public CompositingQuality CompositingQuality { get; set; } = CompositingQuality.Default;
        public PixelOffsetMode PixelOffsetMode { get; set; } = PixelOffsetMode.Default;
        public GraphicsUnit PageUnit { get; set; } = GraphicsUnit.Display;
        public float PageScale { get; set; } = 1f;

        internal Graphics(SKCanvas canvas, bool ownsCanvas)
        {
            _canvas = canvas ?? throw new ArgumentNullException(nameof(canvas));
            _ownsCanvas = ownsCanvas;
            _baseMatrix = canvas.TotalMatrix;
            _baseSaveCount = canvas.Save();
        }

        public static Graphics FromCanvas(SKCanvas canvas) => new(canvas, ownsCanvas: false);

        public static Graphics FromImage(Image image)
        {
            if (image?.SkBitmap == null)
            {
                throw new ArgumentNullException(nameof(image));
            }

            return new Graphics(new SKCanvas(image.SkBitmap), ownsCanvas: true);
        }

        public Matrix Transform
        {
            get => _transform.Clone();
            set
            {
                _transform = value?.Clone() ?? new Matrix();
                SyncCanvasState();
            }
        }

        public Region Clip
        {
            get => _clip.Clone();
            set
            {
                _clip = value?.Clone() ?? new Region();
                SyncCanvasState();
            }
        }

        public RectangleF ClipBounds => _clip.Bounds;

        private void SyncCanvasState()
        {
            _canvas.RestoreToCount(_baseSaveCount);
            _canvas.Save();
            _canvas.SetMatrix(_baseMatrix);

            if (_clip.IsEmptyRegion)
            {
                _canvas.ClipRect(SKRect.Empty);
            }
            else if (!_clip.IsInfiniteRegion)
            {
                _canvas.ClipRect(_clip.Bounds.ToSKRect());
            }

            var combined = _baseMatrix.PreConcat(_transform.ToSKMatrix());
            _canvas.SetMatrix(combined);
        }

        public void TranslateTransform(float dx, float dy, MatrixOrder order = MatrixOrder.Prepend)
        {
            _transform.Translate(dx, dy, order);
            SyncCanvasState();
        }

        public void ScaleTransform(float sx, float sy, MatrixOrder order = MatrixOrder.Prepend)
        {
            _transform.Scale(sx, sy, order);
            SyncCanvasState();
        }

        public void RotateTransform(float angle, MatrixOrder order = MatrixOrder.Prepend)
        {
            _transform.Rotate(angle, order);
            SyncCanvasState();
        }

        public void MultiplyTransform(Matrix matrix, MatrixOrder order = MatrixOrder.Prepend)
        {
            _transform.Multiply(matrix, order);
            SyncCanvasState();
        }

        public void ResetTransform()
        {
            _transform.Reset();
            SyncCanvasState();
        }

        public void IntersectClip(RectangleF rect)
        {
            RectangleF worldRect = TransformRect(rect, _transform);
            _clip.Intersect(worldRect);
            SyncCanvasState();
        }

        public void IntersectClip(Rectangle rect) => IntersectClip(new RectangleF(rect.X, rect.Y, rect.Width, rect.Height));

        public void IntersectClip(Region region)
        {
            _clip.Intersect(region);
            SyncCanvasState();
        }

        public void SetClip(RectangleF rect, CombineMode combineMode = CombineMode.Replace)
        {
            RectangleF worldRect = TransformRect(rect, _transform);
            if (combineMode == CombineMode.Intersect)
            {
                _clip.Intersect(worldRect);
            }
            else
            {
                _clip = new Region(worldRect);
            }
            SyncCanvasState();
        }

        public void SetClip(Rectangle rect, CombineMode combineMode = CombineMode.Replace) =>
            SetClip(new RectangleF(rect.X, rect.Y, rect.Width, rect.Height), combineMode);

        public void SetClip(Region region, CombineMode combineMode = CombineMode.Replace)
        {
            if (combineMode == CombineMode.Intersect)
                _clip.Intersect(region);
            else
                _clip = region?.Clone() ?? new Region();
            SyncCanvasState();
        }

        public void ResetClip()
        {
            _clip.MakeInfinite();
            SyncCanvasState();
        }

        private static RectangleF TransformRect(RectangleF r, Matrix m)
        {
            PointF[] pts =
            [
                new PointF(r.Left, r.Top),
                new PointF(r.Right, r.Top),
                new PointF(r.Right, r.Bottom),
                new PointF(r.Left, r.Bottom)
            ];
            m.TransformPoints(pts);
            float minX = Math.Min(Math.Min(pts[0].X, pts[1].X), Math.Min(pts[2].X, pts[3].X));
            float maxX = Math.Max(Math.Max(pts[0].X, pts[1].X), Math.Max(pts[2].X, pts[3].X));
            float minY = Math.Min(Math.Min(pts[0].Y, pts[1].Y), Math.Min(pts[2].Y, pts[3].Y));
            float maxY = Math.Max(Math.Max(pts[0].Y, pts[1].Y), Math.Max(pts[2].Y, pts[3].Y));
            return new RectangleF(minX, minY, maxX - minX, maxY - minY);
        }

        private bool IsAntialias => SmoothingMode is SmoothingMode.AntiAlias or SmoothingMode.HighQuality;

        private SKPaint CreateFillPaint(Brush brush)
        {
            var paint = new SKPaint
            {
                Style = SKPaintStyle.Fill,
                IsAntialias = IsAntialias,
                BlendMode = CompositingMode == CompositingMode.SourceCopy ? SKBlendMode.Src : SKBlendMode.SrcOver
            };
            brush?.ApplyToPaint(paint);
            return paint;
        }

        private SKPaint CreateStrokePaint(Pen pen)
        {
            var paint = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                IsAntialias = IsAntialias,
                BlendMode = CompositingMode == CompositingMode.SourceCopy ? SKBlendMode.Src : SKBlendMode.SrcOver
            };
            pen?.ApplyToPaint(paint);
            return paint;
        }

        private SKPaint CreateTextPaint(Font font, Brush brush)
        {
            bool aa = TextRenderingHint is not (TextRenderingHint.SingleBitPerPixel or TextRenderingHint.SingleBitPerPixelGridFit);
            var paint = new SKPaint
            {
                Style = SKPaintStyle.Fill,
                IsAntialias = aa,
                SubpixelText = aa,
                LcdRenderText = TextRenderingHint == TextRenderingHint.ClearTypeGridFit,
                Typeface = font?.Typeface ?? SKTypeface.Default,
                TextSize = font?.GetPixelSize(DpiY) ?? 12f
            };
            brush?.ApplyToPaint(paint);
            return paint;
        }

        public void Clear(Color color)
        {
            if (_clip.IsInfiniteRegion)
            {
                _canvas.Clear(color.ToSKColor());
            }
            else
            {
                using var paint = new SKPaint
                {
                    Color = color.ToSKColor(),
                    BlendMode = SKBlendMode.Src
                };
                _canvas.DrawPaint(paint);
            }
        }

        public void FillRectangle(Brush brush, float x, float y, float width, float height)
        {
            if (brush == null || width <= 0 || height <= 0) return;
            using var paint = CreateFillPaint(brush);
            _canvas.DrawRect(x, y, width, height, paint);
        }

        public void FillRectangle(Brush brush, RectangleF rect) => FillRectangle(brush, rect.X, rect.Y, rect.Width, rect.Height);
        public void FillRectangle(Brush brush, Rectangle rect) => FillRectangle(brush, rect.X, rect.Y, rect.Width, rect.Height);
        public void FillRectangle(Brush brush, int x, int y, int width, int height) => FillRectangle(brush, (float)x, y, width, height);

        public void DrawRectangle(Pen pen, float x, float y, float width, float height)
        {
            if (pen == null) return;
            using var paint = CreateStrokePaint(pen);
            _canvas.DrawRect(x, y, width, height, paint);
        }

        public void DrawRectangle(Pen pen, Rectangle rect) => DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
        public void DrawRectangle(Pen pen, int x, int y, int width, int height) => DrawRectangle(pen, (float)x, y, width, height);

        public void FillEllipse(Brush brush, float x, float y, float width, float height)
        {
            if (brush == null) return;
            using var paint = CreateFillPaint(brush);
            _canvas.DrawOval(new SKRect(x, y, x + width, y + height), paint);
        }

        public void FillEllipse(Brush brush, RectangleF rect) => FillEllipse(brush, rect.X, rect.Y, rect.Width, rect.Height);
        public void FillEllipse(Brush brush, Rectangle rect) => FillEllipse(brush, rect.X, rect.Y, rect.Width, rect.Height);

        public void DrawEllipse(Pen pen, float x, float y, float width, float height)
        {
            if (pen == null) return;
            using var paint = CreateStrokePaint(pen);
            _canvas.DrawOval(new SKRect(x, y, x + width, y + height), paint);
        }

        public void DrawEllipse(Pen pen, RectangleF rect) => DrawEllipse(pen, rect.X, rect.Y, rect.Width, rect.Height);
        public void DrawEllipse(Pen pen, Rectangle rect) => DrawEllipse(pen, rect.X, rect.Y, rect.Width, rect.Height);

        public void DrawLine(Pen pen, float x1, float y1, float x2, float y2)
        {
            if (pen == null) return;
            using var paint = CreateStrokePaint(pen);
            _canvas.DrawLine(x1, y1, x2, y2, paint);
        }

        public void DrawLine(Pen pen, PointF pt1, PointF pt2) => DrawLine(pen, pt1.X, pt1.Y, pt2.X, pt2.Y);
        public void DrawLine(Pen pen, Point pt1, Point pt2) => DrawLine(pen, pt1.X, pt1.Y, pt2.X, pt2.Y);
        public void DrawLine(Pen pen, int x1, int y1, int x2, int y2) => DrawLine(pen, (float)x1, y1, x2, y2);

        public void DrawLines(Pen pen, PointF[] points)
        {
            if (pen == null || points == null || points.Length < 2) return;
            using var paint = CreateStrokePaint(pen);
            using var path = new SKPath();
            path.MoveTo(points[0].X, points[0].Y);
            for (int i = 1; i < points.Length; i++) path.LineTo(points[i].X, points[i].Y);
            _canvas.DrawPath(path, paint);
        }

        public void FillPolygon(Brush brush, PointF[] points)
        {
            if (brush == null || points == null || points.Length < 3) return;
            using var paint = CreateFillPaint(brush);
            using var path = new SKPath();
            path.AddPoly(Array.ConvertAll(points, p => p.ToSKPoint()), true);
            _canvas.DrawPath(path, paint);
        }

        public void FillPolygon(Brush brush, Point[] points)
        {
            if (brush == null || points == null || points.Length < 3) return;
            FillPolygon(brush, Array.ConvertAll(points, p => new PointF(p.X, p.Y)));
        }

        public void DrawPolygon(Pen pen, PointF[] points)
        {
            if (pen == null || points == null || points.Length < 2) return;
            using var paint = CreateStrokePaint(pen);
            using var path = new SKPath();
            path.AddPoly(Array.ConvertAll(points, p => p.ToSKPoint()), true);
            _canvas.DrawPath(path, paint);
        }

        public void FillPath(Brush brush, GraphicsPath path)
        {
            if (brush == null || path?.SkPath == null) return;
            using var paint = CreateFillPaint(brush);
            _canvas.DrawPath(path.SkPath, paint);
        }

        public void DrawPath(Pen pen, GraphicsPath path)
        {
            if (pen == null || path?.SkPath == null) return;
            using var paint = CreateStrokePaint(pen);
            _canvas.DrawPath(path.SkPath, paint);
        }

        public void DrawImage(Image image, float x, float y)
        {
            if (image?.SkBitmap == null) return;
            DrawImage(image, new RectangleF(x, y, image.Width, image.Height));
        }

        public void DrawImage(Image image, PointF point) => DrawImage(image, point.X, point.Y);
        public void DrawImage(Image image, Point point) => DrawImage(image, point.X, point.Y);
        public void DrawImage(Image image, int x, int y) => DrawImage(image, (float)x, y);

        public void DrawImage(Image image, float x, float y, float width, float height) =>
            DrawImage(image, new RectangleF(x, y, width, height));

        public void DrawImage(Image image, int x, int y, int width, int height) =>
            DrawImage(image, new RectangleF(x, y, width, height));

        public void DrawImage(Image image, RectangleF rect)
        {
            if (image?.SkBitmap == null || rect.Width <= 0 || rect.Height <= 0) return;
            using var paint = CreateImagePaint(null);
            _canvas.DrawBitmap(image.SkBitmap, rect.ToSKRect(), paint);
        }

        public void DrawImage(Image image, Rectangle rect) =>
            DrawImage(image, new RectangleF(rect.X, rect.Y, rect.Width, rect.Height));

        public void DrawImage(Image image, RectangleF destRect, RectangleF srcRect, GraphicsUnit srcUnit)
        {
            if (image?.SkBitmap == null || destRect.Width <= 0 || destRect.Height <= 0) return;
            using var paint = CreateImagePaint(null);
            _canvas.DrawBitmap(image.SkBitmap, srcRect.ToSKRect(), destRect.ToSKRect(), paint);
        }

        public void DrawImage(Image image, Rectangle destRect, float srcX, float srcY, float srcWidth, float srcHeight, GraphicsUnit srcUnit, ImageAttributes imageAttrs = null)
        {
            if (image?.SkBitmap == null || destRect.Width <= 0 || destRect.Height <= 0) return;
            using var paint = CreateImagePaint(imageAttrs);
            _canvas.DrawBitmap(image.SkBitmap, new SKRect(srcX, srcY, srcX + srcWidth, srcY + srcHeight), destRect.ToSKRect(), paint);
        }

        public void DrawImage(Image image, Rectangle destRect, int srcX, int srcY, int srcWidth, int srcHeight, GraphicsUnit srcUnit, ImageAttributes imageAttrs = null) =>
            DrawImage(image, destRect, (float)srcX, srcY, srcWidth, srcHeight, srcUnit, imageAttrs);

        public void DrawImage(Image image, PointF[] destPoints, RectangleF srcRect, GraphicsUnit srcUnit, ImageAttributes imageAttr = null)
        {
            if (image?.SkBitmap == null || destPoints == null || destPoints.Length < 3) return;
            var rect = new RectangleF(destPoints[0].X, destPoints[0].Y, destPoints[1].X - destPoints[0].X, destPoints[2].Y - destPoints[0].Y);
            using var paint = CreateImagePaint(imageAttr);
            _canvas.DrawBitmap(image.SkBitmap, srcRect.ToSKRect(), rect.ToSKRect(), paint);
        }

        private SKPaint CreateImagePaint(ImageAttributes attrs)
        {
            var fq = InterpolationMode switch
            {
                InterpolationMode.NearestNeighbor => SKFilterQuality.None,
                InterpolationMode.Low => SKFilterQuality.Low,
                InterpolationMode.High or InterpolationMode.HighQualityBicubic or InterpolationMode.Bicubic => SKFilterQuality.High,
                _ => SKFilterQuality.Medium
            };

            var paint = new SKPaint
            {
                IsAntialias = true,
                FilterQuality = fq,
                BlendMode = CompositingMode == CompositingMode.SourceCopy ? SKBlendMode.Src : SKBlendMode.SrcOver
            };

            if (attrs?.ColorMatrix != null)
            {
                paint.ColorFilter = SKColorFilter.CreateColorMatrix(attrs.ColorMatrix.ToSkiaColorMatrix());
            }

            return paint;
        }

        public void DrawString(string s, Font font, Brush brush, float x, float y, StringFormat format = null) =>
            DrawString(s, font, brush, new RectangleF(x, y, 1e6f, 1e6f), format);

        public void DrawString(string s, Font font, Brush brush, PointF point, StringFormat format = null) =>
            DrawString(s, font, brush, new RectangleF(point.X, point.Y, 1e6f, 1e6f), format);

        public void DrawString(string s, Font font, Brush brush, RectangleF layoutRectangle, StringFormat format = null)
        {
            if (string.IsNullOrEmpty(s) || brush == null) return;

            using var paint = CreateTextPaint(font, brush);
            string text = PrepareTextForLayout(s, paint, layoutRectangle.Width, format);
            var (drawX, drawY) = ComputeTextOrigin(text, paint, layoutRectangle, format);

            bool shouldClip = format == null || !format.FormatFlags.HasFlag(StringFormatFlags.NoClip);
            bool hasFiniteBounds = layoutRectangle.Width < 1e5f && layoutRectangle.Height < 1e5f;

            if (shouldClip && hasFiniteBounds)
            {
                _canvas.Save();
                _canvas.ClipRect(layoutRectangle.ToSKRect());
                _canvas.DrawText(text, drawX, drawY, paint);
                _canvas.Restore();
            }
            else
            {
                _canvas.DrawText(text, drawX, drawY, paint);
            }
        }

        public SizeF MeasureString(string text, Font font) => MeasureString(text, font, int.MaxValue, null);
        public SizeF MeasureString(string text, Font font, int width) => MeasureString(text, font, width, null);
        public SizeF MeasureString(string text, Font font, SizeF layoutArea, StringFormat stringFormat = null) =>
            MeasureString(text, font, (int)Math.Min(int.MaxValue, layoutArea.Width), stringFormat);

        public SizeF MeasureString(string text, Font font, PointF origin, StringFormat stringFormat) =>
            MeasureString(text, font, int.MaxValue, stringFormat);

        public SizeF MeasureString(string text, Font font, int width, StringFormat format)
        {
            if (string.IsNullOrEmpty(text)) return SizeF.Empty;
            using var paint = CreateTextPaint(font, null);
            float w = paint.MeasureText(text);
            // GDI+ adds small overhang padding (~1/6 em) unless GenericTypographic
            bool typographic = format != null && format.FormatFlags.HasFlag(StringFormatFlags.FitBlackBox);
            if (!typographic)
            {
                w += paint.TextSize * 0.12f;
            }
            SKFontMetrics fm = paint.FontMetrics;
            float h = Math.Abs(fm.Ascent) + Math.Abs(fm.Descent) + Math.Abs(fm.Leading);
            return new SizeF(w, h);
        }

        internal static string PrepareTextForLayout(string s, SKPaint paint, float maxWidth, StringFormat format)
        {
            if (string.IsNullOrEmpty(s) || maxWidth >= 1e5f || maxWidth <= 0f)
                return s ?? string.Empty;

            var trimming = format?.Trimming ?? StringTrimming.None;
            if (trimming is StringTrimming.EllipsisCharacter or StringTrimming.EllipsisWord or StringTrimming.EllipsisPath)
            {
                if (paint.MeasureText(s) <= maxWidth)
                    return s;

                const string ellipsis = "...";
                float ellipsisW = paint.MeasureText(ellipsis);
                if (ellipsisW >= maxWidth)
                    return string.Empty;

                int lo = 0, hi = s.Length;
                while (lo < hi)
                {
                    int mid = (lo + hi + 1) / 2;
                    if (paint.MeasureText(s.AsSpan(0, mid)) + ellipsisW <= maxWidth)
                        lo = mid;
                    else
                        hi = mid - 1;
                }

                return lo > 0 ? s[..lo] + ellipsis : ellipsis;
            }

            return s;
        }

        internal static (float X, float Y) ComputeTextOrigin(string text, SKPaint paint, RectangleF rect, StringFormat format)
        {
            float textWidth = paint.MeasureText(text);
            SKFontMetrics fm = paint.FontMetrics;
            float ascent = -fm.Ascent; // positive distance above baseline
            float descent = fm.Descent; // positive distance below baseline
            float lineHeight = ascent + descent;

            var hAlign = format?.Alignment ?? StringAlignment.Near;
            var vAlign = format?.LineAlignment ?? StringAlignment.Near;

            float x = hAlign switch
            {
                StringAlignment.Center => rect.X + ((rect.Width - textWidth) / 2f),
                StringAlignment.Far => rect.Right - textWidth,
                _ => rect.X
            };

            float y = vAlign switch
            {
                StringAlignment.Center => rect.Y + ((rect.Height - lineHeight) / 2f) + ascent,
                StringAlignment.Far => rect.Bottom - descent,
                _ => rect.Y + ascent
            };

            return (x, y);
        }

        public void Flush(FlushIntention intention = FlushIntention.Flush) => _canvas.Flush();

        public void Dispose()
        {
            _canvas.RestoreToCount(_baseSaveCount - 1);
            if (_ownsCanvas)
            {
                _canvas.Dispose();
            }
        }
    }
}
