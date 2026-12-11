using System;

namespace FluffyKVM
{
  public class StartSerialEventArgs : EventArgs
  {
    public string ComPort { get; }
    public int BaudRate { get; }
    /// <summary>Talking to the Teensy (sends a heartbeat) rather than a plain serial receiver.</summary>
    public bool IsTeensy { get; }

    /// <summary>Connect paused (Right Ctrl to start sending) instead of sending straight away.</summary>
    public bool StartPaused { get; }

    public IManager Manager { get; set; }

    public StartSerialEventArgs(string comPort, int baudRate, bool isTeensy = false, bool startPaused = false)
    {
      ComPort = comPort;
      BaudRate = baudRate;
      IsTeensy = isTeensy;
      StartPaused = startPaused;
    }
  }
}