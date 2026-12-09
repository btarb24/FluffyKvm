using System;
using System.IO.Ports;
using System.Linq;
using System.Management;
using System.Net;
using System.Windows;
using System.Windows.Media;

namespace FluffyKVM
{
  public partial class MainWindow : Window
  {
    private IManager _manager;
    private int _count;
    private string _teensyPort;
    private string _usbBaudRate;

    // FTDI's USB vendor ID (FT232RL and friends). The FTDI driver reports it as
    // "FTDIBUS\VID_0403+PID_6001+..." and the generic driver as "USB\VID_0403&PID_6001\...".
    private const string FtdiVendorId = "VID_0403";
    // Firmware on the Teensy reads Serial1 at this rate (TeensyKVM.ino).
    private const string TeensyBaudRate = "115200";

    public event EventHandler<StartSerialEventArgs> StartSerialRequested;
    public event EventHandler<StartNetworkEventArgs> StartNetworkRequested;
    public event EventHandler<bool> SuppressRepeatedModifiersUpdated;

    public bool SuppressRepeatedModifiers => chkSuppressRepeatedModifiers.IsChecked == true;

    public MainWindow(LaunchMode launchMode)
    {
      InitializeComponent();

      Title = launchMode == LaunchMode.Server ? "Fluffy KVM Server" : "Fluffy KVM Client";

      if (launchMode == LaunchMode.Client)
      {
        // The Teensy replaces the client, so the client has no Teensy mode.
        pnlServerConfigs.Visibility = Visibility.Collapsed;
        radTeensy.Visibility = Visibility.Collapsed;
        radUsb.IsChecked = true;
      }

      PopulatePorts();
      DetectTeensyPort();
      LoadConfig();
      UpdateProtocolPanels();

      this.Closing += Window_Closing;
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

    private void DetectTeensyPort()
    {
      _teensyPort = GetSerialDevices()
        .FirstOrDefault(d => d.DeviceId.IndexOf(FtdiVendorId, StringComparison.OrdinalIgnoreCase) >= 0)
        ?.PortName;

      if (_teensyPort != null)
      {
        txtTeensyPortStatus.Text = "Detected on " + _teensyPort;
        txtTeensyPortStatus.Foreground = Brushes.Green;
      }
      else
      {
        txtTeensyPortStatus.Text = "Not detected";
        txtTeensyPortStatus.Foreground = Brushes.Red;
      }
    }

    private void BtnRefreshPorts_Click(object sender, RoutedEventArgs e)
    {
      DetectTeensyPort();
    }

    private void Start()
    {
      if (_manager != null)
      {
        MessageBox.Show("Already running", "Error");
        return;
      }
      
      var protocol = GetProtocol();

      try
      {
        if (protocol == TransportProtocol.Teensy)
        {
          DetectTeensyPort();
          if (_teensyPort == null)
          {
            MessageBox.Show("The FT232RL was not detected. Plug it into this PC and click Refresh.", "Error");
            return;
          }

          var args = new StartSerialEventArgs(_teensyPort, int.Parse(TeensyBaudRate));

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
        MessageBox.Show("Could not start: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        return;
      }

      _manager.MessageActivity += Manager_MessageActivity;
      _manager.ConnectionLost += Manager_ConnectionLost;

      pnlSetup.IsEnabled = false;
      btnStop.IsEnabled = true;

      SaveConfig();
    }

    private void Stop()
    {
      pnlSetup.IsEnabled = true;
      btnStop.IsEnabled = false;

      if (_manager != null)
      {
        _manager.ConnectionLost -= Manager_ConnectionLost;
        _manager.Stop();
      }
      _manager = null;
    }

    private void Manager_ConnectionLost(object sender, string reason)
    {
      // Raised from inside the input hook; stop capture and show the message once the hook has returned.
      Dispatcher.BeginInvoke(new Action(() =>
      {
        if (_manager != sender)
          return;

        var device = GetProtocol() == TransportProtocol.Teensy ? "the FT232RL" : "the receiver";
        Stop();
        DetectTeensyPort();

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
        case MessageType.LockKeySync:
          action = "LockKeySync";
          break;
      }

      return $"{action} {args.Message.Substring(2)}";
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
      Stop();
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
      if (pnlNetworkSetup == null || pnlSerialSetup == null || pnlTeensyPortRow == null || cmbBaudRate == null)
        return;

      var protocol = GetProtocol();
      var isTeensy = protocol == TransportProtocol.Teensy;
      var isSerial = isTeensy || protocol == TransportProtocol.USB;

      pnlNetworkSetup.Visibility = isSerial ? Visibility.Collapsed : Visibility.Visible;
      pnlSerialSetup.Visibility = isSerial ? Visibility.Visible : Visibility.Collapsed;
      pnlSerialPortRow.Visibility = isTeensy ? Visibility.Collapsed : Visibility.Visible;
      pnlTeensyPortRow.Visibility = isTeensy ? Visibility.Visible : Visibility.Collapsed;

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
    }

    private void BtnStart_Click(object sender, RoutedEventArgs e)
    {
      Start();
    }

    private void BtnStop_Click(object sender, RoutedEventArgs e)
    {
      Stop();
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

    private void ChkSuppressRepeatedModifiers_CheckChanged(object sender, RoutedEventArgs e)
    {
      SuppressRepeatedModifiersUpdated?.Invoke(this, SuppressRepeatedModifiers);
    }
  }
}