using FluffyKVM;
using System;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Threading;

namespace FluffyKVMServer
{
  /// <summary>
  /// Keeps the FT232RL's port open for as long as it's plugged in (and Teensy mode is selected), not just while
  /// connected, so the window can show whether the Teensy is answering before you click Connect.
  ///
  /// Sends "8_&lt;n&gt;_&lt;S|P|D&gt;" every second: sending, paused or disconnected. The Teensy uses it to release
  /// any held keys if the server goes quiet, and to put its LEDs right if it missed a StateChange (e.g. it
  /// restarted). It answers "&lt;heartbeat&gt;_&lt;state&gt;". The answers only feed Status, for display: a missing answer never
  /// disconnects, since the Teensy goes quiet whenever the target PC powers down its USB port.
  ///
  /// If the port breaks (unplugged, or the PC slept), it's closed and reopened on a later heartbeat.
  ///
  /// Also drives the red "not connected" LED, wired FT232RL DTR -> 1k resistor -> LED -> GND. DTR idles high
  /// (LED on) whenever nothing drives it: server not running, port closed, PC booting. The server pulls it low
  /// (LED off) only while connected and the Teensy is replying, which is when the Teensy lights its own LEDs.
  /// </summary>
  /// <summary>What the server is doing, repeated in every heartbeat.</summary>
  public enum ServerState { Disconnected, Paused, Sending }

  public sealed class TeensyLink : ITeensyLink, IDisposable
  {
    private const int HeartbeatIntervalMs = 1000;
    // A few missed heartbeats before calling it silent, so one slow reply doesn't flicker the status.
    private static readonly TimeSpan NoReplyAfter = TimeSpan.FromSeconds(3.5);
    private static readonly string HeartbeatPrefix = (int)MessageType.Heartbeat + "_";

    private readonly int _baudRate;
    private readonly Timer _heartbeatTimer;

    // Guards the port: opening, closing and writing. Volatile so status reads (including from the port's
    // own DataReceived handler, which closing the port may wait on) never need this lock.
    private readonly object _portLock = new object();
    private volatile SerialPort _port;
    private string _portName;
    private volatile string _portError;

    // Guards what the replies say.
    private readonly object _statusLock = new object();
    private readonly StringBuilder _received = new StringBuilder();
    private DateTime _waitingSince = DateTime.UtcNow;
    private DateTime? _lastReplyAt;
    private DestinationStatus _lastReportedState = DestinationStatus.Unknown;
    private JigglerStatus _lastJigglerStatus;
    private bool _ignoreReplies;
    private string _lastRaised;

    // Sent with the next heartbeat when set (1): after a change, and whenever the Teensy starts answering,
    // since it may have been unpowered when they were last sent.
    private volatile JigglerSettings _jigglerSettings;
    private int _jigglerSettingsPending;

    private int _heartbeatCount;
    private volatile bool _disposed;
    private volatile bool _connected;
    private volatile ServerState _serverState = ServerState.Disconnected;

    public event EventHandler StatusChanged;

    /// <summary>Raised from a background thread when a write fails on an open port (e.g. the FT232RL was unplugged).</summary>
    public event EventHandler<string> PortLost;

    public TeensyLink(int baudRate)
    {
      _baudRate = baudRate;
      _heartbeatTimer = new Timer(_ => Heartbeat(), null, HeartbeatIntervalMs, HeartbeatIntervalMs);
    }

    public bool IsOpen => _port != null;

    public string PortError => _portError;

    public DestinationStatus Status
    {
      get
      {
        if (!IsOpen)
          return DestinationStatus.Unknown;

        lock (_statusLock)
        {
          var now = DateTime.UtcNow;
          if (_lastReplyAt.HasValue && now - _lastReplyAt.Value < NoReplyAfter)
            return _lastReportedState;
          if (now - _waitingSince < NoReplyAfter)
            return DestinationStatus.Unknown;
          return DestinationStatus.NoReply;
        }
      }
    }

    public JigglerStatus JigglerStatus
    {
      get
      {
        if (!IsOpen)
          return null;

        lock (_statusLock)
        {
          // Only while it's answering: an old report would be wrong as soon as anything changed.
          if (_lastReplyAt.HasValue && DateTime.UtcNow - _lastReplyAt.Value < NoReplyAfter)
            return _lastJigglerStatus;
          return null;
        }
      }
    }

