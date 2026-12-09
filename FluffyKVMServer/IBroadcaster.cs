using System;

namespace FluffyKVMServer
{
  public interface IBroadcaster : IDisposable
  {
    void SendMessageToListener(string msg);

    /// <summary>Raised from a background thread if the broadcaster notices the receiver is gone between sends.</summary>
    event EventHandler<string> ConnectionLost;
  }
}