using System;

namespace FluffyKVM
{
  public interface IManager
  {
    event EventHandler<MessageActivityEventArgs> MessageActivity;

    /// <summary>Raised once, from whatever thread was sending, when the connection to the receiver fails.</summary>
    event EventHandler<string> ConnectionLost;

    void Stop();
  }
}