using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing.Text;
using System.Linq;
using SkiaSharp;

namespace System.Drawing
{
    internal static class LinuxFontResolver
    {
        private static readonly ConcurrentDictionary<(string Name, FontStyle Style), SKTypeface> Cache = new();

        private static readonly Dictionary<string, string[]> WindowsFallbacks = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Segoe UI"] = ["Segoe UI", "Noto Sans", "Ubuntu", "Cantarell", "Inter", "DejaVu Sans", "Liberation Sans"],
            ["Segoe UI Semibold"] = ["Segoe UI Semibold", "Noto Sans", "DejaVu Sans", "Liberation Sans"],
            ["Segoe UI Light"] = ["Segoe UI Light", "Noto Sans Light", "Noto Sans", "DejaVu Sans"],
            ["Calibri"] = ["Calibri", "Carlito", "Noto Sans", "Liberation Sans", "DejaVu Sans"],
            ["Arial"] = ["Arial", "Liberation Sans", "Noto Sans", "DejaVu Sans"],
            ["Helvetica"] = ["Helvetica", "Liberation Sans", "Noto Sans", "DejaVu Sans"],
            ["Verdana"] = ["Verdana", "DejaVu Sans", "Noto Sans", "Liberation Sans"],
            ["Tahoma"] = ["Tahoma", "DejaVu Sans", "Noto Sans", "Liberation Sans"],
            ["Times New Roman"] = ["Times New Roman", "Liberation Serif", "Noto Serif", "DejaVu Serif"],
            ["Georgia"] = ["Georgia", "Liberation Serif", "Noto Serif", "DejaVu Serif"],
            ["Consolas"] = ["Consolas", "Hack", "JetBrains Mono", "DejaVu Sans Mono", "Liberation Mono", "Noto Sans Mono"],
            ["Courier New"] = ["Courier New", "Liberation Mono", "DejaVu Sans Mono", "Hack"],
            ["Microsoft Sans Serif"] = ["Noto Sans", "DejaVu Sans", "Liberation Sans"],
            ["MS Sans Serif"] = ["Noto Sans", "DejaVu Sans", "Liberation Sans"],
            ["Impact"] = ["Impact", "Anton", "Noto Sans", "DejaVu Sans"],
        };

        public static SKTypeface Resolve(string familyName, FontStyle style)
        {
            string keyName = string.IsNullOrWhiteSpace(familyName) ? "Sans" : familyName;
            return Cache.GetOrAdd((keyName, style), static k => CreateTypeface(k.Name, k.Style));
        }

        private static SKTypeface CreateTypeface(string familyName, FontStyle style)
        {
            var weight = style.HasFlag(FontStyle.Bold) ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal;
            var slant = style.HasFlag(FontStyle.Italic) ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright;
            var skStyle = new SKFontStyle(weight, SKFontStyleWidth.Normal, slant);

            var installed = SKFontManager.Default;

            // Direct exact check first
            var direct = TryMatchInstalled(installed, familyName, skStyle);
            if (direct != null)
            {
                return direct;
            }

            if (WindowsFallbacks.TryGetValue(familyName, out string[] candidates))
            {
                foreach (string candidate in candidates)
                {
                    var match = TryMatchInstalled(installed, candidate, skStyle);
                    if (match != null)
                    {
                        return match;
                    }
                }
            }

            foreach (string fallback in new[] { "Noto Sans", "DejaVu Sans", "Liberation Sans", "Ubuntu", "Cantarell", "Sans" })
            {
                var match = TryMatchInstalled(installed, fallback, skStyle);
                if (match != null)
                {
                    return match;
                }
            }

            return SKTypeface.FromFamilyName(familyName, skStyle) ?? SKTypeface.Default;
        }

