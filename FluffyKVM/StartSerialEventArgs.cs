using System;

namespace FluffyKVM
{
  public class StartSerialEventArgs : EventArgs
  {
    public string ComPort { get; }
    public int BaudRate { get; }
    /// <summary>Talking to the Teensy (sends a heartbeat) rather than a plain serial receiver.</summary>
    public bool IsTeensy { get; }

    public IManager Manager { get; set; }

    public StartSerialEventArgs(string comPort, int baudRate, bool isTeensy = false)
    {
      ComPort = comPort;
      BaudRate = baudRate;
      IsTeensy = isTeensy;
    }
  }
}