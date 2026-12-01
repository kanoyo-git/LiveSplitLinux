using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LiveSplit.Linux.Compat;
using LiveSplit.Linux.UI.Views;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WF = System.Windows.Forms;

namespace LiveSplit.Linux.UI.Bridge;

public static class AvaloniaKeyMapper
{
    public static WF.Keys ToWinFormsKeys(Key key, KeyModifiers mods)
    {
        WF.Keys code = key switch
        {
            >= Key.A and <= Key.Z => WF.Keys.A + (key - Key.A),
            >= Key.D0 and <= Key.D9 => WF.Keys.D0 + (key - Key.D0),
            >= Key.NumPad0 and <= Key.NumPad9 => WF.Keys.NumPad0 + (key - Key.NumPad0),
            >= Key.F1 and <= Key.F24 => WF.Keys.F1 + (key - Key.F1),
            Key.Space => WF.Keys.Space,
            Key.Return => WF.Keys.Enter,
            Key.Escape => WF.Keys.Escape,
            Key.Tab => WF.Keys.Tab,
            Key.Back => WF.Keys.Back,
            Key.Delete => WF.Keys.Delete,
            Key.Insert => WF.Keys.Insert,
            Key.Home => WF.Keys.Home,
            Key.End => WF.Keys.End,
            Key.PageUp => WF.Keys.PageUp,
            Key.PageDown => WF.Keys.PageDown,
            Key.Left => WF.Keys.Left,
            Key.Right => WF.Keys.Right,
            Key.Up => WF.Keys.Up,
            Key.Down => WF.Keys.Down,
            Key.Add => WF.Keys.Add,
            Key.Subtract => WF.Keys.Subtract,
            Key.Multiply => WF.Keys.Multiply,
            Key.Divide => WF.Keys.Divide,
            Key.Decimal => WF.Keys.Decimal,
            Key.Pause => WF.Keys.Pause,
            Key.OemMinus => WF.Keys.OemMinus,
            Key.OemPlus => WF.Keys.Oemplus,
            Key.OemComma => WF.Keys.Oemcomma,
            Key.OemPeriod => WF.Keys.OemPeriod,
            Key.OemQuestion => WF.Keys.OemQuestion,
            Key.OemSemicolon => WF.Keys.OemSemicolon,
            Key.OemQuotes => WF.Keys.OemQuotes,
            Key.OemTilde => WF.Keys.Oemtilde,
            Key.OemOpenBrackets => WF.Keys.OemOpenBrackets,
            Key.OemCloseBrackets => WF.Keys.OemCloseBrackets,
            Key.OemPipe => WF.Keys.OemPipe,
            Key.LeftCtrl or Key.RightCtrl => WF.Keys.ControlKey,
            Key.LeftAlt or Key.RightAlt => WF.Keys.Menu,
            Key.LeftShift or Key.RightShift => WF.Keys.ShiftKey,
            _ => WF.Keys.None
        };

        if (code == WF.Keys.None) return WF.Keys.None;

        if (mods.HasFlag(KeyModifiers.Control) && code != WF.Keys.ControlKey) code |= WF.Keys.Control;
        if (mods.HasFlag(KeyModifiers.Alt) && code != WF.Keys.Menu) code |= WF.Keys.Alt;
        if (mods.HasFlag(KeyModifiers.Shift) && code != WF.Keys.ShiftKey) code |= WF.Keys.Shift;
        return code;
    }

