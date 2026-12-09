using System;

namespace FluffyKVM
{
  /// <summary>Server-only controls the window offers while running.</summary>
  public interface IServerManager : IManager
  {
    /// <summary>False while forwarding is paused with the bail-out key (Right Ctrl).</summary>
    bool IsForwarding { get; }

    /// <summary>Raised with the new IsForwarding value, possibly from inside the keyboard hook.</summary>
    event EventHandler<bool> ForwardingChanged;

    /// <summary>What the Teensy last said about itself; always Unknown outside Teensy mode. For display only.</summary>
    DestinationStatus DestinationStatus { get; }

    /// <summary>Raised from a background thread when DestinationStatus changes.</summary>
    event EventHandler<DestinationStatus> DestinationStatusChanged;

    /// <summary>Tells Teensy mode whether the Teensy is plugged into this PC, where its replies mean nothing.</summary>
    void SetTeensyOnThisPc(bool onThisPc);

    /// <summary>Resumes forwarding and sends Ctrl+Alt+Delete to the receiver.</summary>
    void SendCtrlAltDeleteAndResume();

    /// <summary>
    /// Resumes forwarding and types the text on the receiver in the background. Characters with no key on
    /// this PC's keyboard layout are skipped. Pausing forwarding (Right Ctrl) or stopping cancels it.
    /// </summary>
    void TypeTextAndResume(string text);
  }
}
