using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LiveSplit.Linux.Compat;
using LiveSplit.Linux.UI.Core;
using LiveSplit.Model;
using LiveSplit.Options;
using LiveSplit.Web.Share;
using SpeedrunComSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using WF = System.Windows.Forms;

namespace LiveSplit.Linux.UI.Views;

/// <summary>
/// Upstream MetadataControl, the "Additional Info" tab of the splits editor: the speedrun.com region, platform,
/// emulator and variables of the run, the category rules, "Associate with Speedrun.com..." and "Submit Run...".
/// speedrun.com is asked on a worker thread; the panel fills in when the answer arrives.
/// </summary>
public sealed class SpeedrunComMetadataPanel : UserControl
{
    private readonly IRun _run;
    private readonly Func<Window> _owner;
    private readonly StackPanel _content = new() { Spacing = 8, Margin = new Thickness(10) };
    private readonly Button _associate = new() { MinWidth = 220 };
    private readonly Button _submit = new() { Content = L10n.T("Submit Run..."), MinWidth = 140 };
    private int _generation;

    public event Action MetadataChanged;

    public SpeedrunComMetadataPanel(IRun run, Func<Window> owner)
    {
        _run = run;
        _owner = owner;
        _associate.Click += async (_, _) => await AssociateOrShowAsync();
        _submit.Click += async (_, _) => await SubmitAsync();
        Content = new ScrollViewer { Content = _content };
    }

    private RunMetadata Metadata => _run.Metadata;

    /// <summary>Reads the game from speedrun.com again (the game name may have changed) and rebuilds the panel.</summary>
    public async void Refresh()
    {
        int generation = ++_generation;
        _content.Children.Clear();
        _content.Children.Add(new TextBlock { Text = L10n.T("Loading information from speedrun.com..."), Foreground = Brushes.Gray });

        Game game = null;
        Category category = null;
        List<(Variable Variable, string[] Values)> variables = [];
        try
        {
            (game, category, variables) = await Task.Run(() =>
            {
                Game g = Metadata.Game;
                Category c = g != null ? Metadata.Category : null;
                var v = g != null
                    ? Metadata.VariableValues.Keys.Select(x => (x, x.Values.Select(y => y.Value).ToArray())).ToList()
                    : [];
                return (g, c, v);
            });
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
        if (generation != _generation) return;

        _content.Children.Clear();
        if (game == null)
        {
            _content.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(_run.GameName)
                    ? L10n.T("Enter the game name to load its speedrun.com information.")
                    : L10n.T("This game was not found on speedrun.com."),
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10, RowSpacing = 6 };
        int row = 0;
        void AddRow(string label, Control control)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(text, row);
            grid.Children.Add(text);
            Grid.SetRow(control, row);
            Grid.SetColumn(control, 1);
            grid.Children.Add(control);
            row++;
        }

        AddRow(L10n.T("Region:"), Choice([.. game.Regions.Select(x => x.Name)], Metadata.RegionName, value => Metadata.RegionName = value));
        AddRow(L10n.T("Platform:"), Choice([.. game.Platforms.Select(x => x.Name)], Metadata.PlatformName, value => Metadata.PlatformName = value));
        if (game.Ruleset?.EmulatorsAllowed == true)
        {
            var emulator = new CheckBox { Content = L10n.T("Uses Emulator"), IsChecked = Metadata.UsesEmulator };
            emulator.IsCheckedChanged += (_, _) => { Metadata.UsesEmulator = emulator.IsChecked == true; Changed(); };
            AddRow(string.Empty, emulator);
        }
        foreach ((Variable variable, string[] values) in variables)
        {
            string current = Metadata.VariableValueNames.TryGetValue(variable.Name, out string v) ? v : string.Empty;
            Control control = variable.IsUserDefined
                ? UserDefined(variable, current)
                : Choice(values, current, value => SetVariable(variable, value));
            AddRow(variable.Name + ":", control);
        }
        _content.Children.Add(grid);

        _content.Children.Add(new TextBlock { Text = L10n.T("Rules:"), Margin = new Thickness(0, 6, 0, 0) });
        _content.Children.Add(new TextBox
        {
            Text = RulesText(game, category),
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            MinHeight = 120,
            MaxHeight = 260,
        });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        buttons.Children.Add(_associate);
        buttons.Children.Add(_submit);
        _content.Children.Add(buttons);
        RefreshAssociateButton();
    }