        private static SKTypeface TryMatchInstalled(SKFontManager fm, string family, SKFontStyle style)
        {
            if (string.IsNullOrWhiteSpace(family))
            {
                return null;
            }

            // FontConfig often maps unknown family names to a default font silently; verify the match name first when possible.
            foreach (string existing in fm.FontFamilies)
            {
                if (string.Equals(existing, family, StringComparison.OrdinalIgnoreCase))
                {
                    return fm.MatchFamily(existing, style);
                }
            }

            return null;
        }
    }

    public sealed class FontFamily : IDisposable
    {
        public string Name { get; }

        public static FontFamily GenericSansSerif { get; } = new("Noto Sans");
        public static FontFamily GenericSerif { get; } = new("Noto Serif");
        public static FontFamily GenericMonospace { get; } = new("DejaVu Sans Mono");

        public static FontFamily[] Families
        {
            get
            {
                try
                {
                    var names = SKFontManager.Default.FontFamilies.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToArray();
                    if (names.Length > 0)
                    {
                        return names.Select(n => new FontFamily(n)).ToArray();
                    }
                }
                catch { }

                return [GenericSansSerif, GenericSerif, GenericMonospace];
            }
        }

        public FontFamily(string name)
        {
            Name = string.IsNullOrWhiteSpace(name) ? "Sans" : name;
        }

        public FontFamily(GenericFontFamilies genericFamily)
        {
            Name = genericFamily switch
            {
                GenericFontFamilies.Serif => GenericSerif.Name,
                GenericFontFamilies.Monospace => GenericMonospace.Name,
                _ => GenericSansSerif.Name
            };
        }

        public FontFamily(string name, FontCollection fontCollection) : this(name) { }

        public bool IsStyleAvailable(FontStyle style) => true;

        public int GetEmHeight(FontStyle style) => 2048;

        public int GetCellAscent(FontStyle style)
        {
            var tf = LinuxFontResolver.Resolve(Name, style);
            using var font = new SKFont(tf, 2048f);
            return (int)Math.Round(Math.Abs(font.Metrics.Ascent));
        }

        public int GetCellDescent(FontStyle style)
        {
            var tf = LinuxFontResolver.Resolve(Name, style);
            using var font = new SKFont(tf, 2048f);
            return (int)Math.Round(Math.Abs(font.Metrics.Descent));
        }

        public int GetLineSpacing(FontStyle style)
        {
            var tf = LinuxFontResolver.Resolve(Name, style);
            using var font = new SKFont(tf, 2048f);
            var m = font.Metrics;
            return (int)Math.Round(Math.Abs(m.Ascent) + Math.Abs(m.Descent) + Math.Abs(m.Leading));
        }

        public string GetName(int language) => Name;

        public override bool Equals(object obj) => obj is FontFamily other && string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase);
        public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Name);
        public override string ToString() => $"[FontFamily: Name={Name}]";
        public void Dispose() { }
    }

    public sealed class Font : ICloneable, IDisposable
    {
        public FontFamily FontFamily { get; }
        public string Name => FontFamily.Name;
        public string OriginalFontName => FontFamily.Name;
        public float Size { get; }
        public FontStyle Style { get; }
        public GraphicsUnit Unit { get; }
        public byte GdiCharSet { get; }
        public bool GdiVerticalFont { get; }

        public bool Bold => Style.HasFlag(FontStyle.Bold);
        public bool Italic => Style.HasFlag(FontStyle.Italic);
        public bool Underline => Style.HasFlag(FontStyle.Underline);
        public bool Strikeout => Style.HasFlag(FontStyle.Strikeout);

        public float SizeInPoints => Unit switch
        {
            GraphicsUnit.Point => Size,
            GraphicsUnit.Pixel => Size * 72f / 96f,
            GraphicsUnit.Inch => Size * 72f,
            GraphicsUnit.Millimeter => Size * 72f / 25.4f,
            GraphicsUnit.Document => Size * 72f / 300f,
            _ => Size
        };

        internal float GetPixelSize(float dpiY = 96f) => Unit switch
        {
            GraphicsUnit.Point => Size * dpiY / 72f,
            GraphicsUnit.Pixel => Size,
            GraphicsUnit.Inch => Size * dpiY,
            GraphicsUnit.Millimeter => Size * dpiY / 25.4f,
            GraphicsUnit.Document => Size * dpiY / 300f,
            _ => Size
        };

        internal SKTypeface Typeface => LinuxFontResolver.Resolve(FontFamily.Name, Style);

        public int Height => (int)Math.Ceiling(GetHeight());

        public Font(string familyName, float emSize, FontStyle style = FontStyle.Regular, GraphicsUnit unit = GraphicsUnit.Point, byte gdiCharSet = 1, bool gdiVerticalFont = false)
            : this(new FontFamily(familyName), emSize, style, unit, gdiCharSet, gdiVerticalFont)
        {
        }

        public Font(FontFamily family, float emSize, FontStyle style = FontStyle.Regular, GraphicsUnit unit = GraphicsUnit.Point, byte gdiCharSet = 1, bool gdiVerticalFont = false)
        {
            FontFamily = family ?? FontFamily.GenericSansSerif;
            Size = emSize > 0 ? emSize : 10f;
            Style = style;
            Unit = unit;
            GdiCharSet = gdiCharSet;
            GdiVerticalFont = gdiVerticalFont;
        }

        public Font(Font prototype, FontStyle newStyle)
            : this(prototype?.FontFamily ?? FontFamily.GenericSansSerif, prototype?.Size ?? 10f, newStyle, prototype?.Unit ?? GraphicsUnit.Point, prototype?.GdiCharSet ?? 1, prototype?.GdiVerticalFont ?? false)
        {
        }

        public float GetHeight() => GetHeight(96f);

        public float GetHeight(Graphics graphics) => GetHeight(graphics?.DpiY ?? 96f);

        public float GetHeight(float dpi)
        {
            using var font = new SKFont(Typeface, GetPixelSize(dpi));
            var m = font.Metrics;
            return Math.Abs(m.Ascent) + Math.Abs(m.Descent) + Math.Abs(m.Leading);
        }

        public object Clone() => new Font(FontFamily, Size, Style, Unit, GdiCharSet, GdiVerticalFont);

        public override bool Equals(object obj) =>
            obj is Font other
            && FontFamily.Equals(other.FontFamily)
            && Math.Abs(Size - other.Size) < 0.0001f
            && Style == other.Style
            && Unit == other.Unit;

        public override int GetHashCode() => HashCode.Combine(FontFamily, Size, Style, Unit);

        public override string ToString() => $"[Font: Name={Name}, Size={Size}, Units={(int)Unit}, GdiCharSet={GdiCharSet}, GdiVerticalFont={GdiVerticalFont}]";

        public void Dispose() { }
    }

    public sealed class StringFormat : ICloneable, IDisposable
    {
        public StringAlignment Alignment { get; set; } = StringAlignment.Near;
        public StringAlignment LineAlignment { get; set; } = StringAlignment.Near;
        public StringFormatFlags FormatFlags { get; set; }
        public StringTrimming Trimming { get; set; } = StringTrimming.Character;
        public HotkeyPrefix HotkeyPrefix { get; set; } = HotkeyPrefix.None;
        public StringDigitSubstitute DigitSubstitutionMethod { get; set; }
        public int DigitSubstitutionLanguage { get; set; }

        public static StringFormat GenericDefault => new();
        public static StringFormat GenericTypographic => new()
        {
            FormatFlags = StringFormatFlags.FitBlackBox | StringFormatFlags.LineLimit | StringFormatFlags.NoClip,
            Trimming = StringTrimming.None
        };

        public StringFormat() { }
        public StringFormat(StringFormatFlags options) { FormatFlags = options; }
        public StringFormat(StringFormat format)
        {
            if (format != null)
            {
                Alignment = format.Alignment;
                LineAlignment = format.LineAlignment;
                FormatFlags = format.FormatFlags;
                Trimming = format.Trimming;
                HotkeyPrefix = format.HotkeyPrefix;
            }
        }

        public void SetMeasurableCharacterRanges(CharacterRange[] ranges) { }
        public void SetTabStops(float firstTabOffset, float[] tabStops) { }
        public void SetDigitSubstitution(int language, StringDigitSubstitute substitute)
        {
            DigitSubstitutionLanguage = language;
            DigitSubstitutionMethod = substitute;
        }

        public object Clone() => new StringFormat(this);
        public void Dispose() { }
    }

    public static class SystemFonts
    {
        public static Font DefaultFont => new("Noto Sans", 9f);
        public static Font DialogFont => new("Noto Sans", 9f);
        public static Font MessageBoxFont => new("Noto Sans", 9f);
        public static Font CaptionFont => new("Noto Sans", 9f);
        public static Font MenuFont => new("Noto Sans", 9f);
        public static Font StatusFont => new("Noto Sans", 9f);
    }
}

namespace System.Drawing.Text
{
    public abstract class FontCollection : IDisposable
    {
        public abstract FontFamily[] Families { get; }
        public virtual void Dispose() { }
    }

    public sealed class InstalledFontCollection : FontCollection
    {
        public override FontFamily[] Families => FontFamily.Families;
    }

    public sealed class PrivateFontCollection : FontCollection
    {
        private readonly List<FontFamily> _families = [];
        public override FontFamily[] Families => [.. _families];

        public void AddFontFile(string filename)
        {
            var tf = SKTypeface.FromFile(filename);
            if (tf != null)
            {
                _families.Add(new FontFamily(tf.FamilyName));
            }
        }

        public void AddMemoryFont(IntPtr memory, int length) { }
    }
}
