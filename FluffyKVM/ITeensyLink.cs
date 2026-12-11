using System;

namespace FluffyKVM
{
  /// <summary>
  /// The server's always-open serial link to the Teensy through the FT232RL. It sends a heartbeat every second
  /// and listens for the Teensy's replies, whether or not keyboard and mouse input is being forwarded.
  /// </summary>
  public interface ITeensyLink
  {
    /// <summary>What the Teensy last said about itself. For display only.</summary>
    DestinationStatus Status { get; }

    /// <summary>
    /// What the Teensy last said about its jiggler; null while it isn't answering (or its firmware doesn't report it).
    /// Updated about once a second. StatusChanged is raised when the switch or state changes, not for the countdowns.
    /// </summary>
    JigglerStatus JigglerStatus { get; }

    /// <summary>True while the FT232RL's port is open.</summary>
    bool IsOpen { get; }

    /// <summary>Why the port couldn't be opened, or why it closed; null when it's fine.</summary>
    string PortError { get; }

    /// <summary>Raised from a background thread when Status, IsOpen or PortError changes.</summary>
    event EventHandler StatusChanged;

    /// <summary>Opens the FT232RL's port (closing any other), or closes it when null.</summary>
    void SetPort(string portName);

    /// <summary>The Teensy's replies are ignored while it's plugged into this PC, where they mean nothing.</summary>
    void SetTeensyOnThisPc(bool onThisPc);

    /// <summary>
    /// Sends the jiggler settings to the Teensy within a second, and again whenever the Teensy starts answering
    /// (e.g. the target PC powered it up), so it always ends up with the latest.
    /// </summary>
    void SetJigglerSettings(JigglerSettings settings);

    /// <summary>
    /// Asks the Teensy for one jiggle with the latest settings (any unsent ones go first), whether or not the
    /// jiggler is switched on. Returns false if the port isn't open or the write failed.
    /// </summary>
    bool JiggleNow();
  }
}
