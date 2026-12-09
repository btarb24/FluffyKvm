using FluffyKVM;
using System;
using System.Windows;

namespace FluffyKVMServer
{
  public partial class App : Application
  {
    // Firmware on the Teensy reads Serial1 at this rate (TeensyKVM.ino).
    private const int TeensyBaudRate = 115200;

    // Lives as long as the app: the window opens and closes its port as the FT232RL comes and goes.
    private readonly TeensyLink _teensyLink = new TeensyLink(TeensyBaudRate);

    protected override void OnStartup(StartupEventArgs e)
    {
      base.OnStartup(e);

      var window = new MainWindow(LaunchMode.Server, _teensyLink);
      window.StartSerialRequested += Window_StartSerialRequested;
      window.StartNetworkRequested += Window_StartNetworkRequested;
      window.ShowDialog();

      _teensyLink.Dispose();
      Environment.Exit(0);
    }

    private void Window_StartNetworkRequested(object sender, StartNetworkEventArgs e)
    {
      var server = new ServerSideManager();
      server.StartNetwork(e.Protocol, e.DestinationIp, e.Port);
      
      e.Manager = server;
    }

    private void Window_StartSerialRequested(object sender, StartSerialEventArgs e)
    {
      var server = new ServerSideManager();
      if (e.IsTeensy)
        server.StartTeensy(_teensyLink);
      else
        server.StartSerial(e.ComPort, e.BaudRate);
      
      e.Manager = server;
    }
  }
}