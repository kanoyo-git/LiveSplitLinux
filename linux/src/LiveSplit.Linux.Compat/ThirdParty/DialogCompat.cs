using System;
using System.Drawing;
using System.Windows.Forms;
using LiveSplit.Linux.Compat;

namespace CustomFontDialog
{
    public sealed class FontChangedEventArgs : EventArgs
    {
        public Font NewFont { get; }
        public FontChangedEventArgs(Font newFont) { NewFont = newFont; }
    }

    public sealed class FontDialog : IDisposable
    {
        public Font OriginalFont { get; set; }
        public Font Font { get; set; }
        public int MinSize { get; set; } = 6;
        public int MaxSize { get; set; } = 128;
        public event EventHandler FontChanged;

        public DialogResult ShowDialog() => ShowDialog(null);

        public DialogResult ShowDialog(IWin32Window owner)
        {
            var (res, chosen) = LinuxUiBridge.ShowFontDialog(OriginalFont ?? Font ?? SystemFonts.DefaultFont);
            if (res == DialogResult.OK && chosen != null)
            {
                Font = chosen;
                FontChanged?.Invoke(this, new FontChangedEventArgs(chosen));
            }
            return res;
        }

        public void Dispose() { }
    }
}

namespace Fetze.WinFormsColor
{
    public sealed class ColorPickerDialog : IDisposable
    {
        private Color _selectedColor;

        public Color OldColor { get; set; }
        public Color SelectedColor
        {
            get => _selectedColor;
            set
            {
                if (_selectedColor != value)
                {
                    _selectedColor = value;
                    SelectedColorChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        public event EventHandler SelectedColorChanged;

        public DialogResult ShowDialog() => ShowDialog(null);

        public DialogResult ShowDialog(IWin32Window owner)
        {
            var (res, chosen) = LinuxUiBridge.ShowColorDialog(SelectedColor);
            if (res == DialogResult.OK)
            {
                SelectedColor = chosen;
            }
            else
            {
                SelectedColor = OldColor;
            }
            return res;
        }

        public void Dispose() { }
    }
}

namespace System.Windows
{
    public static class Clipboard
    {
        public static void SetText(string text) => System.Windows.Forms.Clipboard.SetText(text);
        public static string GetText() => System.Windows.Forms.Clipboard.GetText();
        public static void SetDataObject(object data, bool copy = false) => System.Windows.Forms.Clipboard.SetDataObject(data, copy);
    }
}
