using LiveSplit.Options;
using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace LiveSplit.Server;

public class MessageEventArgs : EventArgs
{
    public IConnection Connection { get; }
    public string Message { get; }

    public MessageEventArgs(IConnection connection, string message)
    {
        Connection = connection;
        Message = message;
    }
}

public delegate void MessageEventHandler(object sender, MessageEventArgs e);

public class Connection : IConnection, IDisposable
{
    protected Stream Stream { get; private set; }
    protected StreamReader Reader { get; private set; }
    protected StreamWriter Writer { get; private set; }
    protected Thread ReaderThread { get; private set; }
    private volatile bool _disposed;
    private int _readerStarted;
    private readonly object _writeLock = new();
    private MessageEventHandler _messageReceived;

    // Defer starting ReaderThread until the first MessageReceived subscriber is attached.
    // Upstream CommandServer creates `new TcpConnection(client)` and subscribes `MessageReceived`
    // on the next line; starting the reader thread inside the constructor raced against fast
    // loopback clients (such as Ghosting Mod's gh_timer_mirror) and silently dropped the first command.
    public event MessageEventHandler MessageReceived
    {
        add
        {
            _messageReceived += value;
            StartReaderIfNeeded();
        }
        remove
        {
            _messageReceived -= value;
        }
    }

    public event EventHandler Disconnected;

    public Connection(Stream stream)
    {
        Stream = stream;
        Reader = new StreamReader(Stream, Encoding.UTF8, false);
        Writer = new StreamWriter(Stream, new UTF8Encoding(false)) { NewLine = "\n" };
        ReaderThread = new Thread(ReadCommands) { IsBackground = true, Name = "LiveSplit Server Connection" };
    }

    private void StartReaderIfNeeded()
    {
        if (!_disposed && Interlocked.Exchange(ref _readerStarted, 1) == 0)
        {
            ReaderThread.Start();
        }
    }

    public void ReadCommands()
    {
        while (!_disposed)
        {
            string command = null;
            try
            {
                command = Reader.ReadLine();
            }
            catch { }

            if (command != null)
            {
                _messageReceived?.Invoke(this, new MessageEventArgs(this, command));
            }
            else
            {
                break;
            }
        }

        if (!_disposed)
        {
            Disconnected?.Invoke(this, EventArgs.Empty);
        }
    }

    public void SendMessage(string message)
    {
        try
        {
            lock (_writeLock)
            {
                Writer.WriteLine(message);
                Writer.Flush();
            }
        }
        catch (Exception e)
        {
            Log.Error(e);
            Disconnected?.Invoke(this, EventArgs.Empty);
        }
    }

    public virtual void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { Stream?.Dispose(); } catch { }
        try { Reader?.Dispose(); } catch { }
        try { Writer?.Dispose(); } catch { }
    }
}

public class TcpConnection : Connection
{
    protected TcpClient client { get; private set; }

    public TcpConnection(TcpClient client) : base(ConfigureAndGetStream(client))
    {
        this.client = client;
    }

    private static NetworkStream ConfigureAndGetStream(TcpClient client)
    {
        try { client.NoDelay = true; } catch { }
        return client.GetStream();
    }

    public override void Dispose()
    {
        base.Dispose();
        try { client?.Close(); } catch { }
    }
}