    public void SetPort(string portName)
    {
      lock (_portLock)
      {
        if (portName == _portName && (portName == null || _port != null))
          return;

        ClosePortLocked();
        _portName = portName;
        _portError = null;
        if (portName != null)
          TryOpenPortLocked();
      }
      RaiseIfChanged();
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
        ForgetRepliesLocked();
      }
      RaiseIfChanged();
    }

    /// <summary>Set while keyboard and mouse input is being sent over the link (between Connect and Disconnect).</summary>
    public void SetConnected(bool connected)
    {
      _connected = connected;
      UpdateRedLed();
    }

    public void SetJigglerSettings(JigglerSettings settings)
    {
      _jigglerSettings = settings;
      Interlocked.Exchange(ref _jigglerSettingsPending, 1);
    }

    public bool JiggleNow()
    {
      if (!IsOpen)
        return false;

      try
      {
        // Settings saved a moment ago may still be waiting for the next heartbeat; the jiggle should use them.
        SendJigglerSettingsIfPending();
        Write(() => JiggleNowMessage);
        return true;
      }
      catch (IOException)
      {
        return false;
      }
    }

    private static readonly string JiggleNowMessage = (int)MessageType.JiggleNow + "_";

    /// <summary>Set before sending the matching StateChange; the next heartbeat repeats it.</summary>
    public void SetServerState(ServerState state)
    {
      _serverState = state;
    }

    /// <summary>Throws IOException if the port isn't open or the write fails; a failed write also raises PortLost.</summary>
    public void WriteLine(string line)
    {
      Write(() => line);
    }

    // The line is made inside the port lock so a heartbeat picks up the state as of when it's written.
    private void Write(Func<string> makeLine)
    {
      Exception failure;
      lock (_portLock)
      {
        if (_port == null)
          throw new IOException("The FT232RL's port isn't open" + (_portError != null ? ": " + _portError : "."));

        try
        {
          _port.Write(makeLine() + '\n');
          return;
        }
        catch (Exception ex)
        {
          failure = ex;
          ClosePortLocked();
          _portError = ex.Message;
        }
      }

      PortLost?.Invoke(this, failure.Message);
      RaiseIfChanged();
      throw new IOException(failure.Message, failure);
    }

    public void Dispose()
    {
      _disposed = true;
      _heartbeatTimer.Dispose();
      lock (_portLock)
        ClosePortLocked();
    }

    private void Heartbeat()
    {
      if (_disposed)
        return;

      bool open;
      lock (_portLock)
      {
        // Reopen after a failure, e.g. once the PC wakes up and the FT232RL is back.
        if (_port == null && _portName != null)
          TryOpenPortLocked();
        open = _port != null;
      }

      if (open)
      {
        try
        {
          Write(() => HeartbeatPrefix + Interlocked.Increment(ref _heartbeatCount) + "_" + StateCode(_serverState));
          SendJigglerSettingsIfPending();
        }
        catch (IOException)
        {
          // WriteLine closed the port and raised PortLost; the next heartbeat tries to reopen it.
        }
      }

      // Also notices when replies have stopped.
      RaiseIfChanged();
      UpdateRedLed();
    }

    private void SendJigglerSettingsIfPending()
    {
      var settings = _jigglerSettings;
      if (settings == null || Interlocked.Exchange(ref _jigglerSettingsPending, 0) == 0)
        return;

      try
      {
        Write(settings.ToMessage);
      }
      catch (IOException)
      {
        // Try again once the port is back.
        Interlocked.Exchange(ref _jigglerSettingsPending, 1);
        throw;
      }
    }

    private static char StateCode(ServerState state)
    {
      switch (state)
      {
        case ServerState.Sending: return 'S';
        case ServerState.Paused: return 'P';
        default: return 'D';
      }
    }

