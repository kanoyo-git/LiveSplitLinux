using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LiveSplit.Racetime.Controller;
using LiveSplit.Racetime.Model;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

namespace LiveSplit.Racetime.View
{
    /// <summary>
    /// Upstream ChannelForm: a race's window. Upstream shows racetime.gg's own LiveSplit page in WebView2, which
    /// Linux does not have, so this window is native: the race, its entrants, the chat, and the race actions.
    /// The channel (upstream RacetimeChannel) does the work: websocket, commands, timer sync, race comparisons.
    /// </summary>
    public class ChannelForm
    {
        public RacetimeChannel Channel { get; }

        public ChannelForm(RacetimeChannel channel, string channelId, bool alwaysOnTop = true)
        {
            Channel = channel;
            Dispatcher.UIThread.Post(() => new RacetimeChannelWindow(channel, channelId, alwaysOnTop).Show());
        }
    }

    internal sealed class RacetimeChannelWindow : Window
    {
        private static string T(string source) => LiveSplit.Localization.UiLocalizer.Translate(source, LiveSplit.Localization.LanguageResolver.ResolveCurrentCultureLanguage());

        private readonly RacetimeChannel _channel;
        private readonly ObservableCollection<Control> _chat = [];
        private readonly ScrollViewer _chatScroll;
        private readonly StackPanel _entrants = new() { Spacing = 2 };
        private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
        private readonly TextBlock _info = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Gray };
        private readonly TextBox _input = new() { Watermark = T("Message or .command") };
        private readonly Dictionary<string, Button> _actions = [];
        private bool _closingConfirmed;

        public RacetimeChannelWindow(RacetimeChannel channel, string channelId, bool alwaysOnTop)
        {
            _channel = channel;
            Topmost = alwaysOnTop;
            Width = 760;
            Height = 560;
            MinWidth = 520;
            MinHeight = 360;
            Title = T("Connecting to ") + channelId[(channelId.IndexOf('/') + 1)..];

            // A plain scrolling feed (a ListBox would make the lines selectable).
            _chatScroll = new ScrollViewer { Content = new ItemsControl { ItemsSource = _chat }, Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), Padding = new Thickness(8) };
            var send = new Button { Content = T("Send"), MinWidth = 70, IsDefault = true };
            send.Click += (_, _) => SendInput();

            var actions = new WrapPanel();
            foreach ((string label, Action run) in new (string, Action)[]
            {
                ("Join", channel.Enter), ("Ready", channel.Ready), ("Not Ready", channel.Unready), ("Leave", channel.Quit),
                ("Done", channel.Done), ("Undo Done", channel.Undone), ("Forfeit", channel.Forfeit),
            })
            {
                var button = new Button { Content = T(label), Margin = new Thickness(0, 0, 6, 6) };
                button.Click += (_, _) => { try { run(); } catch (Exception ex) { LiveSplit.Options.Log.Error(ex); } };
                _actions[label] = button;
                actions.Children.Add(button);
            }

            var inputRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            DockPanel.SetDock(send, Dock.Right);
            send.Margin = new Thickness(6, 0, 0, 0);
            inputRow.Children.Add(send);
            inputRow.Children.Add(_input);

            var chatColumn = new DockPanel();
            DockPanel.SetDock(inputRow, Dock.Bottom);
            chatColumn.Children.Add(inputRow);
            chatColumn.Children.Add(_chatScroll);

            var side = new StackPanel { Spacing = 6, Margin = new Thickness(10, 0, 0, 0), Width = 220 };
            side.Children.Add(new TextBlock { Text = T("Entrants"), FontWeight = FontWeight.SemiBold });
            side.Children.Add(new ScrollViewer { Content = _entrants, MaxHeight = 380 });

            var body = new DockPanel();
            DockPanel.SetDock(side, Dock.Right);
            body.Children.Add(side);
            body.Children.Add(chatColumn);

