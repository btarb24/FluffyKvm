using System;
using System.IO;
using System.IO.Ports;

namespace FluffyKVMServer
{
  public class SerialBroadcaster : IBroadcaster
  {
    protected readonly SerialPort Port;
    private readonly object _writeLock = new object();

    public event EventHandler<string> ConnectionLost;

    public SerialBroadcaster(string port, int baudRate)
    {
      Port = new SerialPort(port, baudRate) { WriteTimeout = 1000 };
      Port.Open();

      // If a USB serial adapter is unplugged while open, the stream's finalizer throws on the
      // finalizer thread and takes the whole process down. Dispose cleans up instead.
      GC.SuppressFinalize(Port.BaseStream);
    }

    public virtual void Dispose()
    {
      try
      {
        Port.Dispose();
      }
      catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ObjectDisposedException)
      {
        // The device is already gone.
      }
    }

    // Throws if the port is gone (e.g. the adapter was unplugged); ServerSideManager handles it.
    public void SendMessageToListener(string msg)
    {
      WriteLine(msg);
    }

    // Input hooks and the Teensy heartbeat timer write from different threads; keep lines whole.
    protected void WriteLine(string line)
    {
      lock (_writeLock)
        Port.Write(line + '\n');
    }

    protected void OnConnectionLost(string reason)
    {
      ConnectionLost?.Invoke(this, reason);
    }
  }
}
