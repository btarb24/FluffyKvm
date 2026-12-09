namespace FluffyKVM
{
  /// <summary>What the Teensy's replies to the heartbeat say about it. For display only.</summary>
  public enum DestinationStatus
  {
    /// <summary>Not connected, or no reply yet since connecting.</summary>
    Unknown,
    /// <summary>Replying, and the target PC is using it as a keyboard and mouse.</summary>
    Ready,
    /// <summary>Replying, but the target PC has suspended its USB port (asleep).</summary>
    TargetAsleep,
    /// <summary>Replying, but no PC has set it up as a keyboard and mouse (e.g. powered by a charger).</summary>
    NotSetUp,
    /// <summary>No reply recently: the target PC may be off, or the Teensy unplugged or on old firmware.</summary>
    NoReply,
  }
}