            var top = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 0, 8) };
            top.Children.Add(_status);
            top.Children.Add(_info);
            top.Children.Add(actions);

            var root = new DockPanel { Margin = new Thickness(12) };
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);
            root.Children.Add(body);
            Content = root;

            _input.KeyDown += (_, e) =>
            {
                if (e.Key == Avalonia.Input.Key.Enter) { SendInput(); e.Handled = true; }
            };

            channel.RaceChanged += OnRaceChanged;
            channel.MessageReceived += OnMessages;
            channel.Disconnected += OnDisconnected;
            channel.AuthenticationFailed += OnAuthenticationFailed;
            channel.Kicked += OnKicked;
            Closing += OnClosing;
            Closed += (_, _) =>
            {
                channel.RaceChanged -= OnRaceChanged;
                channel.MessageReceived -= OnMessages;
                channel.Disconnected -= OnDisconnected;
                channel.AuthenticationFailed -= OnAuthenticationFailed;
                channel.Kicked -= OnKicked;
            };

            AddLine("LiveSplit", T("Connecting to racetime.gg... The first time, your browser asks you to log in."), Brushes.Gray);
            RefreshRace();
            Task.Run(() => channel.Connect(channelId));
        }

        private void SendInput()
        {
            string text = _input.Text?.Trim();
            if (string.IsNullOrEmpty(text)) return;
            _input.Text = string.Empty;
            try { _channel.SendChannelMessage(text); }
            catch (Exception ex) { LiveSplit.Options.Log.Error(ex); }
        }

        private void OnRaceChanged(object sender, EventArgs e) => Dispatcher.UIThread.Post(RefreshRace);

        private void OnDisconnected(object sender, EventArgs e) => Dispatcher.UIThread.Post(() => Title = T("Disconnected"));

        private void OnAuthenticationFailed(object sender, EventArgs e)
            => Dispatcher.UIThread.Post(() => AddLine("LiveSplit", T("Logging in to racetime.gg failed."), Brushes.IndianRed));

        private void OnKicked(object sender, EventArgs e)
            => Dispatcher.UIThread.Post(() => AddLine("LiveSplit", T("You were removed from this race."), Brushes.IndianRed));

        private void OnMessages(object sender, IEnumerable<ChatMessage> messages)
        {
            var list = messages?.ToList() ?? [];
            Dispatcher.UIThread.Post(() =>
            {
                foreach (ChatMessage message in list)
                {
                    if (message.Type == MessageType.SplitUpdate || string.IsNullOrEmpty(message.Message)) continue;
                    IBrush brush = message.Type switch
                    {
                        MessageType.Error => Brushes.IndianRed,
                        MessageType.System or MessageType.Race or MessageType.LiveSplit => Brushes.Gray,
                        MessageType.Bot => Brushes.MediumPurple,
                        _ => message.Highlight ? Brushes.Gold : null,
                    };
                    string user = message.Type == MessageType.User ? message.User?.Name : null;
                    AddLine(user, message.Message, brush, message.Posted);
                }
            });
        }

        private void AddLine(string user, string text, IBrush brush, DateTime? posted = null)
        {
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2) };
            // ChatMessage.Posted is already local time.
            string time = (posted ?? DateTime.Now).ToString("HH:mm");
            line.Inlines!.Add(new Avalonia.Controls.Documents.Run(time + "  ") { Foreground = Brushes.Gray });
            if (!string.IsNullOrEmpty(user))
                line.Inlines.Add(new Avalonia.Controls.Documents.Run(user + ": ") { FontWeight = FontWeight.SemiBold });
            var run = new Avalonia.Controls.Documents.Run(text);
            if (brush != null) run.Foreground = brush;
            line.Inlines.Add(run);
            _chat.Add(line);
            while (_chat.Count > 500) _chat.RemoveAt(0);
            Dispatcher.UIThread.Post(_chatScroll.ScrollToEnd, DispatcherPriority.Background);
        }

        private void RefreshRace()
        {
            Race race = _channel.Race;
            UserStatus me = UserStatus.Unknown;
            try { me = _channel.PersonalStatus; } catch { }
            if (race == null)
            {
                _status.Text = T("Waiting for the race...");
                foreach (Button button in _actions.Values) button.IsEnabled = false;
                return;
            }

            Title = $"{race.Goal} [{race.GameName}] - {race.ChannelName}";
            _status.Text = string.Format(T("{0} · {1} entrants · you: {2}"), race.State, race.NumEntrants, me);
            _info.Text = race.Info ?? string.Empty;
            _info.IsVisible = !string.IsNullOrEmpty(race.Info);

            _entrants.Children.Clear();
            foreach (RacetimeUser entrant in race.Entrants ?? [])
            {
                string place = entrant.HasFinished ? $"{entrant.PlaceOrdinal} " : string.Empty;
                _entrants.Children.Add(new TextBlock { Text = $"{place}{entrant.Name} — {entrant.Status}", TextWrapping = TextWrapping.Wrap });
            }

            bool open = race.State is RaceState.Open or RaceState.OpenInviteOnly;
            bool started = race.State == RaceState.Started;
            _actions["Join"].IsEnabled = open && me is UserStatus.NotInRace or UserStatus.Unknown;
            _actions["Ready"].IsEnabled = open && me == UserStatus.NotReady;
            _actions["Not Ready"].IsEnabled = open && me == UserStatus.Ready;
            _actions["Leave"].IsEnabled = open && me is UserStatus.NotReady or UserStatus.Ready;
            _actions["Done"].IsEnabled = started && me == UserStatus.Racing;
            _actions["Undo Done"].IsEnabled = started && me == UserStatus.Finished;
            _actions["Forfeit"].IsEnabled = started && me == UserStatus.Racing;
        }

        // Upstream ChannelForm_FormClosing: racing → "forfeit before closing?"; then the race comparisons go away
        // and the channel disconnects.
        private async void OnClosing(object sender, WindowClosingEventArgs e)
        {
            if (_closingConfirmed) return;
            bool racing = false;
            try { racing = _channel.Race?.State == RaceState.Started && _channel.PersonalStatus == UserStatus.Racing; } catch { }
            if (racing)
            {
                e.Cancel = true;
                var answer = await new ConfirmWindow(T("Do you want to FORFEIT before closing the window?")).ShowDialog<bool?>(this);
                if (answer == null) return;
                if (answer == true) _channel.Forfeit();
            }
            _closingConfirmed = true;
            try
            {
                _channel.RemoveRaceComparisons();
                _channel.Disconnect();
            }
            catch (Exception ex)
            {
                LiveSplit.Options.Log.Error(ex);
            }
            if (racing) Close();
        }

        private sealed class ConfirmWindow : Window
        {
            public ConfirmWindow(string text)
            {
                Title = "racetime.gg";
                Width = 380;
                SizeToContent = SizeToContent.Height;
                CanResize = false;
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
                var yes = new Button { Content = T("Yes"), MinWidth = 70 };
                var no = new Button { Content = T("No"), MinWidth = 70 };
                var cancel = new Button { Content = T("Cancel"), MinWidth = 70, IsCancel = true };
                yes.Click += (_, _) => Close(true);
                no.Click += (_, _) => Close(false);
                cancel.Click += (_, _) => Close(null);
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
                buttons.Children.Add(yes);
                buttons.Children.Add(no);
                buttons.Children.Add(cancel);
                var stack = new StackPanel { Margin = new Thickness(16) };
                stack.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
                stack.Children.Add(buttons);
                Content = stack;
            }
        }
    }
}
