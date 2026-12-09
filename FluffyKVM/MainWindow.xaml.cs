using System;
using System.IO.Ports;
using System.Linq;
using System.Management;
using System.Net;
using System.Windows;

namespace FluffyKVM
{
  public partial class MainWindow : Window
  {
    private IManager _manager;
    private int _count;
    private LaunchMode _launchMode;
    private string _detectedPort;

    // FTDI's USB vendor ID (FT232RL and friends). The FTDI driver reports it as
    // "FTDIBUS\VID_0403+PID_6001+..." and the generic driver as "USB\VID_0403&PID_6001\...".
    private const string FtdiVendorId = "VID_0403";
    // Firmware on the Teensy reads Serial1 at this rate (TeensyKVM.ino).
    private const string TeensyBaudRate = "115200";

    public event EventHandler<StartSerialEventArgs> StartSerialRequested;
    public event EventHandler<StartNetworkEventArgs> StartNetworkRequested;
    public event EventHandler<ModifierKeySendMode> ModiferKeySendModeUpdated;
    public event EventHandler<bool> SuppressRepeatedModifiersUpdated;

    public MainWindow(LaunchMode launchMode)
    {
      InitializeComponent();

      Title = launchMode == LaunchMode.Server ? "Fluffy KVM Server" : "Fluffy KVM Client";

      if (launchMode == LaunchMode.Client)
        pnlServerConfigs.Visibility = Visibility.Collapsed;

      _launchMode = launchMode;

      PopulatePorts();
      LoadConfig();
      SelectDetectedPort();

      this.Closing += Window_Closing;
    }

    private void PopulatePorts()
    {
      cmbSerialPort.Items.Clear();
      _detectedPort = null;
      string prolificPort = null;

      using (var searcher = new ManagementObjectSearcher("SELECT Caption, PNPDeviceID FROM Win32_PnPEntity WHERE Caption like '%(COM%'"))
      {
        var devices = searcher.Get().Cast<ManagementBaseObject>()
          .Select(d => new { Caption = d["Caption"]?.ToString() ?? "", DeviceId = d["PNPDeviceID"]?.ToString() ?? "" })
          .ToList();

        foreach (var portName in SerialPort.GetPortNames().OrderBy(n => n.Length).ThenBy(n => n))
        {
          // Match "(COM1)" exactly so COM1 doesn't pick up COM10's device.
          var device = devices.FirstOrDefault(d => d.Caption.Contains("(" + portName + ")"));
          var item = portName + " - " + device?.Caption;
          cmbSerialPort.Items.Add(item);

          if (device == null)
            continue;

          if (_detectedPort == null && device.DeviceId.IndexOf(FtdiVendorId, StringComparison.OrdinalIgnoreCase) >= 0)
            _detectedPort = item;

          if (prolificPort == null && device.Caption.Contains("Prolific PL2303GT"))
            prolificPort = item;
        }
      }

      // The server talks to the Teensy through the FT232RL; the client's null modem cable is Prolific.
      if (_launchMode == LaunchMode.Client || _detectedPort == null)
        _detectedPort = prolificPort;

      if (_detectedPort != null)
        cmbSerialPort.SelectedItem = _detectedPort;

      txtPortStatus.Text = _detectedPort != null
        ? "Detected " + _detectedPort.Split(' ').First()
        : (_launchMode == LaunchMode.Server ? "FT232RL not found" : "Adapter not found");
    }

    // Runs after LoadConfig so a detected adapter wins over a saved COM number that may have changed.
    private void SelectDetectedPort()
    {
      if (_detectedPort == null)
        return;

      cmbSerialPort.SelectedItem = _detectedPort;

      if (_launchMode == LaunchMode.Server && _detectedPort.IndexOf("Prolific", StringComparison.OrdinalIgnoreCase) < 0)
        cmbBaudRate.Text = TeensyBaudRate;
    }

    private void BtnRefreshPorts_Click(object sender, RoutedEventArgs e)
    {
      PopulatePorts();
      SelectDetectedPort();
    }

    private void Start()
    {
      if (_manager != null)
      {
        MessageBox.Show("Already running", "Error");
        return;
      }
      
      var protocol = GetProtocol();

      if (_manager == null)
      {
        if (protocol == TransportProtocol.USB)
        {
          if (!(cmbSerialPort.SelectedItem is string selectedPort))
          {
            MessageBox.Show("No serial port selected. Plug in the FT232RL and click Refresh.", "Error");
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

        _manager.MessageActivity += Manager_MessageActivity;
      }

      pnlSetup.IsEnabled = false;
      btnStop.IsEnabled = true;

      SaveConfig();
    }

    private void Stop()
    {
      pnlSetup.IsEnabled = true;
      btnStop.IsEnabled = false;

      _manager?.Stop();
      _manager = null;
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

    private void chkNetwork_Checked(object sender, RoutedEventArgs e)
    {
      pnlNetworkSetup.Visibility = Visibility.Visible;
      pnlSerialSetup.Visibility = Visibility.Collapsed;
    }

    private void chkSerial_Checked(object sender, RoutedEventArgs e)
    {
      if (pnlNetworkSetup == null)
        return;

      pnlNetworkSetup.Visibility = Visibility.Collapsed;
      pnlSerialSetup.Visibility = Visibility.Visible;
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
      Properties.Settings.Default["serialPort"] = cmbSerialPort.SelectionBoxItem as string;
      Properties.Settings.Default["baudRate"] = cmbBaudRate.SelectionBoxItem as string;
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

    private void RadModifier_CheckChanged(object sender, RoutedEventArgs e)
    {
      var mode = radModifierSeparate.IsChecked == true ? ModifierKeySendMode.Separate : ModifierKeySendMode.AsAnnotations;
      ModiferKeySendModeUpdated?.Invoke(this, mode);
    }

    private void ChkSuppressRepeatedModifiers_CheckChanged(object sender, RoutedEventArgs e)
    {
      SuppressRepeatedModifiersUpdated?.Invoke(this, chkSuppressRepeatedModifiers.IsChecked == true);
    }
  }
}