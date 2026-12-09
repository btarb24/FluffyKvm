namespace FluffyKVM
{
  public enum LinkState
  {
    Disconnected, // not connected (red)
    Sending,      // connected and forwarding input (green)
    Paused        // connected, forwarding paused with Right Ctrl (yellow)
  }
}
