using FluffyKVM;
using System;
using System.IO;

namespace FluffyKVMServer
{
  /// <summary>
  /// Sends input over the TeensyLink while connected. The link owns the port and the heartbeat, and stays open
  /// after Disconnect so the window can keep showing whether the Teensy is answering.
  /// </summary>
  public sealed class TeensyBroadcaster : IBroadcaster
  {
    private readonly TeensyLink _link;

    public event EventHandler<string> ConnectionLost;

    public TeensyBroadcaster(TeensyLink link)
    {
      if (!link.IsOpen)
        throw new IOException("Couldn't open the FT232RL's port" + (link.PortError != null ? ": " + link.PortError : "."));

      _link = link;
      _link.PortLost += Link_PortLost;
      _link.SetConnected(true);
    }

    private static readonly string StateChangePrefix = (int)MessageType.StateChange + "_";

    // Throws if the port is gone (e.g. the adapter was unplugged); ServerSideManager handles it.
    public void SendMessageToListener(string msg)
    {
      // The heartbeat repeats the state, so record it before sending: a heartbeat written after this
      // message then can't carry the old state.
      if (msg.StartsWith(StateChangePrefix))
      {
        switch (msg.Substring(StateChangePrefix.Length))
        {
          case "0": _link.SetServerState(ServerState.Paused); break;
          case "1": _link.SetServerState(ServerState.Sending); break;
          case "2": _link.SetServerState(ServerState.Disconnected); break;
        }
      }

      _link.WriteLine(msg);
    }

    public void Dispose()
    {
      _link.PortLost -= Link_PortLost;
      _link.SetServerState(ServerState.Disconnected);
      _link.SetConnected(false);
    }

    private void Link_PortLost(object sender, string reason)
    {
      ConnectionLost?.Invoke(this, reason);
    }
  }
}
