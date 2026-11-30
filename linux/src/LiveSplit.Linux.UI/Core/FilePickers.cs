using Avalonia.Controls;
using Avalonia.Platform.Storage;
using LiveSplit.Linux.UI.Bridge;
using LiveSplit.Linux.UI.Views;
using LiveSplit.Options;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using WF = System.Windows.Forms;

namespace LiveSplit.Linux.UI.Core;

/// <summary>
/// Crash-safe wrappers around Avalonia's file pickers.
/// <para>
/// When the LiveSplit binary carries file capabilities (<c>setcap cap_sys_ptrace=eip</c>, needed by auto-splitters),
/// the kernel marks the process non-dumpable and xdg-desktop-portal can no longer open <c>/proc/&lt;pid&gt;/root</c>,
/// so every portal FileChooser request fails with <c>org.freedesktop.DBus.Error.AccessDenied</c>.
/// In that case <see cref="Program"/> switches Avalonia to the in-process GTK picker; these wrappers additionally make
/// sure that any remaining picker failure is logged and reported instead of terminating the application.
/// </para>
/// </summary>
public static class FilePickers
{
    public static async Task<string> OpenAsync(TopLevel owner, string title, string filter)
    {
        try
        {
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
                FileTypeFilter = AvaloniaKeyMapper.ParseWinFormsFilter(filter)
            });
            return files?.FirstOrDefault()?.TryGetLocalPath();
        }
        catch (Exception ex)
        {
            await ReportFailureAsync(owner, ex);
            return null;
        }
    }

    public static async Task<string> SaveAsync(TopLevel owner, string title, string filter, string suggestedFileName, string defaultExtension = null)
    {
        try
        {
            var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = title,
                SuggestedFileName = SanitizeFileName(suggestedFileName),
                DefaultExtension = defaultExtension,
                FileTypeChoices = AvaloniaKeyMapper.ParseWinFormsFilter(filter)
            });
            return file?.TryGetLocalPath();
        }
        catch (Exception ex)
        {
            await ReportFailureAsync(owner, ex);
            return null;
        }
    }

    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return name;
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(c, '_');
        }
        return name;
    }

    private static async Task ReportFailureAsync(TopLevel owner, Exception ex)
    {
        Log.Error(ex);
        if (owner is not Window window) return;
        try
        {
            string message = string.Format(CultureInfo.InvariantCulture,
                "{0}\n\n{1}",
                L10n.T("Could not open the file dialog."),
                ex.Message);
            await new MessageBoxWindow(L10n.T("Error"), message, WF.MessageBoxButtons.OK).ShowDialog<WF.DialogResult>(window);
        }
        catch (Exception inner)
        {
            Log.Error(inner);
        }
    }
}
