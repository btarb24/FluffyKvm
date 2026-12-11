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
    Heartbeat = 8, // Teensy only: "server still here", sent every second; no reply
    MouseHWheel = 9, // horizontal scroll; delta in 120ths of a notch, positive = right
    JigglerSettings = 10 // Teensy only: "10_<min gap s>_<max gap s>_<give-up min>"; not input, no reply
  }
}