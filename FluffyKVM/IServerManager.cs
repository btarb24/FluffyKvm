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

    /// <summary>Resumes forwarding and sends Ctrl+Alt+Delete to the receiver.</summary>
    void SendCtrlAltDeleteAndResume();

    /// <summary>
    /// Resumes forwarding and types the text on the receiver in the background. Characters with no key on
    /// this PC's keyboard layout are skipped. Pausing forwarding (Right Ctrl) or stopping cancels it.
    /// </summary>
    void TypeTextAndResume(string text);
  }
}
