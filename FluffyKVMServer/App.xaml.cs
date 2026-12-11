using FluffyKVM;
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace FluffyKVMServer
{
  public partial class App : Application
  {
    // Firmware on the Teensy reads Serial1 at this rate (TeensyKVM.ino).
    private const int TeensyBaudRate = 115200;

    // Only one copy may run: a second would find the FT232RL's port already taken.
    // A second launch signals the first to show its window, then exits.
    private const string InstanceMutexName = @"Local\FluffyKVMServer.Instance";
    private const string ShowWindowEventName = @"Local\FluffyKVMServer.ShowWindow";
    private const int ASFW_ANY = -1;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    // Held for the life of the process; Windows releases it when the process ends.
    private Mutex _instanceMutex;
    private EventWaitHandle _showWindowEvent;
    private MainWindow _window;

    // Lives as long as the app: the window opens and closes its port as the FT232RL comes and goes.
    private TeensyLink _teensyLink;

    protected override void OnStartup(StartupEventArgs e)
    {
      base.OnStartup(e);

      _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
      _instanceMutex = new Mutex(true, InstanceMutexName, out bool isFirstInstance);
      if (!isFirstInstance)
      {
        // Let the first instance take the foreground; otherwise Windows only flashes its taskbar button.
        AllowSetForegroundWindow(ASFW_ANY);
        _showWindowEvent.Set();
        Environment.Exit(0);
      }

      ThreadPool.RegisterWaitForSingleObject(_showWindowEvent, (state, timedOut) =>
        Dispatcher.BeginInvoke(new Action(() => _window?.ShowAndActivate())), null, Timeout.Infinite, false);

      _teensyLink = new TeensyLink(TeensyBaudRate);

      _window = new MainWindow(LaunchMode.Server, _teensyLink);
      _window.StartSerialRequested += Window_StartSerialRequested;
      _window.StartNetworkRequested += Window_StartNetworkRequested;
      _window.ShowDialog();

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
        server.StartTeensy(_teensyLink, e.StartPaused);
      else
        server.StartSerial(e.ComPort, e.BaudRate);
      
      e.Manager = server;
    }
  }
}