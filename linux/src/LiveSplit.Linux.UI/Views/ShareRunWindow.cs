using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LiveSplit.Linux.UI.Core;
using LiveSplit.Model;
using LiveSplit.Options;
using LiveSplit.TimeFormatters;
using LiveSplit.Web.Share;
using System;
using System.Collections.Generic;
using Image = System.Drawing.Image;
using System.Linq;
using System.Threading.Tasks;
using WF = System.Windows.Forms;

namespace LiveSplit.Linux.UI.Views;

/// <summary>
/// Upstream ShareRunDialog ("Run Sharer"): pick a platform, write the text with $placeholders, share.
/// The platforms are upstream's (LiveSplit.Web.Share); on Linux their prompts, file dialogs, clipboard and
/// browser go through LinuxUiBridge. Speedrun.com is offered when the run has a personal best.
/// </summary>
public sealed class ShareRunWindow : Window
{
    private const string PlatformX = "X (Twitter)";
    private const string PlatformBluesky = "Bluesky";
    private const string PlatformSpeedrunCom = "Speedrun.com";
    private const string PlatformTwitch = "Twitch";
    private const string PlatformScreenshot = "Screenshot";
    private const string PlatformImgur = "Imgur";
    private const string PlatformExcel = "Excel";

    private readonly LiveSplitState _state;
    private readonly IRun _run;
    private readonly ISettings _settings;
    private readonly Func<Image> _screenshot;
    private readonly Func<IRun, IRunUploadPlatform> _speedrunCom;