    // Updated on connect/disconnect and once a second, not from the port's DataReceived handler, which
    // closing the port may wait on: a reply is noticed within a heartbeat.
    private void UpdateRedLed()
    {
      var status = Status;
      var teensyReplying = status == DestinationStatus.Ready || status == DestinationStatus.TargetAsleep || status == DestinationStatus.NotSetUp;
      var redOn = !(_connected && teensyReplying);

      lock (_portLock)
      {
        if (_port == null)
          return;

        try
        {
          // DTR is active-low: enabling it pulls the pin low, which turns the LED off.
          if (_port.DtrEnable == redOn)
            _port.DtrEnable = !redOn;
        }
        catch (Exception)
        {
          // The port is going away; the next heartbeat write notices.
        }
      }
    }

    private void TryOpenPortLocked()
    {
      var port = new SerialPort(_portName, _baudRate) { WriteTimeout = 1000 };
      try
      {
        port.Open();
        // If a USB serial adapter is unplugged while open, the stream's finalizer throws on the
        // finalizer thread and takes the whole process down. Closing it ourselves cleans up instead.
        GC.SuppressFinalize(port.BaseStream);
        port.DataReceived += Port_DataReceived;
        _port = port;
        _portError = null;

        lock (_statusLock)
          ForgetRepliesLocked();
      }
      catch (Exception ex)
      {
        _portError = ex.Message;
        try { port.Dispose(); } catch (Exception) { }
      }
    }

    private void ClosePortLocked()
    {
      var port = _port;
      if (port == null)
        return;

      _port = null;
      port.DataReceived -= Port_DataReceived;
      try
      {
        // Release DTR so the red LED comes back on.
        port.DtrEnable = false;
        port.Dispose();
      }
      catch (Exception)
      {
        // The device is already gone.
      }
    }

    private void ForgetRepliesLocked()
    {
      _lastReplyAt = null;
      _lastJigglerStatus = null;
      _waitingSince = DateTime.UtcNow;
      _received.Clear();
    }

    private void Port_DataReceived(object sender, SerialDataReceivedEventArgs e)
    {
      string text;
      try
      {
        text = ((SerialPort)sender).ReadExisting();
      }
      catch (Exception)
      {
        // Closing or unplugged; the next heartbeat write notices.
        return;
      }

      lock (_statusLock)
      {
        foreach (var c in text)
        {
          if (c == '\n')
          {
            HandleLineLocked(_received.ToString().TrimEnd('\r'));
            _received.Clear();
          }
          else if (_received.Length < 128) // replies carry the jiggler status: around 60 characters
          {
            _received.Append(c);
          }
        }
      }

      RaiseIfChanged();
    }

    private void HandleLineLocked(string line)
    {
      // "8_<n>_<server state>_<state>_<jiggler status...>": R = ready, S = target asleep (USB suspended),
      // U = not set up by any PC. The jiggler status (see JigglerStatus) is missing from older firmware.
      if (_ignoreReplies || !line.StartsWith(HeartbeatPrefix))
        return;

      var parts = line.Split('_');
      if (parts.Length < 4 || parts[3].Length != 1)
        return;

      DestinationStatus state;
      switch (parts[3][0])
      {
        case 'R': state = DestinationStatus.Ready; break;
        case 'S': state = DestinationStatus.TargetAsleep; break;
        case 'U': state = DestinationStatus.NotSetUp; break;
        default: return;
      }

      var now = DateTime.UtcNow;
      // The Teensy has just started answering (powered up, restarted, or the port reopened): it may have missed
      // the jiggler settings, so send them again.
      if (!_lastReplyAt.HasValue || now - _lastReplyAt.Value >= NoReplyAfter)
        Interlocked.Exchange(ref _jigglerSettingsPending, 1);

      _lastReplyAt = now;
      _lastReportedState = state;
      _lastJigglerStatus = JigglerStatus.Parse(parts, 4);
    }

    private void RaiseIfChanged()
    {
      if (_disposed)
        return;

      // Not the jiggler's countdowns, which change every second; the Debug window polls for those.
      var jiggler = JigglerStatus;
      var current = $"{IsOpen}|{PortError}|{Status}|{jiggler?.SwitchOn}|{jiggler?.State}";
      lock (_statusLock)
      {
        if (current == _lastRaised)
          return;
        _lastRaised = current;
      }

      StatusChanged?.Invoke(this, EventArgs.Empty);
    }
  }
}