    private ComboBox Choice(string[] values, string current, Action<string> set)
    {
        var items = new List<string> { string.Empty };
        items.AddRange(values);
        var box = new ComboBox { ItemsSource = items, HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = values.Length > 0 };
        box.SelectedItem = items.Contains(current ?? string.Empty) ? current ?? string.Empty : string.Empty;
        box.SelectionChanged += (_, _) => { set(box.SelectedItem as string ?? string.Empty); Changed(); };
        return box;
    }

    private TextBox UserDefined(Variable variable, string current)
    {
        var box = new TextBox { Text = current };
        box.LostFocus += (_, _) => { SetVariable(variable, box.Text ?? string.Empty); Changed(); };
        return box;
    }

    // Upstream MetadataControl.VariableBinding.Value.
    private void SetVariable(Variable variable, string value)
    {
        VariableValue choice = variable.Values.FirstOrDefault(x => x.Value == value);
        string variableValue = choice?.Value ?? (variable.IsUserDefined && !string.IsNullOrEmpty(value) ? value : null);
        if (variableValue == null) Metadata.VariableValueNames.Remove(variable.Name);
        else Metadata.VariableValueNames[variable.Name] = variableValue;
    }

    private void Changed()
    {
        _run.HasChanged = true;
        RefreshAssociateButton();
        MetadataChanged?.Invoke();
    }

    private static readonly Regex BbCode = new(@"\[/?[a-zA-Z*]+(=[^\]]*)?\]", RegexOptions.Compiled);

    // Upstream refreshRules: the game's timing and video requirements, then the category rules (BBCode as text).
    private static string RulesText(Game game, Category category)
    {
        var rules = new List<string>();
        if (game.Ruleset.DefaultTimingMethod != SpeedrunComSharp.TimingMethod.RealTime)
        {
            rules.Add(game.Ruleset.DefaultTimingMethod == SpeedrunComSharp.TimingMethod.RealTimeWithoutLoads
                ? L10n.T("are timed without the loading times")
                : L10n.T("are timed with the Game Time"));
        }
        if (game.Ruleset.RequiresVideo) rules.Add(L10n.T("require video proof"));

        var text = new StringBuilder();
        if (rules.Count > 0)
        {
            text.Append(L10n.T("Runs of this game "));
            for (int i = 0; i < rules.Count; i++)
            {
                if (i > 0) text.Append(i == rules.Count - 1 ? L10n.T(" and ") : ", ");
                text.Append(rules[i]);
            }
            text.AppendLine(".").AppendLine();
        }
        if (category != null) text.Append(BbCode.Replace(category.Rules ?? string.Empty, string.Empty));
        return text.ToString();
    }

    private void RefreshAssociateButton()
    {
        bool associated = !string.IsNullOrEmpty(Metadata.RunID);
        _associate.Content = L10n.T(associated ? "Show on Speedrun.com..." : "Associate with Speedrun.com...");
        _submit.IsEnabled = !associated;
    }

    private async Task AssociateOrShowAsync()
    {
        if (!string.IsNullOrEmpty(Metadata.RunID))
        {
            try
            {
                Uri link = await Task.Run(() => Metadata.Run?.WebLink);
                if (link != null) LinuxUiBridge.OpenUrl(link.AbsoluteUri);
            }
            catch (Exception ex) { Log.Error(ex); }
            return;
        }

        Window owner = _owner();
        string[] url = await new InputBoxWindow("Enter Speedrun.com URL", ["Speedrun.com Run URL:"], [string.Empty]).ShowDialog<string[]>(owner);
        if (url == null || string.IsNullOrWhiteSpace(url[0])) return;
        try
        {
            SpeedrunComSharp.Run run = await Task.Run(() => SpeedrunCom.Client.Runs.GetRunFromSiteUri(url[0].Trim()));
            if (run == null)
            {
                await Message(owner, "Invalid URL", "The URL provided is not a valid speedrun.com Run URL.");
                return;
            }
            _run.PatchRun(run);
            _run.HasChanged = true;
            MetadataChanged?.Invoke();
            Refresh();
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            await Message(owner, "Error", "The run could not be associated.");
        }
    }

