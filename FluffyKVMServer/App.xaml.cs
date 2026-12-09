using FluffyKVM;
using System;
using System.Windows;

namespace FluffyKVMServer
{
  public partial class App : Application
  {
    private ServerSideManager _manager;

    protected override void OnStartup(StartupEventArgs e)
    {
      base.OnStartup(e);

      var window = new MainWindow(LaunchMode.Server);
      window.StartSerialRequested += Window_StartSerialRequested;
      window.StartNetworkRequested += Window_StartNetworkRequested;
      window.SuppressRepeatedModifiersUpdated += Window_SuppressRepeatedModifiersUpdated;
      window.ShowDialog();

      window.Closed += (s, a) => Environment.Exit(0);
    }

    // This setting can change while running, so forward it to the live manager.
    private void Window_SuppressRepeatedModifiersUpdated(object sender, bool suppress)
    {
      _manager?.SetRepeatedModifierSuppression(suppress);
    }

    private static ServerSideManager CreateManager(object sender)
    {
      var window = (MainWindow)sender;
      var server = new ServerSideManager();
      server.SetRepeatedModifierSuppression(window.SuppressRepeatedModifiers);
      return server;
    }

    private void Window_StartNetworkRequested(object sender, StartNetworkEventArgs e)
    {
      var server = CreateManager(sender);
      server.StartNetwork(e.Protocol, e.DestinationIp, e.Port);
      
      e.Manager = server;
      _manager = server;
    }

    private void Window_StartSerialRequested(object sender, StartSerialEventArgs e)
    {
      var server = CreateManager(sender);
      server.StartSerial(e.ComPort, e.BaudRate, e.IsTeensy);
      
      e.Manager = server;
      _manager = server;
    }
  }
}