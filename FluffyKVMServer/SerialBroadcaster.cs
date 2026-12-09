using System;
using System.IO;
using System.IO.Ports;

namespace FluffyKVMServer
{
  public class SerialBroadcaster : IBroadcaster
  {
    private readonly SerialPort _serialPort;
    private readonly Stream _baseStream;

    public SerialBroadcaster(string port, int baudRate)
    {
      _serialPort = new SerialPort(port, baudRate) { WriteTimeout = 1000 };
      _serialPort.Open();

      // If a USB serial adapter is unplugged while open, the stream's finalizer throws on the
      // finalizer thread and takes the whole process down. Dispose cleans up instead.
      _baseStream = _serialPort.BaseStream;
      GC.SuppressFinalize(_baseStream);
    }

    public void Dispose()
    {
      try
      {
        _serialPort.Dispose();
      }
      catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ObjectDisposedException)
      {
        // The device is already gone.
      }
    }

    // Throws if the port is gone (e.g. the adapter was unplugged); ServerSideManager handles it.
    public void SendMessageToListener(string msg)
    {
      _serialPort.Write(msg + '\n');
    }
  }
}
