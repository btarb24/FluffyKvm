namespace FluffyKVM
{
  public enum MessageType
  {
    General = -1,
    KeyDown = 0,
    KeyUp = 1,
    MouseMove = 2,
    MouseDown = 3,
    MouseUp = 4,
    MouseWheel = 5,
    LockKeySync = 6,
    StateChange = 7,
    Heartbeat = 8 // Teensy only: "server still here", sent every second; no reply
  }
}