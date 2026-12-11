using FluffyKVM;
using MouseKeyboardLibrary;
using System;
using System.Drawing;
using System.Linq;
using System.Collections.Generic;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FluffyKVMServer
{
  public class ServerSideManager : IServerManager
  {
    private readonly MouseHook _mouseHook = new MouseHook();
    private readonly KeyboardHook _keyboardHook = new KeyboardHook();
    private IBroadcaster _broadcaster;
    private Point? _lastPoint;
    private bool _connectionLost;
    private readonly object _connectionLostLock = new object();
    private CancellationTokenSource _typingCancellation;

    // Pause between typed characters. The Teensy's serial receive buffer is only 64 bytes and each
    // character is up to four key messages, so typing has to stay slower than it can turn them into
    // USB reports. (Windows' timer rounds this up to ~16 ms: roughly 60 characters a second.)
    private const int TypingDelayMs = 8;

    // StateChange values; the Teensy shows them as yellow, green and red.
    private const string StatePaused = "0";
    private const string StateSending = "1";
    private const string StateDisconnected = "2";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern short VkKeyScan(char ch);

    public event EventHandler<MessageActivityEventArgs> MessageActivity;
    public event EventHandler<string> ConnectionLost;
    public event EventHandler<bool> ForwardingChanged;

    public bool IsForwarding => _keyboardHook.ReportingEnabled;
    //give a bailout key to give control of server back in case of exceptional situation
    private const Keys _toggleControl = Keys.RControlKey;
    private readonly Keys[] _lockKeys = new[] { Keys.CapsLock, Keys.NumLock, Keys.Scroll };

    public ServerSideManager()
    {
      _keyboardHook.KeyDown += KeyboardHook_KeyDown;
      _keyboardHook.KeyUp += KeyboardHook_KeyUp;
      _keyboardHook.ReportingPaused += KeyboardHook_ReportingPaused;
      _keyboardHook.ReportingResumed += KeyboardHook_ReportingResumed;

      _mouseHook.MouseMove += MouseHook_MouseMove;
      _mouseHook.MouseDown += MouseHook_MouseDown;
      _mouseHook.MouseUp += MouseHook_MouseUp;
      _mouseHook.MouseWheel += MouseHook_MouseWheel;
      _mouseHook.MouseHWheel += MouseHook_MouseHWheel;
    }

    private void KeyboardHook_ReportingResumed(object sender, EventArgs e)
    {
      _mouseHook.Enabled = true;
      SendMessage(MessageType.StateChange, StateSending);
      // Lock keys may have been toggled on the server while forwarding was paused.
      SyncKeyLocks();
      ForwardingChanged?.Invoke(this, true);
    }

    private void KeyboardHook_ReportingPaused(object sender, EventArgs e)
    {
      _mouseHook.Enabled = false;
      SendMessage(MessageType.StateChange, StatePaused);
      ForwardingChanged?.Invoke(this, false);
    }

    // Windows never lets a keyboard hook intercept Ctrl+Alt+Delete, so the window offers a button for it.
    public void SendCtrlAltDeleteAndResume()
    {
      _keyboardHook.ResumeReporting();

      SendMessage(MessageType.KeyDown, $"{(int)Keys.LControlKey}");
      SendMessage(MessageType.KeyDown, $"{(int)Keys.LMenu}");
      SendMessage(MessageType.KeyDown, $"{(int)Keys.Delete}");
      SendMessage(MessageType.KeyUp, $"{(int)Keys.Delete}");
      SendMessage(MessageType.KeyUp, $"{(int)Keys.LMenu}");
      SendMessage(MessageType.KeyUp, $"{(int)Keys.LControlKey}");
    }

    // The link's port is already open; it stays open after Stop.
    public void StartTeensy(TeensyLink link, bool startPaused = false)
    {
      if (_broadcaster != null)
        return;

      _broadcaster = new TeensyBroadcaster(link);
      _broadcaster.ConnectionLost += (s, reason) => ReportConnectionLost(reason);

      // Before the hooks start, so nothing is forwarded until Right Ctrl.
      if (startPaused)
        _keyboardHook.PauseReporting();

      Start();
    }

    public void StartSerial(string port, int baudRate)
    {
      if (_broadcaster != null)
        return;

      _broadcaster = new SerialBroadcaster(port, baudRate);
      _broadcaster.ConnectionLost += (s, reason) => ReportConnectionLost(reason);

      Start();
    }

    public void StartNetwork(TransportProtocol protocol, IPAddress destinationIp, int port)
    {
      if (_broadcaster != null)
        return;

      switch (protocol)
      {
        case TransportProtocol.TCP:
          _broadcaster = new TcpBroadcaster(destinationIp, port);
          break;

        case TransportProtocol.PCap:
        case TransportProtocol.UDP:
          _broadcaster = new UdpBroadcaster(destinationIp, port);
          break;

        default:
          throw new NotSupportedException();
      }

      Start();
    }

    public void Stop()
    {
      _typingCancellation?.Cancel();
      _keyboardHook.Stop();
      _mouseHook.Stop();

      // Tell the receiver we're done so it releases any keys or buttons still held.
      SendMessage(MessageType.StateChange, StateDisconnected);

      try
      {
        _broadcaster?.Dispose();
      }
      catch (Exception)
      {
        // Already disconnected; nothing left to clean up.
      }
      _broadcaster = null;


      _lastPoint = null;

      MessageActivity?.Invoke(this, new MessageActivityEventArgs(MessageType.General, "*STOP*"));
    }

    private void Start()
    {
      _keyboardHook.Start();
      _mouseHook.Start();

      MessageActivity?.Invoke(this, new MessageActivityEventArgs(MessageType.General, "*START*"));
      SendMessage(MessageType.StateChange, IsForwarding ? StateSending : StatePaused);
      SyncKeyLocks();
    }

    private void KeyboardHook_KeyDown(object sender, KeyEventArgs e)
    {
      if (_lockKeys.Contains(e.KeyCode))
        return;

      e.Handled = true;

      SendMessage(MessageType.KeyDown, $"{(int)e.KeyCode}");
    }

    private void KeyboardHook_KeyUp(object sender, KeyEventArgs e)
    {
      if (_lockKeys.Contains(e.KeyCode))
      {
        SyncKeyLocks();
        return;
      }

      e.Handled = true;

      SendMessage(MessageType.KeyUp, $"{(int)e.KeyCode}");
    }

    private void MouseHook_MouseMove(object sender, HandleableMouseEventArgs e)
    {
      if (_lastPoint == null)
      {
        _lastPoint = new Point(e.X, e.Y);
        return;
      }

      var position = Cursor.Position;
      var x = e.X - position.X;
      var y = e.Y - position.Y;

      var didntMove = x == 0 && y == 0;

      if (!didntMove)
        SendMessage(MessageType.MouseMove, $"{x}_{y}"); //relative offsets

      e.Handled = true;
    }

    private void MouseHook_MouseDown(object sender, HandleableMouseEventArgs e)
    {
      SendMessage(MessageType.MouseDown, $"{(int)e.Button}");
      e.Handled = true;
    }

    private void MouseHook_MouseUp(object sender, HandleableMouseEventArgs e)
    {
      SendMessage(MessageType.MouseUp, $"{(int)e.Button}");
      e.Handled = true;
    }

    private void MouseHook_MouseWheel(object sender, HandleableMouseEventArgs e)
    {
      SendMessage(MessageType.MouseWheel, $"{e.Delta}");
      e.Handled = true;
    }

    private void MouseHook_MouseHWheel(object sender, HandleableMouseEventArgs e)
    {
      SendMessage(MessageType.MouseHWheel, $"{e.Delta}");
      e.Handled = true;
    }

    private void SyncKeyLocks()
    {
      LockKeyStates states = LockKeyStates.None;
      
      if (System.Windows.Input.Keyboard.IsKeyToggled(System.Windows.Input.Key.CapsLock))
        states |= LockKeyStates.CapsLock;
      if (System.Windows.Input.Keyboard.IsKeyToggled(System.Windows.Input.Key.NumLock))
        states |= LockKeyStates.NumLock;
      if (System.Windows.Input.Keyboard.IsKeyToggled(System.Windows.Input.Key.Scroll))
        states |= LockKeyStates.ScrollLock;

      SendMessage(MessageType.LockKeySync, $"{(int)states}");
    }

    public void TypeTextAndResume(string text)
    {
      // Read Caps Lock before resuming: the receiver's Caps Lock is kept in sync with this PC's.
      var keystrokes = PlanKeystrokes(text, Control.IsKeyLocked(Keys.CapsLock));

      _keyboardHook.ResumeReporting();

      _typingCancellation?.Cancel();
      var cancellation = _typingCancellation = new CancellationTokenSource();
      Task.Run(() => TypeKeystrokes(keystrokes, cancellation.Token));
    }

    private static List<(Keys Key, bool Shift)> PlanKeystrokes(string text, bool capsLockOn)
    {
      var keystrokes = new List<(Keys Key, bool Shift)>();

      foreach (var c in text.Replace("\r\n", "\n").Replace('\r', '\n'))
      {
        if (c == '\n')
        {
          keystrokes.Add((Keys.Return, false));
          continue;
        }

        if (c == '\t')
        {
          keystrokes.Add((Keys.Tab, false));
          continue;
        }

        // Low byte: virtual key. High byte: 1 = Shift, 2 = Ctrl, 4 = Alt. -1 = no key makes this character.
        var scan = VkKeyScan(c);
        if (scan == -1)
          continue;

        var key = (Keys)(scan & 0xFF);
        var modifiers = (scan >> 8) & 0xFF;

        // Ctrl/Alt (AltGr) characters belong to non-US layouts; the Teensy types as a US keyboard.
        if ((modifiers & 0x6) != 0)
          continue;

        var shift = (modifiers & 0x1) != 0;
        if (capsLockOn && key >= Keys.A && key <= Keys.Z)
          shift = !shift;

        keystrokes.Add((key, shift));
      }

      return keystrokes;
    }

    private void TypeKeystrokes(List<(Keys Key, bool Shift)> keystrokes, CancellationToken cancellation)
    {
      foreach (var (key, shift) in keystrokes)
      {
        // Right Ctrl (pause) is the way to stop a long paste early.
        if (cancellation.IsCancellationRequested || !IsForwarding || _connectionLost)
          return;

        if (shift)
          SendMessage(MessageType.KeyDown, $"{(int)Keys.LShiftKey}");

        SendMessage(MessageType.KeyDown, $"{(int)key}");
        SendMessage(MessageType.KeyUp, $"{(int)key}");

        if (shift)
          SendMessage(MessageType.KeyUp, $"{(int)Keys.LShiftKey}");

        Thread.Sleep(TypingDelayMs);
      }
    }

    // Usually called from inside a Windows input hook or a timer thread, so don't stop the hooks or show UI
    // here: just report it once and let the window shut things down on its own thread.
    private void ReportConnectionLost(string reason)
    {
      lock (_connectionLostLock)
      {
        if (_connectionLost)
          return;

        _connectionLost = true;
      }

      ConnectionLost?.Invoke(this, reason);
    }

    private void SendMessage(MessageType messageType, string message)
    {
      // Clipboard typing sends from a background thread, so Stop can clear this at any moment.
      var broadcaster = _broadcaster;
      if (_connectionLost || broadcaster == null)
        return;

      var msgToSend = $"{(int)messageType}_{message}";

      try
      {
        broadcaster.SendMessageToListener(msgToSend);
      }
      catch (Exception ex)
      {
        ReportConnectionLost(ex.Message);
        return;
      }

      MessageActivity?.Invoke(this, new MessageActivityEventArgs(messageType, msgToSend));
    }
  }
}