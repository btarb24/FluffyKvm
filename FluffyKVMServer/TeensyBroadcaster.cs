using FluffyKVM;
using System;
using System.Threading;

namespace FluffyKVMServer
{
  /// <summary>
  /// Serial link to the Teensy through the FT232RL. Also sends a heartbeat every second: the Teensy uses it to
  /// release any held keys if the server goes quiet, and a failed heartbeat write reveals an unplugged FT232RL
  /// even while no input is being sent. The Teensy doesn't reply, since it can't while the target PC sleeps.
  /// </summary>
  public class TeensyBroadcaster : SerialBroadcaster
  {
    private const int HeartbeatIntervalMs = 1000;
    private static readonly string HeartbeatPrefix = (int)MessageType.Heartbeat + "_";

    private readonly Timer _heartbeatTimer;
    private int _heartbeatCount;
    private volatile bool _stopped;

    public TeensyBroadcaster(string port, int baudRate) : base(port, baudRate)
    {
      _heartbeatTimer = new Timer(_ => Heartbeat(), null, 0, HeartbeatIntervalMs);
    }

    public override void Dispose()
    {
      _stopped = true;
      _heartbeatTimer.Dispose();
      base.Dispose();
    }

    private void Heartbeat()
    {
      if (_stopped)
        return;

      try
      {
        WriteLine(HeartbeatPrefix + Interlocked.Increment(ref _heartbeatCount));
      }
      catch (Exception ex)
      {
        _stopped = true;
        _heartbeatTimer.Change(Timeout.Infinite, Timeout.Infinite);
        OnConnectionLost(ex.Message);
      }
    }
  }
}
