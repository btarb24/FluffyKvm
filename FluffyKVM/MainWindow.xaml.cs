using System;
using System.IO.Ports;
using System.Linq;
using System.Management;
using System.Net;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FluffyKVM
{
  public partial class MainWindow : Window
  {
    private IManager _manager;
    private int _count;
    private string _teensyPort;
    private bool _teensyOnThisPc;
    // Server only; null in the client.
    private readonly ITeensyLink _teensyLink;
    private readonly TrayIcon _trayIcon = new TrayIcon();
    private readonly DispatcherTimer _deviceChangeTimer;
    // Auto connect fires once per arrival of the FT232RL (or app start), so Disconnect isn't undone a moment later.
    // Re-armed when the FT232RL goes away; used up by any connect, automatic or not.
    private bool _autoConnectArmed = true;

    // Windows sends this to every top-level window when a device is plugged in or removed.
    private const int WM_DEVICECHANGE = 0x0219;
    // A plug-in sends a burst of messages, and the COM port appears a moment later, so wait for quiet.
    private static readonly TimeSpan DeviceChangeSettleTime = TimeSpan.FromMilliseconds(750);

    // The Teensy's USB vendor ID (PJRC). Seeing it here means the Teensy is plugged into the server.
    private const string TeensyVendorId = "VID_16C0";
    private string _usbBaudRate;

    // FTDI's USB vendor ID (FT232RL and friends). The FTDI driver reports it as
    // "FTDIBUS\VID_0403+PID_6001+..." and the generic driver as "USB\VID_0403&PID_6001\...".
    private const string FtdiVendorId = "VID_0403";
    // Firmware on the Teensy reads Serial1 at this rate (TeensyKVM.ino).
    private const string TeensyBaudRate = "115200";

    public event EventHandler<StartSerialEventArgs> StartSerialRequested;
    public event EventHandler<StartNetworkEventArgs> StartNetworkRequested;
    public MainWindow(LaunchMode launchMode, ITeensyLink teensyLink = null)
    {
      InitializeComponent();

      _teensyLink = teensyLink;
      if (_teensyLink != null)
      {
        _teensyLink.StatusChanged += TeensyLink_StatusChanged;
        _teensyLink.SetJigglerSettings(JigglerSettings.Load());
        lnkSettings.Visibility = Visibility.Visible;
        _trayIcon.ShowSettingsItem = true;
      }

      Title = launchMode == LaunchMode.Server ? "Fluffy KVM Server" : "Fluffy KVM Client";

      _trayIcon.ShowRequested += (s, e) => ShowAndActivate();
      _trayIcon.SettingsRequested += (s, e) => ShowSettings();
      _trayIcon.ExitRequested += (s, e) => Close();
      SetLinkState(LinkState.Disconnected);

      if (launchMode == LaunchMode.Client)
      {
        // The Teensy replaces the client, so the client has no Teensy mode.
        radTeensy.Visibility = Visibility.Collapsed;
        radUsb.IsChecked = true;
      }

      PopulatePorts();
      LoadConfig();
      UpdateProtocolPanels();
      // Finds the FT232RL and opens its port if Teensy mode is selected.
      UpdateHardwareStatus();

      _deviceChangeTimer = new DispatcherTimer { Interval = DeviceChangeSettleTime };
      _deviceChangeTimer.Tick += DeviceChangeTimer_Tick;
      SourceInitialized += (s, e) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(WndProc);
      // Not from the constructor: the app hasn't subscribed to StartSerialRequested yet.
      Loaded += (s, e) => TryAutoConnect();

      this.Closing += Window_Closing;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
      if (msg == WM_DEVICECHANGE)
      {
        // Restart the countdown on every message so a burst triggers only one check.
        _deviceChangeTimer.Stop();
        _deviceChangeTimer.Start();
      }

      return IntPtr.Zero;
    }

    private void DeviceChangeTimer_Tick(object sender, EventArgs e)
    {
      _deviceChangeTimer.Stop();
      UpdateHardwareStatus();
    }

    private class SerialDevice
    {
      public string PortName;
      public string Caption;
      public string DeviceId;
    }

    private static SerialDevice[] GetSerialDevices()
    {
      using (var searcher = new ManagementObjectSearcher("SELECT Caption, PNPDeviceID FROM Win32_PnPEntity WHERE Caption like '%(COM%'"))
      {
        var devices = searcher.Get().Cast<ManagementBaseObject>()
          .Select(d => new { Caption = d["Caption"]?.ToString() ?? "", DeviceId = d["PNPDeviceID"]?.ToString() ?? "" })
          .ToList();

        return SerialPort.GetPortNames()
          .Distinct()
          .OrderBy(n => n.Length).ThenBy(n => n)
          .Select(portName =>
          {
            // Match "(COM1)" exactly so COM1 doesn't pick up COM10's device.
            var device = devices.FirstOrDefault(d => d.Caption.Contains("(" + portName + ")"));
            return new SerialDevice { PortName = portName, Caption = device?.Caption ?? "", DeviceId = device?.DeviceId ?? "" };
          })
          .ToArray();
      }
    }

    private void PopulatePorts()
    {
      cmbSerialPort.Items.Clear();

      foreach (var device in GetSerialDevices())
      {
        var item = device.PortName + " - " + device.Caption;
        cmbSerialPort.Items.Add(item);

        if (device.Caption.Contains("Prolific PL2303GT"))
          cmbSerialPort.SelectedItem = item;
      }
    }

    private static bool IsTeensyPluggedIntoThisPc()
    {
      using (var searcher = new ManagementObjectSearcher("SELECT PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE '%VID[_]16C0%'"))
      {
        return searcher.Get().Cast<ManagementBaseObject>()
          .Any(d => (d["PNPDeviceID"]?.ToString() ?? "").IndexOf(TeensyVendorId, StringComparison.OrdinalIgnoreCase) >= 0);
      }
    }

    // Works out where the FT232RL (source, on this PC) and the Teensy (destination, on the target PC) are plugged in.
    private void UpdateHardwareStatus()
    {
      _teensyPort = GetSerialDevices()
        .FirstOrDefault(d => d.DeviceId.IndexOf(FtdiVendorId, StringComparison.OrdinalIgnoreCase) >= 0)
        ?.PortName;
      _teensyOnThisPc = IsTeensyPluggedIntoThisPc();

      _teensyLink?.SetTeensyOnThisPc(_teensyOnThisPc);
      ApplyTeensyLinkPort();
      ShowHardwareStatus();

      if (_teensyPort == null)
        _autoConnectArmed = true;
      TryAutoConnect();
    }

    // Server only, Teensy mode only, and only if the setting is on.
    private void TryAutoConnect()
    {
      if (!IsLoaded || _teensyLink == null || !_autoConnectArmed || _manager != null)
        return;
      if (!Properties.Settings.Default.autoConnect || GetProtocol() != TransportProtocol.Teensy)
        return;
      // Stay armed: e.g. once the Teensy is moved off this PC, the next device change connects.
      if (GetHardwareProblem() != null || !_teensyLink.IsOpen)
        return;

      _autoConnectArmed = false;
      // Start calls UpdateHardwareStatus, which calls this; run it afterwards rather than inside.
      Dispatcher.BeginInvoke(new Action(() => Start(autoConnect: true)));
    }

    // The port stays open whenever the FT232RL is here, so the Teensy can be checked before connecting.
    // Other modes may want the same COM port, so let go of it outside Teensy mode.
    private void ApplyTeensyLinkPort()
    {
      _teensyLink?.SetPort(GetProtocol() == TransportProtocol.Teensy ? _teensyPort : null);
    }

    private void TeensyLink_StatusChanged(object sender, EventArgs e)
    {
      Dispatcher.BeginInvoke(new Action(ShowHardwareStatus));
    }

    private void ShowHardwareStatus()
    {
      var linkOpen = _teensyLink?.IsOpen == true;

      if (_teensyPort == null)
        SetStatus(txtSourceStatus, Brushes.Red, "FT232RL not detected. Plug it into this PC.");
      else if (_teensyLink != null && !linkOpen && _teensyLink.PortError != null)
        SetStatus(txtSourceStatus, Brushes.Red, $"FT232RL on {_teensyPort}, but it couldn't be opened: {_teensyLink.PortError}");
      else if (_manager != null)
        SetStatus(txtSourceStatus, Brushes.Green, $"Connected (FT232RL on {_teensyPort})");
      else
        SetStatus(txtSourceStatus, Brushes.Green, $"Ready (FT232RL on {_teensyPort})");

      // Only for display: whatever the Teensy says (or doesn't), the connection is left alone.
      if (_teensyOnThisPc)
        SetStatus(txtDestinationStatus, Brushes.OrangeRed, "The Teensy is plugged into this PC. Move it to the target PC.");
      else if (_teensyPort == null)
        SetStatus(txtDestinationStatus, Brushes.DimGray, "Can't check the Teensy without the FT232RL.");
      else if (!linkOpen)
        SetStatus(txtDestinationStatus, Brushes.DimGray, "Can't check the Teensy until the FT232RL's port opens.");
      else
        switch (_teensyLink.Status)
        {
          case DestinationStatus.Ready:
            SetStatus(txtDestinationStatus, Brushes.Green, "Teensy responding; the target PC is awake.");
            break;
          case DestinationStatus.TargetAsleep:
            SetStatus(txtDestinationStatus, Brushes.DarkGoldenrod, "Teensy responding; the target PC is asleep.");
            break;
          case DestinationStatus.NotSetUp:
            SetStatus(txtDestinationStatus, Brushes.DarkGoldenrod, "Teensy responding, but no PC is using it as a keyboard. Is its USB plugged into the target PC?");
            break;
          case DestinationStatus.NoReply:
            SetStatus(txtDestinationStatus, Brushes.DarkGoldenrod, "No reply from the Teensy.");
            break;
          default:
            SetStatus(txtDestinationStatus, Brushes.DimGray, "Checking the Teensy...");
            break;
        }
    }

    // Why Teensy mode can't connect, or null if it can.
    private string GetHardwareProblem()
    {
      if (_teensyOnThisPc && _teensyPort == null)
        return "The USB cables are swapped: the Teensy is plugged into this PC. Plug the FT232RL into this PC and the Teensy into the target PC.";
      if (_teensyOnThisPc)
        return "The Teensy is plugged into this PC. Move it to the target PC; only the FT232RL belongs on this one.";
      if (_teensyPort == null)
        return "FT232RL not detected. Plug it into this PC.";
      return null;
    }

    private static void SetStatus(System.Windows.Controls.TextBlock target, Brush color, string text)
    {
      target.Foreground = color;
      target.Text = text;
    }

    // An automatic connect shows no message boxes: nobody asked for it, and the window may be in the tray.
    private void Start(bool autoConnect = false)
    {
      if (_manager != null)
      {
        if (!autoConnect)
          MessageBox.Show("Already connected.", "Error");
        return;
      }

      _autoConnectArmed = false;
      var protocol = GetProtocol();

      try
      {
        if (protocol == TransportProtocol.Teensy)
        {
          UpdateHardwareStatus();
          var problem = GetHardwareProblem();
          if (problem != null)
          {
            // With the Teensy on this PC, its keystrokes would be captured and sent right back to it.
            if (!autoConnect)
              MessageBox.Show(problem, "Can't connect", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
          }

          var startPaused = autoConnect && !Properties.Settings.Default.autoConnectSending;
          var args = new StartSerialEventArgs(_teensyPort, int.Parse(TeensyBaudRate), isTeensy: true, startPaused: startPaused);

          StartSerialRequested?.Invoke(this, args);

          _manager = args.Manager;
        }
        else if (protocol == TransportProtocol.USB)
        {
          if (!(cmbSerialPort.SelectedItem is string selectedPort))
          {
            MessageBox.Show("No serial port selected.", "Error");
            return;
          }

          var port = selectedPort.Split(' ').FirstOrDefault();
          var baudRate = int.Parse(cmbBaudRate.SelectionBoxItem as string);
          var args = new StartSerialEventArgs(port, baudRate);

          StartSerialRequested?.Invoke(this, args);

          _manager = args.Manager;
        }
        else
        {
          var port = int.Parse(txtDestinationPort.Text);
          var ip = IPAddress.Parse(txtDestinationAddress.Text);
          var args = new StartNetworkEventArgs(protocol, ip, port);

          StartNetworkRequested?.Invoke(this, args);

          _manager = args.Manager;
        }

        if (_manager == null)
          throw new Exception("Manager creation failed");
      }
      catch (Exception ex)
      {
        // e.g. the COM port vanished or is in use, or the TCP receiver isn't listening.
        _manager = null;
        if (!autoConnect)
          MessageBox.Show("Could not connect: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        if (protocol == TransportProtocol.Teensy)
          UpdateHardwareStatus();
        return;
      }

      _manager.MessageActivity += Manager_MessageActivity;
      _manager.ConnectionLost += Manager_ConnectionLost;

      pnlSetup.IsEnabled = false;
      btnConnect.IsEnabled = false;
      btnStop.IsEnabled = true;

      if (_manager is IServerManager serverManager)
      {
        serverManager.ForwardingChanged += ServerManager_ForwardingChanged;
        SetServerActionsEnabled(!serverManager.IsForwarding);
        pnlServerActions.Visibility = Visibility.Visible;
        SetLinkState(serverManager.IsForwarding ? LinkState.Sending : LinkState.Paused);
      }
      else
      {
        SetLinkState(LinkState.Sending);
      }

      if (protocol == TransportProtocol.Teensy)
        UpdateHardwareStatus();

      SaveConfig();
    }

    private void Stop()
    {
      pnlSetup.IsEnabled = true;
      btnConnect.IsEnabled = true;
      btnStop.IsEnabled = false;

      pnlServerActions.Visibility = Visibility.Collapsed;
      SetServerActionsEnabled(false);
      SetLinkState(LinkState.Disconnected);

      if (_manager is IServerManager serverManager)
        serverManager.ForwardingChanged -= ServerManager_ForwardingChanged;

      if (_manager != null)
      {
        _manager.ConnectionLost -= Manager_ConnectionLost;
        _manager.Stop();
      }
      _manager = null;
    }

    // Clickable only while forwarding is paused: while forwarding, the mouse is driving the target anyway.
    private void ServerManager_ForwardingChanged(object sender, bool forwarding)
    {
      Dispatcher.BeginInvoke(new Action(() =>
      {
        if (_manager == sender)
        {
          SetServerActionsEnabled(!forwarding);
          SetLinkState(forwarding ? LinkState.Sending : LinkState.Paused);
        }
      }));
    }

    // One place for the link state: the dot and text in the window, the tray icon, and the taskbar icon.
    private void SetLinkState(LinkState state)
    {
      var isClient = !(_manager is IServerManager) && _manager != null;
      string text;
      System.Windows.Media.Color color;

      switch (state)
      {
        case LinkState.Sending:
          text = isClient ? "Connected" : "Sending to target";
          color = System.Windows.Media.Color.FromRgb(46, 160, 67);
          break;
        case LinkState.Paused:
          text = "Paused \u2013 press Right Ctrl to send";
          color = System.Windows.Media.Color.FromRgb(230, 180, 0);
          break;
        default:
          text = "Disconnected";
          color = System.Windows.Media.Color.FromRgb(210, 50, 50);
          break;
      }

      elpLinkState.Fill = new SolidColorBrush(color);
      txtLinkState.Text = text;
      _trayIcon.Update(state, $"{Title}: {text}");
      Icon = Imaging.CreateBitmapSourceFromHIcon(_trayIcon.GetIcon(state).Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
    }

    // Brings the window back from the tray or minimized, e.g. when a second copy of the app is launched.
    public void ShowAndActivate()
    {
      Show();
      if (WindowState == WindowState.Minimized)
        WindowState = WindowState.Normal;
      Activate();
    }

    private void SetServerActionsEnabled(bool enabled)
    {
      btnCtrlAltDel.IsEnabled = enabled;
      btnSendClipboard.IsEnabled = enabled;
    }

    // Roughly how fast ServerSideManager types, for the long-paste warning.
    private const int TypedCharactersPerSecond = 60;
    private const int LongPasteCharacters = 500;

    private void BtnSendClipboard_Click(object sender, RoutedEventArgs e)
    {
      if (!(_manager is IServerManager serverManager))
        return;

      string text;
      try
      {
        text = Clipboard.ContainsText() ? Clipboard.GetText() : null;
      }
      catch (System.Runtime.InteropServices.COMException)
      {
        MessageBox.Show("Couldn't read the clipboard; another program is using it. Try again.", "Send Clipboard");
        return;
      }

      if (string.IsNullOrEmpty(text))
      {
        MessageBox.Show("The clipboard doesn't contain any text.", "Send Clipboard");
        return;
      }

      // Ask now: once forwarding resumes, the mouse drives the target and this window can't be clicked.
      if (text.Length > LongPasteCharacters)
      {
        var seconds = Math.Max(1, text.Length / TypedCharactersPerSecond);
        var answer = MessageBox.Show(
          $"Type {text.Length:N0} characters on the target? It will take about {seconds:N0} seconds. Press Right Ctrl to stop early.",
          "Send Clipboard", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
          return;
      }

      serverManager.TypeTextAndResume(text);
    }

    private void BtnCtrlAltDel_Click(object sender, RoutedEventArgs e)
    {
      (_manager as IServerManager)?.SendCtrlAltDeleteAndResume();
    }

    private void Manager_ConnectionLost(object sender, string reason)
    {
      // Raised from inside the input hook; stop capture and show the message once the hook has returned.
      Dispatcher.BeginInvoke(new Action(() =>
      {
        if (_manager != sender)
          return;

        var device = GetProtocol() == TransportProtocol.Teensy ? "the Teensy" : "the receiver";
        Stop();
        UpdateHardwareStatus();

        MessageBox.Show(
          $"Lost connection to {device}, so keyboard and mouse capture has stopped.\n\n{reason}",
          "Disconnected", MessageBoxButton.OK, MessageBoxImage.Warning);
      }));
    }

    private void Manager_MessageActivity(object sender, MessageActivityEventArgs args)
    {
      _count++;
      Dispatcher.Invoke(() =>
      {
        if (chkShowCount.IsChecked == true)
          lblCount.Text = _count.ToString();

        bool showMessage = false;
        switch (args.MessageType)
        {
          case MessageType.General:
            showMessage = true;
            break;

          case MessageType.KeyDown:
          case MessageType.KeyUp:
          case MessageType.LockKeySync:
            showMessage = chkShowKbMessages.IsChecked == true;
            break;

          case MessageType.MouseMove:
          case MessageType.MouseDown:
          case MessageType.MouseUp:
          case MessageType.MouseWheel:
          case MessageType.MouseHWheel:
            showMessage = chkShowMouseMessages.IsChecked == true;
            break;
        }

        if (showMessage)
          lstMessages.Items.Insert(0, AdaptMessageActivityForDisplay(args));

        if (lstMessages.Items.Count > 30)
          lstMessages.Items.RemoveAt(30);
      });
    }

    private string AdaptMessageActivityForDisplay(MessageActivityEventArgs args)
    {
      var action = "";
      switch (args.MessageType)
      {
        case MessageType.General:
          action = "gen";
          break;
        case MessageType.KeyDown:
          action = "kDn";
          break;
        case MessageType.KeyUp:
          action = "kUp";
          break;
        case MessageType.MouseMove:
          action = "mMo";
          break;
        case MessageType.MouseDown:
          action = "mDn";
          break;
        case MessageType.MouseUp:
          action = "mUp";
          break;
        case MessageType.MouseWheel:
          action = "mWh";
          break;
        case MessageType.MouseHWheel:
          action = "mHWh";
          break;
        case MessageType.LockKeySync:
          action = "LockKeySync";
          break;
      }

      return $"{action} {args.Message.Substring(2)}";
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
      Stop();
      if (_teensyLink != null)
        _teensyLink.StatusChanged -= TeensyLink_StatusChanged;
      // The apps end with Environment.Exit, which skips finalizers, so remove the tray icon explicitly.
      _trayIcon.Dispose();
    }

    private void ChkShowMessages_Checked(object sender, RoutedEventArgs e)
    {
      lstMessages.Items.Clear();
      if (chkShowKbMessages.IsChecked == true || chkShowMouseMessages.IsChecked == true)
      {
        lstMessages.Visibility = Visibility.Visible;
      }
      else
      {
        lstMessages.Visibility = Visibility.Collapsed;
      }
    }

    private void ChkShowCount_Checked(object sender, RoutedEventArgs e)
    {
      lstMessages.Items.Clear();
      if (chkShowCount.IsChecked == true)
      {
        lblCount.Visibility = Visibility.Visible;
      }
      else
      {
        lblCount.Visibility = Visibility.Collapsed;
      }
    }

    private void RadProtocol_Checked(object sender, RoutedEventArgs e)
    {
      UpdateProtocolPanels();
    }

    private void UpdateProtocolPanels()
    {
      // Checked fires during InitializeComponent, before every control exists.
      if (pnlNetworkSetup == null || pnlSerialSetup == null || pnlHardware == null || cmbBaudRate == null)
        return;

      var protocol = GetProtocol();
      var isTeensy = protocol == TransportProtocol.Teensy;
      var isSerial = isTeensy || protocol == TransportProtocol.USB;

      pnlNetworkSetup.Visibility = isSerial ? Visibility.Collapsed : Visibility.Visible;
      pnlSerialSetup.Visibility = isSerial ? Visibility.Visible : Visibility.Collapsed;
      pnlSerialPortRow.Visibility = isTeensy ? Visibility.Collapsed : Visibility.Visible;
      pnlHardware.Visibility = isTeensy ? Visibility.Visible : Visibility.Collapsed;

      if (isTeensy)
      {
        if (cmbBaudRate.IsEnabled)
          _usbBaudRate = cmbBaudRate.Text;

        cmbBaudRate.Text = TeensyBaudRate;
        cmbBaudRate.IsEnabled = false;
      }
      else if (!cmbBaudRate.IsEnabled)
      {
        if (!string.IsNullOrEmpty(_usbBaudRate))
          cmbBaudRate.Text = _usbBaudRate;

        cmbBaudRate.IsEnabled = true;
      }

      ApplyTeensyLinkPort();
    }

    private void BtnStart_Click(object sender, RoutedEventArgs e)
    {
      Start();
    }

    private void BtnStop_Click(object sender, RoutedEventArgs e)
    {
      Stop();
      UpdateHardwareStatus();
    }

    private void LnkSettings_Click(object sender, RoutedEventArgs e)
    {
      ShowSettings();
    }

    private SettingsWindow _settingsWindow;

    private void ShowSettings()
    {
      // The tray menu still works while the dialog is open, so don't open a second one.
      if (_settingsWindow != null)
      {
        _settingsWindow.Activate();
        return;
      }

      // From the tray the main window may be hidden; bring it back so the dialog has somewhere to sit.
      ShowAndActivate();

      _settingsWindow = new SettingsWindow(JigglerSettings.Load()) { Owner = this };
      try
      {
        if (_settingsWindow.ShowDialog() == true)
          _teensyLink?.SetJigglerSettings(_settingsWindow.JigglerSettings);
      }
      finally
      {
        _settingsWindow = null;
      }
    }

    private TransportProtocol GetProtocol()
    {
      if (radTeensy.IsChecked == true)
        return TransportProtocol.Teensy;

      if (radUsb.IsChecked == true)
        return TransportProtocol.USB;

      if (radTcp.IsChecked == true)
        return TransportProtocol.TCP;

      if (radUdp.IsChecked == true)
        return TransportProtocol.UDP;

      if (radPCap.IsChecked == true)
        return TransportProtocol.PCap;

      throw new Exception("mystery protocol?");
    }

    private void SaveConfig()
    {
      Properties.Settings.Default["protocol"] = GetProtocol().ToString();
      Properties.Settings.Default["showKeyboardMessages"] = chkShowKbMessages.IsChecked == true;
      Properties.Settings.Default["showMouseMessages"] = chkShowMouseMessages.IsChecked == true;
      Properties.Settings.Default["showCount"] = chkShowCount.IsChecked == true;
      if (GetProtocol() == TransportProtocol.USB)
      {
        Properties.Settings.Default["serialPort"] = cmbSerialPort.SelectionBoxItem as string;
        Properties.Settings.Default["baudRate"] = cmbBaudRate.SelectionBoxItem as string;
      }
      Properties.Settings.Default["destinationIp"] = txtDestinationAddress.Text;
      Properties.Settings.Default["destinationPort"] = txtDestinationPort.Text;
      Properties.Settings.Default.Save();
    }

    private void LoadConfig()
    {
      Properties.Settings.Default.Reload();

      var protocolStr = Properties.Settings.Default.protocol;
      if (!string.IsNullOrEmpty(protocolStr))
      {
        var protocol = Enum.Parse(typeof(TransportProtocol), protocolStr);
        switch (protocol)
        {
          case TransportProtocol.Teensy:
            if (radTeensy.Visibility == Visibility.Visible)
              radTeensy.IsChecked = true;
            break;
          case TransportProtocol.USB:
            radUsb.IsChecked = true;
            break;
          case TransportProtocol.TCP:
            radTcp.IsChecked = true;
            break;
          case TransportProtocol.UDP:
            radUdp.IsChecked = true;
            break;
          case TransportProtocol.PCap:
            radPCap.IsChecked = true;
            break;
        }
      }

      chkShowKbMessages.IsChecked = Properties.Settings.Default.showKeyboardMessages;
      chkShowMouseMessages.IsChecked = Properties.Settings.Default.showMouseMessages;
      chkShowCount.IsChecked = Properties.Settings.Default.showCount;

      var serialPortStr = Properties.Settings.Default.serialPort;
      if (!string.IsNullOrEmpty(serialPortStr))
      {
        var comPort = serialPortStr.Split(' ').FirstOrDefault();

        foreach (var port in cmbSerialPort.Items)
        {
          if ((port as string).StartsWith(comPort))
            cmbSerialPort.SelectedItem = port;
        }
      }

      var baudRateStr = Properties.Settings.Default.baudRate;
      if (!string.IsNullOrEmpty(baudRateStr))
        cmbBaudRate.Text = baudRateStr;

      txtDestinationAddress.Text = Properties.Settings.Default.destinationIp;
      txtDestinationPort.Text = Properties.Settings.Default.destinationPort;
    }
  }
}