    private async Task SubmitAsync()
    {
        Window owner = _owner();
        if (!SpeedrunCom.ValidateRun(_run, out string reason))
        {
            await Message(owner, "Submitting Failed", reason);
            return;
        }
        if (await SpeedrunComSubmitWindow.ShowAsync(owner, Metadata))
        {
            MetadataChanged?.Invoke();
            RefreshAssociateButton();
        }
    }

    internal static Task<WF.DialogResult> Message(Window owner, string caption, string text)
        => new MessageBoxWindow(L10n.T(caption), L10n.T(text), WF.MessageBoxButtons.OK).ShowDialog<WF.DialogResult>(owner);
}

/// <summary>
/// Upstream SpeedrunComSubmitDialog: video, comment, the date when the PB has none, and the times the game's
/// leaderboards use but the splits do not have. Submits with the speedrun.com API key (asked once).
/// </summary>
public sealed class SpeedrunComSubmitWindow : Window
{
    private readonly RunMetadata _metadata;
    private readonly TextBox _video = new();
    private readonly TextBox _comment = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 80 };
    private readonly CalendarDatePicker _date;
    private readonly TextBox _withoutLoads;
    private readonly TextBox _gameTime;
    private readonly Button _submitButton = new() { MinWidth = 90, IsDefault = true };

    public static async Task<bool> ShowAsync(Window owner, RunMetadata metadata)
    {
        Game game = await Task.Run(() => metadata.Game);
        if (game == null) return false;
        return await new SpeedrunComSubmitWindow(metadata, game).ShowDialog<bool>(owner);
    }

    private SpeedrunComSubmitWindow(RunMetadata metadata, Game game)
    {
        _metadata = metadata;
        Title = L10n.T("Submitting to Speedrun.com");
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10, RowSpacing = 8, Margin = new Thickness(16) };
        int row = 0;
        void AddRow(string label, Control control)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var text = new TextBlock { Text = L10n.T(label), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(text, row);
            grid.Children.Add(text);
            Grid.SetRow(control, row);
            Grid.SetColumn(control, 1);
            grid.Children.Add(control);
            row++;
        }

        AddRow("Video:", _video);
        AddRow("Comment:", _comment);
        if (!SpeedrunCom.FindPersonalBestAttemptDate(metadata.LiveSplitRun).HasValue)
        {
            _date = new CalendarDatePicker { SelectedDate = DateTime.Today, HorizontalAlignment = HorizontalAlignment.Stretch };
            AddRow("Date:", _date);
        }

        Time runTime = metadata.LiveSplitRun[^1].PersonalBestSplitTime;
        var methods = game.Ruleset.TimingMethods;
        bool usesGameTime = methods.Contains(SpeedrunComSharp.TimingMethod.GameTime);
        bool usesWithoutLoads = methods.Contains(SpeedrunComSharp.TimingMethod.RealTimeWithoutLoads);
        if (!runTime.GameTime.HasValue || (usesGameTime && usesWithoutLoads))
        {
            if (usesWithoutLoads)
            {
                _withoutLoads = new TextBox();
                AddRow("Without Loads:", _withoutLoads);
            }
            if (usesGameTime)
            {
                _gameTime = new TextBox();
                AddRow("Game Time:", _gameTime);
            }
        }

        _submitButton.Content = L10n.T("Submit");
        _submitButton.Click += async (_, _) => await SubmitAsync();
        var cancel = new Button { Content = L10n.T("Cancel"), MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(_submitButton);
        buttons.Children.Add(cancel);
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Grid.SetRow(buttons, row);
        Grid.SetColumnSpan(buttons, 2);
        grid.Children.Add(buttons);
        Content = grid;
    }

    private async Task SubmitAsync()
    {
        Uri videoUri = null;
        string videoText = _video.Text?.Trim() ?? string.Empty;
        if (videoText.Length > 0)
        {
            if (!videoText.StartsWith("http", StringComparison.OrdinalIgnoreCase)) videoText = "http://" + videoText;
            if (!Uri.IsWellFormedUriString(videoText, UriKind.Absolute))
            {
                await SpeedrunComMetadataPanel.Message(this, "Submitting Failed", "You didn't provide a valid Video URL.");
                return;
            }
            videoUri = new Uri(videoText);
        }

        DateTime? date = null;
        if (_date != null)
        {
            DateTime day = _date.SelectedDate ?? DateTime.Today;
            date = new DateTime(day.Year, day.Month, day.Day, 0, 0, 0, DateTimeKind.Utc);
        }

        if (_gameTime != null)
        {
            try { PatchGameTime(TimeSpanParser.ParseNullable(_gameTime.Text)); }
            catch
            {
                await SpeedrunComMetadataPanel.Message(this, "Submitting Failed", "You didn't enter a valid Game Time.");
                return;
            }
        }

        TimeSpan? withoutLoads = null;
        if (_withoutLoads != null)
        {
            try
            {
                withoutLoads = TimeSpanParser.ParseNullable(_withoutLoads.Text);
                PatchGameTime(withoutLoads);
            }
            catch
            {
                await SpeedrunComMetadataPanel.Message(this, "Submitting Failed", "You didn't enter a valid Real Time without Loads.");
                return;
            }
        }

        string comment = _comment.Text ?? string.Empty;
        _submitButton.IsEnabled = false;
        (bool submitted, string reason, Uri link) = await Task.Run(() =>
        {
            bool ok = SpeedrunCom.SubmitRun(_metadata.LiveSplitRun, out string why, comment: comment, videoUri: videoUri, date: date, withoutLoads: withoutLoads);
            Uri web = null;
            if (ok)
            {
                try { web = _metadata.Run?.WebLink; } catch (Exception ex) { Log.Error(ex); }
            }
            return (ok, why, web);
        });
        _submitButton.IsEnabled = true;

        if (submitted)
        {
            if (link != null) LinuxUiBridge.OpenUrl(link.AbsoluteUri);
            Close(true);
        }
        else
        {
            await SpeedrunComMetadataPanel.Message(this, "Submitting Failed", reason ?? string.Empty);
        }
    }

    // Upstream patchGameTime: the PB gets the entered time when it has no Game Time, and so does its attempt.
    private void PatchGameTime(TimeSpan? gameTime)
    {
        if (!gameTime.HasValue) return;
        IRun run = _metadata.LiveSplitRun;
        ISegment lastSplit = run[^1];
        Time runTime = lastSplit.PersonalBestSplitTime;
        if (runTime.GameTime.HasValue) return;

        Attempt attempt = run.AttemptHistory.FirstOrDefault(x => x.Time.GameTime == runTime.GameTime && x.Time.RealTime == runTime.RealTime);
        runTime.GameTime = gameTime;
        if (attempt.Time.RealTime.HasValue)
        {
            run.AttemptHistory.Remove(attempt);
            attempt.Time = runTime;
            run.AttemptHistory = [.. run.AttemptHistory.Append(attempt).OrderBy(x => x.Index)];
        }
        lastSplit.PersonalBestSplitTime = runTime;
    }
}