    public static void InstallUiBridge(Func<Window> getActiveWindow)
    {
        LinuxUiBridge.IsOnUiThread = () => Dispatcher.UIThread.CheckAccess();
        LinuxUiBridge.PostToUiThread = action => Dispatcher.UIThread.Post(action);
        LinuxUiBridge.InvokeOnUiThread = func =>
        {
            if (Dispatcher.UIThread.CheckAccess()) return func();
            return Dispatcher.UIThread.Invoke(func);
        };

        LinuxUiBridge.ShowMessageBox = (text, caption, buttons, icon) =>
            RunModalOnUi(getActiveWindow, async owner =>
            {
                var dlg = new MessageBoxWindow(caption, text, buttons);
                return await dlg.ShowDialog<WF.DialogResult>(owner);
            }, WF.DialogResult.OK);

        LinuxUiBridge.ShowColorDialog = initial =>
            RunModalOnUi(getActiveWindow, async owner =>
            {
                var dlg = new ColorPickerWindow(initial);
                var result = await dlg.ShowDialog<System.Drawing.Color?>(owner);
                return result.HasValue ? (WF.DialogResult.OK, result.Value) : (WF.DialogResult.Cancel, initial);
            }, (WF.DialogResult.Cancel, initial));

        LinuxUiBridge.ShowFontDialog = initial =>
            RunModalOnUi(getActiveWindow, async owner =>
            {
                var dlg = new FontPickerWindow(initial);
                var result = await dlg.ShowDialog<System.Drawing.Font>(owner);
                return result != null ? (WF.DialogResult.OK, result) : (WF.DialogResult.Cancel, initial);
            }, (WF.DialogResult.Cancel, initial));

        LinuxUiBridge.ShowOpenFileDialog = (title, filter, multi) =>
            RunModalOnUi(getActiveWindow, async owner =>
            {
                string path = await LiveSplit.Linux.UI.Core.FilePickers.OpenAsync(owner, string.IsNullOrEmpty(title) ? "Open File" : title, filter);
                return !string.IsNullOrEmpty(path) ? (WF.DialogResult.OK, path) : (WF.DialogResult.Cancel, null);
            }, (WF.DialogResult.Cancel, null));

        LinuxUiBridge.ShowSaveFileDialog = (title, filter, defaultName) =>
            RunModalOnUi(getActiveWindow, async owner =>
            {
                string path = await LiveSplit.Linux.UI.Core.FilePickers.SaveAsync(owner, string.IsNullOrEmpty(title) ? "Save File" : title, filter, defaultName);
                return !string.IsNullOrEmpty(path) ? (WF.DialogResult.OK, path) : (WF.DialogResult.Cancel, null);
            }, (WF.DialogResult.Cancel, null));

        LinuxUiBridge.ShowInputBox = (title, prompts, values) =>
            RunModalOnUi(getActiveWindow, async owner =>
            {
                string[] result = await new InputBoxWindow(title, prompts, values).ShowDialog<string[]>(owner);
                return result != null ? (WF.DialogResult.OK, result) : (WF.DialogResult.Cancel, values);
            }, (WF.DialogResult.Cancel, values));

        LinuxUiBridge.ShowLoginBox = (title, userPrompt, passwordPrompt, user, password, remember) =>
            RunModalOnUi(getActiveWindow, async owner =>
            {
                var result = await new LoginBoxWindow(title, userPrompt, passwordPrompt, user, password, remember).ShowDialog<LoginBoxWindow.Result>(owner);
                return result != null
                    ? (WF.DialogResult.OK, result.User, result.Password, result.Remember)
                    : (WF.DialogResult.Cancel, user, password, remember);
            }, (WF.DialogResult.Cancel, user, password, remember));

        LinuxUiBridge.ShowSearchChoice = (title, query, search, allowNone) =>
            RunModalOnUi(getActiveWindow, async owner =>
            {
                int? index = await new SearchChoiceWindow(title, query, search, allowNone).ShowDialog<int?>(owner);
                return index.HasValue ? (WF.DialogResult.OK, index.Value) : (WF.DialogResult.Cancel, -1);
            }, (WF.DialogResult.Cancel, -1));

        LinuxUiBridge.SetClipboardText = text => Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var clipboard = getActiveWindow?.Invoke()?.Clipboard;
                if (clipboard != null) await clipboard.SetTextAsync(text);
            }
            catch (Exception ex) { LiveSplit.Options.Log.Error(ex); }
        });

        // Avalonia 11.3: the old SetDataObjectAsync with an "image/png" byte[] claims nothing on X11; a Bitmap
        // goes through the platform's own image formats.
        LinuxUiBridge.SetClipboardPng = png => Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var clipboard = getActiveWindow?.Invoke()?.Clipboard;
                if (clipboard == null || png == null) return;
                using var stream = new System.IO.MemoryStream(png);
                var bitmap = new Avalonia.Media.Imaging.Bitmap(stream);
                await Avalonia.Input.Platform.ClipboardExtensions.SetBitmapAsync(clipboard, bitmap);
            }
            catch (Exception ex) { LiveSplit.Options.Log.Error(ex); }
        });
    }

    private static T RunModalOnUi<T>(Func<Window> getWindow, Func<Window, Task<T>> showAsync, T fallback)
    {
        Window owner = getWindow?.Invoke();
        if (owner == null) return fallback;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            return Dispatcher.UIThread.InvokeAsync(() => showAsync(owner)).GetAwaiter().GetResult();
        }

        // Synchronous modal pump inside UI thread for legacy WinForms ShowDialog callers
        var frame = new DispatcherFrame();
        T result = fallback;
        _ = showAsync(owner).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully) result = t.Result;
            frame.Continue = false;
        }, TaskScheduler.Default);
        Dispatcher.UIThread.PushFrame(frame);
        return result;
    }

    public static List<FilePickerFileType> ParseWinFormsFilter(string filter)
    {
        var list = new List<FilePickerFileType>();
        if (!string.IsNullOrWhiteSpace(filter))
        {
            string[] parts = filter.Split('|');
            for (int i = 0; i + 1 < parts.Length; i += 2)
            {
                string name = parts[i].Trim();
                string[] patterns = parts[i + 1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                list.Add(new FilePickerFileType(name) { Patterns = patterns });
            }
        }

        if (list.Count == 0)
        {
            list.Add(FilePickerFileTypes.All);
        }

        return list;
    }
}
