using FluffyKVM;
using System;
using System.IO.Ports;
using System.Text;
using System.Threading;

namespace FluffyKVMServer
{
  /// <summary>
  /// Serial link to the Teensy through the FT232RL. Also sends a heartbeat every second: the Teensy uses it to
  /// release any held keys if the server goes quiet, and a failed heartbeat write reveals an unplugged FT232RL
  /// even while no input is being sent.
  ///
  /// The Teensy answers each heartbeat with "8_&lt;n&gt;_&lt;state&gt;". The answers only feed DestinationStatus,
  /// for display: a missing answer never disconnects, since the Teensy goes quiet whenever the target PC
  /// powers down its USB port.
  /// </summary>
  public class TeensyBroadcaster : SerialBroadcaster
  {
    private const int HeartbeatIntervalMs = 1000;
    // A few missed heartbeats before calling it silent, so one slow reply doesn't flicker the status.
    private static readonly TimeSpan NoReplyAfter = TimeSpan.FromSeconds(3.5);
    private static readonly string HeartbeatPrefix = (int)MessageType.Heartbeat + "_";

    private readonly Timer _heartbeatTimer;
    // When we started waiting for a reply: on connect, and again when the Teensy leaves this PC.
    private DateTime _waitingSince = DateTime.UtcNow;
    private bool _ignoreReplies;
    private readonly StringBuilder _received = new StringBuilder();
    private readonly object _statusLock = new object();
    private int _heartbeatCount;
    private volatile bool _stopped;
    private DateTime? _lastReplyAt;
    private DestinationStatus _lastReportedState = DestinationStatus.Unknown;
    private DestinationStatus _status = DestinationStatus.Unknown;

    /// <summary>Raised from a background thread when Status changes.</summary>
    public event EventHandler<DestinationStatus> StatusChanged;

    public DestinationStatus Status
    {
      get { lock (_statusLock) return _status; }
    }

    public TeensyBroadcaster(string port, int baudRate) : base(port, baudRate)
    {
      Port.DataReceived += Port_DataReceived;
      _heartbeatTimer = new Timer(_ => Heartbeat(), null, 0, HeartbeatIntervalMs);
    }

    public override void Dispose()
    {
      _stopped = true;
      _heartbeatTimer.Dispose();
      Port.DataReceived -= Port_DataReceived;
      base.Dispose();
    }

    /// <summary>
    /// While the Teensy is plugged into this PC (e.g. to flash it), it still answers through the FT232RL and
    /// looks healthy, so its replies are ignored. Once it leaves, earlier replies are forgotten so a stale
    /// answer from this PC can't show as the target's.
    /// </summary>
    public void SetTeensyOnThisPc(bool onThisPc)
    {
      lock (_statusLock)
      {
        if (_ignoreReplies == onThisPc)
          return;

        _ignoreReplies = onThisPc;
        _lastReplyAt = null;
        _waitingSince = DateTime.UtcNow;
      }
      UpdateStatus();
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
        return;
      }

      UpdateStatus();
    }

    private void Port_DataReceived(object sender, SerialDataReceivedEventArgs e)
    {
      string text;
      try
      {
        text = Port.ReadExisting();
      }
      catch (Exception)
      {
        // Closing or unplugged; the heartbeat write reports a lost FT232RL.
        return;
      }

      foreach (var c in text)
      {
        if (c == '\n')
        {
          HandleLine(_received.ToString().TrimEnd('\r'));
          _received.Clear();
        }
        else if (_received.Length < 64)
        {
          _received.Append(c);
        }
      }
    }

    private void HandleLine(string line)
    {
      // "8_<n>_<state>": R = ready, S = target asleep (USB suspended), U = not set up by any PC.
      if (!line.StartsWith(HeartbeatPrefix))
        return;

      var lastUnderscore = line.LastIndexOf('_');
      if (lastUnderscore != line.Length - 2)
        return;

      DestinationStatus state;
      switch (line[line.Length - 1])
      {
        case 'R': state = DestinationStatus.Ready; break;
        case 'S': state = DestinationStatus.TargetAsleep; break;
        case 'U': state = DestinationStatus.NotSetUp; break;
        default: return;
      }

      lock (_statusLock)
      {
        if (_ignoreReplies)
          return;

        _lastReplyAt = DateTime.UtcNow;
        _lastReportedState = state;
      }
      UpdateStatus();
    }

    private void UpdateStatus()
    {
      DestinationStatus status;
      lock (_statusLock)
      {
        var now = DateTime.UtcNow;
        if (_lastReplyAt.HasValue && now - _lastReplyAt.Value < NoReplyAfter)
          status = _lastReportedState;
        else if (now - _waitingSince < NoReplyAfter)
          status = DestinationStatus.Unknown;
        else
          status = DestinationStatus.NoReply;

        if (status == _status)
          return;
        _status = status;
      }

      if (!_stopped)
        StatusChanged?.Invoke(this, status);
    }
  }
}