/// <summary>Upstream SpeedrunComRunUploadPlatform for "Share...": validates, then opens the submit window.</summary>
public sealed class SpeedrunComSharePlatform(Func<Window> owner) : IRunUploadPlatform
{
    public ISettings Settings { get; set; }
    public string PlatformName => "Speedrun.com";
    public string Description => "Speedrun.com is a site intended to provide centralized leaderboards for speedrunning.";
    public bool VerifyLogin() => true;

    // Called on a worker thread by ShareRunWindow: the windows are shown on the UI thread and waited for here.
    public bool SubmitRun(IRun run, Func<System.Drawing.Image> screenShotFunction = null, LiveSplit.Model.TimingMethod method = LiveSplit.Model.TimingMethod.RealTime, string comment = "", params string[] additionalParams)
    {
        if (!SpeedrunCom.ValidateRun(run.Metadata.LiveSplitRun, out string reason))
        {
            Dispatcher.UIThread.InvokeAsync(() => SpeedrunComMetadataPanel.Message(owner(), "Submitting Failed", reason)).GetAwaiter().GetResult();
            return false;
        }
        return Dispatcher.UIThread.InvokeAsync(() => SpeedrunComSubmitWindow.ShowAsync(owner(), run.Metadata)).GetAwaiter().GetResult();
    }
}
