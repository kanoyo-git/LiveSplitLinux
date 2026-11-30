using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Tmds.DBus.Protocol;

namespace LiveSplit.Linux.Native.Input;

/// <summary>
/// Wayland-native Global Shortcuts backend using xdg-desktop-portal
/// (org.freedesktop.portal.GlobalShortcuts) over Session D-Bus.
/// Works without elevated permissions on KDE Plasma 6, Hyprland, GNOME, etc.
/// </summary>
public sealed class XdgGlobalShortcutsBackend : IDisposable
{
    private const string PortalService = "org.freedesktop.portal.Desktop";
    private const string PortalPath = "/org/freedesktop/portal/desktop";
    private const string GlobalShortcutsIface = "org.freedesktop.portal.GlobalShortcuts";
    private const string RequestIface = "org.freedesktop.portal.Request";

    private Connection _connection;
    private ObjectPath _sessionHandle;
    private IDisposable _activatedSub;
    private bool _disposed;
    private int _tokenCounter;

    private readonly Dictionary<string, Keys> _shortcutIdToKey = new(StringComparer.Ordinal);
    private readonly Dictionary<Keys, string> _keyToShortcutId = [];

    public bool IsAvailable { get; private set; }
    public string StatusMessage { get; private set; } = "Not initialized";

    public event Action<Keys> KeyPressed;

    public async Task<bool> InitializeAsync(CancellationToken ct = default)
    {
        try
        {
            string address = Address.Session;
            if (string.IsNullOrEmpty(address))
            {
                StatusMessage = "Session D-Bus not available";
                return false;
            }

            _connection = new Connection(address);
            await _connection.ConnectAsync().ConfigureAwait(false);

            string sender = (_connection.UniqueName ?? ":1.0").TrimStart(':').Replace('.', '_');
            string reqToken = $"livesplit_req_{Interlocked.Increment(ref _tokenCounter)}";
            string sessToken = $"livesplit_session_{Environment.ProcessId}";
            var expectedReqPath = new ObjectPath($"/org/freedesktop/portal/desktop/request/{sender}/{reqToken}");

            var responseTcs = new TaskCompletionSource<(uint Code, Dictionary<string, VariantValue> Results)>(TaskCreationOptions.RunContinuationsAsynchronously);

            using var respSub = await _connection.AddMatchAsync(
                new MatchRule
                {
                    Type = MessageType.Signal,
                    Sender = PortalService,
                    Path = expectedReqPath,
                    Interface = RequestIface,
                    Member = "Response"
                },
                reader: (Tmds.DBus.Protocol.Message m, object _) =>
                {
                    var r = m.GetBodyReader();
                    uint code = r.ReadUInt32();
                    var dict = r.ReadDictionaryOfStringToVariantValue();
                    return (code, dict);
                },
                handler: (Exception ex, (uint Code, Dictionary<string, VariantValue> Results) val, object _, object _) =>
                {
                    if (ex != null) responseTcs.TrySetException(ex);
                    else responseTcs.TrySetResult(val);
                },
                emitOnCapturedContext: false).ConfigureAwait(false);

            MessageBuffer createMsg = BuildCreateSessionMessage(reqToken, sessToken);
            await _connection.CallMethodAsync(createMsg).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));
            var (code, results) = await responseTcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);

            if (code != 0 || !results.TryGetValue("session_handle", out var handleVar))
            {
                StatusMessage = $"Portal CreateSession returned code {code}";
                return false;
            }

            _sessionHandle = new ObjectPath(handleVar.GetString());

            _activatedSub = await _connection.AddMatchAsync(
                new MatchRule
                {
                    Type = MessageType.Signal,
                    Sender = PortalService,
                    Path = PortalPath,
                    Interface = GlobalShortcutsIface,
                    Member = "Activated"
                },
                reader: (Tmds.DBus.Protocol.Message m, object _) =>
                {
                    var r = m.GetBodyReader();
                    string sess = r.ReadObjectPathAsString();
                    string shortcutId = r.ReadString();
                    return (sess, shortcutId);
                },
                handler: (Exception ex, (string Session, string ShortcutId) val, object _, object _) =>
                {
                    if (ex != null) return;
                    if (val.Session == _sessionHandle.ToString() && _shortcutIdToKey.TryGetValue(val.ShortcutId, out Keys k))
                    {
                        KeyPressed?.Invoke(k);
                    }
                },
                emitOnCapturedContext: false).ConfigureAwait(false);

            IsAvailable = true;
            StatusMessage = "Connected to xdg-desktop-portal GlobalShortcuts";
            return true;
        }
        catch (Exception ex)
        {
            IsAvailable = false;
            StatusMessage = $"Portal unavailable: {ex.Message}";
            return false;
        }
    }

    private MessageBuffer BuildCreateSessionMessage(string reqToken, string sessToken)
    {
        using var writer = _connection.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: PortalService,
            path: PortalPath,
            @interface: GlobalShortcutsIface,
            signature: "a{sv}",
            member: "CreateSession");

        var dictStart = writer.WriteDictionaryStart();
        writer.WriteDictionaryEntryStart();
        writer.WriteString("handle_token");
        writer.WriteVariantString(reqToken);
        writer.WriteDictionaryEntryStart();
        writer.WriteString("session_handle_token");
        writer.WriteVariantString(sessToken);
        writer.WriteDictionaryEnd(dictStart);

        return writer.CreateMessage();
    }

    public async Task BindHotkeysAsync(IReadOnlyList<(string Id, string Description, Keys Key)> shortcuts)
    {
        if (!IsAvailable || _connection == null || shortcuts == null || shortcuts.Count == 0)
            return;

        _shortcutIdToKey.Clear();
        _keyToShortcutId.Clear();

        try
        {
            string reqToken = $"livesplit_bind_{Interlocked.Increment(ref _tokenCounter)}";
            MessageBuffer msg = BuildBindMessage(shortcuts, reqToken);
            await _connection.CallMethodAsync(msg).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            StatusMessage = $"BindShortcuts warning: {ex.Message}";
        }
    }

    private MessageBuffer BuildBindMessage(IReadOnlyList<(string Id, string Description, Keys Key)> shortcuts, string reqToken)
    {
        using var writer = _connection.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: PortalService,
            path: PortalPath,
            @interface: GlobalShortcutsIface,
            signature: "oa(sa{sv})sa{sv}",
            member: "BindShortcuts");

        writer.WriteObjectPath(_sessionHandle);

        var arrStart = writer.WriteArrayStart(DBusType.Struct);
        foreach (var (id, desc, key) in shortcuts)
        {
            if (key == Keys.None) continue;
            _shortcutIdToKey[id] = key;
            _keyToShortcutId[key] = id;

            writer.WriteStructureStart();
            writer.WriteString(id);
            var opts = writer.WriteDictionaryStart();
            writer.WriteDictionaryEntryStart();
            writer.WriteString("description");
            writer.WriteVariantString(desc);
            writer.WriteDictionaryEntryStart();
            writer.WriteString("preferred_trigger");
            writer.WriteVariantString(LinuxKeyMap.KeysToXdgTrigger(key));
            writer.WriteDictionaryEnd(opts);
        }
        writer.WriteArrayEnd(arrStart);

        writer.WriteString(string.Empty); // parent_window

        var callOpts = writer.WriteDictionaryStart();
        writer.WriteDictionaryEntryStart();
        writer.WriteString("handle_token");
        writer.WriteVariantString(reqToken);
        writer.WriteDictionaryEnd(callOpts);

        return writer.CreateMessage();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _activatedSub?.Dispose();
        _connection?.Dispose();
    }
}