    private readonly ComboBox _platforms = new() { MinWidth = 200 };
    private readonly TextBlock _description = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 64 };
    private readonly TextBox _notes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 90 };
    private readonly Button _share = new() { MinWidth = 90, IsDefault = true };
    private readonly Button _preview = new() { MinWidth = 90 };
    private readonly Dictionary<string, Button> _inserts = [];
    private IRunUploadPlatform _current;

    /// <param name="state">A clone of the timer's state: an ended attempt becomes the personal best in it.</param>
    /// <param name="speedrunCom">The speedrun.com submitter for this run, or null when it is not available.</param>
    public ShareRunWindow(LiveSplitState state, ISettings settings, Func<Image> screenshot, Func<IRun, IRunUploadPlatform> speedrunCom = null)
    {
        _state = state;
        if (_state.CurrentPhase == TimerPhase.Ended)
        {
            new TimerModel { CurrentState = _state }.ResetAndSetAttemptAsPB();
        }
        _run = _state.Run;
        _settings = settings;
        _screenshot = screenshot;
        _speedrunCom = speedrunCom;

        Title = L10n.T("Run Sharer");
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var platforms = new List<string> { PlatformX, PlatformBluesky };
        if (_speedrunCom != null && _state.CurrentPhase is TimerPhase.NotRunning or TimerPhase.Ended
            && _run.LastOrDefault()?.PersonalBestSplitTime.RealTime.HasValue == true)
        {
            platforms.Add(PlatformSpeedrunCom);
        }
        platforms.AddRange([PlatformTwitch, PlatformScreenshot, PlatformImgur, PlatformExcel]);
        _platforms.ItemsSource = platforms;
        _platforms.SelectionChanged += (_, _) => SelectPlatform();

        var insertBar = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach ((string label, string token) in new[]
        {
            ("Game", "$game"), ("Category", "$category"), ("Title", "$title"), ("PB", "$pb"),
            ("Split Name", "$splitname"), ("Delta Time", "$delta"), ("Split Time", "$splittime"), ("Stream Link", "$stream"),
        })
        {
            var button = new Button { Content = L10n.T(label), Margin = new Thickness(0, 0, 6, 6) };
            button.Click += (_, _) => Insert(token);
            _inserts[token] = button;
            insertBar.Children.Add(button);
        }

        _preview.Content = L10n.T("Preview...");
        _preview.Click += async (_, _) =>
            await new MessageBoxWindow(L10n.T("Preview"), FormatNotes(_notes.Text ?? string.Empty), WF.MessageBoxButtons.OK).ShowDialog<WF.DialogResult>(this);
        _share.Content = L10n.T("Share");
        _share.Click += async (_, _) => await ShareAsync();
        var close = new Button { Content = L10n.T("Close"), MinWidth = 90, IsCancel = true };
        close.Click += (_, _) => Close();

        var grid = new Grid
        {
            Margin = new Thickness(16),
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto"),
            ColumnSpacing = 10,
            RowSpacing = 8,
        };
        AddRow(grid, 0, L10n.T("Platform:"), _platforms);
        Grid.SetRow(_description, 1);
        Grid.SetColumn(_description, 1);
        grid.Children.Add(_description);
        AddRow(grid, 2, L10n.T("Text:"), _notes);
        AddRow(grid, 3, L10n.T("Insert:"), insertBar);

        var buttons = new DockPanel();
        DockPanel.SetDock(_preview, Dock.Left);
        buttons.Children.Add(_preview);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(_share);
        right.Children.Add(close);
        buttons.Children.Add(right);
        Grid.SetRow(buttons, 4);
        Grid.SetColumnSpan(buttons, 2);
        grid.Children.Add(buttons);
        Content = grid;

        _platforms.SelectedIndex = 0;
    }

    private static void AddRow(Grid grid, int row, string label, Control control)
    {
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 0, 0) };
        Grid.SetRow(text, row);
        grid.Children.Add(text);
        Grid.SetRow(control, row);
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
    }

    private void SelectPlatform()
    {
        string name = _platforms.SelectedItem as string;
        _current = name switch
        {
            PlatformX => Twitter.Instance,
            PlatformBluesky => Bluesky.Instance,
            PlatformTwitch => Twitch.Instance,
            PlatformScreenshot => Screenshot.Instance,
            PlatformImgur => Imgur.Instance,
            PlatformExcel => Excel.Instance,
            PlatformSpeedrunCom => _speedrunCom?.Invoke(_run),
            _ => null,
        };
        if (_current == null) return;
        _current.Settings = _settings;

        bool text = _current == Twitter.Instance || _current == Bluesky.Instance || _current == Twitch.Instance || _current == Imgur.Instance;
        _notes.IsEnabled = _preview.IsEnabled = text;
        foreach (Button button in _inserts.Values) button.IsEnabled = text;
        if (text)
        {
            if (_state.CurrentPhase is TimerPhase.Ended or TimerPhase.NotRunning || _state.CurrentSplitIndex == 0)
            {
                _inserts["$delta"].IsEnabled = _inserts["$splitname"].IsEnabled = _inserts["$splittime"].IsEnabled = false;
            }
            if (_run[^1].PersonalBestSplitTime[_state.CurrentTimingMethod] == null) _inserts["$pb"].IsEnabled = false;
            if (string.IsNullOrEmpty(_run.GameName)) _inserts["$game"].IsEnabled = false;
            if (string.IsNullOrEmpty(_run.CategoryName)) _inserts["$category"].IsEnabled = false;
            if (string.IsNullOrEmpty(_run.GameName) && string.IsNullOrEmpty(_run.CategoryName)) _inserts["$title"].IsEnabled = false;
        }

        _description.Text = L10n.T(_current.Description.Replace("\r\n", "\n").Trim());
        RefreshNotes();
    }

    private bool Finished => _state.CurrentPhase is TimerPhase.NotRunning or TimerPhase.Ended;

    private void RefreshNotes()
    {
        ShareSettings share = ShareSettings.Default;
        if (_current == Twitter.Instance || _current == Bluesky.Instance)
        {
            bool x = _current == Twitter.Instance;
            string format = Finished
                ? (x ? share.TwitterFormat : share.BlueskyFormat)
                : (x ? share.TwitterFormatRunning : share.BlueskyFormatRunning);
            _notes.Text = string.IsNullOrEmpty(format) ? (Finished ? "I got a $pb in $title." : "I'm $delta in $title.") : format;
        }
        else if (_current == Twitch.Instance)
        {
            _notes.Text = string.IsNullOrEmpty(share.TwitchFormat) ? "$title Speedrun" : share.TwitchFormat;
        }
        else
        {
            _notes.Text = string.Empty;
        }
    }

    private void SaveNotesFormat()
    {
        ShareSettings share = ShareSettings.Default;
        string text = _notes.Text ?? string.Empty;
        if (_current == Twitter.Instance)
        {
            if (Finished) share.TwitterFormat = text; else share.TwitterFormatRunning = text;
        }
        else if (_current == Bluesky.Instance)
        {
            if (Finished) share.BlueskyFormat = text; else share.BlueskyFormatRunning = text;
        }
        else if (_current == Twitch.Instance)
        {
            share.TwitchFormat = text;
        }
        else
        {
            return;
        }
        share.Save();
    }

    private string FormatNotes(string text)
    {
        var timeFormatter = new RegularTimeFormatter(TimeAccuracy.Seconds);
        var deltaFormatter = new DeltaTimeFormatter();
        TimingMethod method = _state.CurrentTimingMethod;

        string splitName = "", splitTime = "-", delta = "-";
        if (_state.CurrentPhase is TimerPhase.Running or TimerPhase.Paused && _state.CurrentSplitIndex > 0)
        {
            ISegment last = _run[_state.CurrentSplitIndex - 1];
            splitName = last.Name ?? "";
            splitTime = timeFormatter.Format(last.SplitTime[method]);
            delta = deltaFormatter.Format(last.SplitTime[method] - last.PersonalBestSplitTime[method]);
        }

        string stream = "";
        if (text.Contains("$stream"))
        {
            try
            {
                if (Twitch.Instance.IsLoggedIn || Twitch.Instance.VerifyLogin(true))
                    stream = $"http://twitch.tv/{Twitch.Instance.ChannelName}";
            }
            catch (Exception ex)
            {
                Log.Error(ex);
            }
        }

        return text
            .Replace("$game", _run.GameName ?? "")
            .Replace("$category", _run.GetExtendedCategoryName())
            .Replace("$title", _run.GetExtendedName())
            .Replace("$pb", timeFormatter.Format(_run[^1].PersonalBestSplitTime[method]) ?? "")
            .Replace("$splitname", splitName)
            .Replace("$splittime", splitTime)
            .Replace("$delta", delta)
            .Replace("$stream", stream);
    }

    private void Insert(string token)
    {
        string text = _notes.Text ?? string.Empty;
        int at = Math.Clamp(_notes.CaretIndex, 0, text.Length);
        _notes.Text = text.Insert(at, token);
        _notes.CaretIndex = at + token.Length;
        _notes.Focus();
    }

    private async Task ShareAsync()
    {
        IRunUploadPlatform platform = _current;
        if (platform == null) return;
        string notes = FormatNotes(_notes.Text ?? string.Empty);
        SaveNotesFormat();

        // The screenshot is taken here, on the UI thread, before the platform runs on a worker thread.
        Image shot = null;
        try { shot = _screenshot?.Invoke(); }
        catch (Exception ex) { Log.Error(ex); }

        _share.IsEnabled = false;
        bool? shared;
        try
        {
            shared = await Task.Run(() =>
            {
                if (!platform.VerifyLogin()) return (bool?)null;
                return platform.SubmitRun(_run, () => shot, _state.CurrentTimingMethod, notes);
            });
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            shared = false;
        }
        finally
        {
            _share.IsEnabled = true;
        }

        if (shared == null)
        {
            await new MessageBoxWindow(L10n.T("Error"), L10n.T("Your login information seems to be incorrect."), WF.MessageBoxButtons.OK).ShowDialog<WF.DialogResult>(this);
        }
        else if (shared == true)
        {
            await new MessageBoxWindow(L10n.T("Run Shared"), string.Format(L10n.T("Your run was successfully shared to {0}."), platform.PlatformName), WF.MessageBoxButtons.OK).ShowDialog<WF.DialogResult>(this);
        }
        else
        {
            await new MessageBoxWindow(L10n.T("Error"), L10n.T("The run could not be shared."), WF.MessageBoxButtons.OK).ShowDialog<WF.DialogResult>(this);
        }
    }
}
