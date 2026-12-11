using System.Windows;

namespace FluffyKVM
{
  /// <summary>
  /// Shows the messages being sent and how many. Opened from the tray menu; not owned by the main window,
  /// so it stays up while the main window is in the tray.
  /// </summary>
  public partial class DebugWindow : Window
  {
    private const int MaxMessages = 30;

    // While filling in the checkboxes: don't save half-loaded choices.
    private bool _loading = true;

    // Server only; null in the client.
    private readonly ITeensyLink _teensyLink;

    public DebugWindow(int count, ITeensyLink teensyLink = null)
    {
      InitializeComponent();

      _teensyLink = teensyLink;
      if (_teensyLink != null)
        pnlJiggle.Visibility = Visibility.Visible;

      chkShowKbMessages.IsChecked = Properties.Settings.Default.showKeyboardMessages;
      chkShowMouseMessages.IsChecked = Properties.Settings.Default.showMouseMessages;
      chkShowCount.IsChecked = Properties.Settings.Default.showCount;
      _loading = false;
      UpdateCountVisibility();
      SetCount(count);
    }

    public void SetCount(int count)
    {
      if (chkShowCount.IsChecked == true)
        lblCount.Text = count.ToString();
    }

    /// <summary>Must be called on the UI thread.</summary>
    public void AddActivity(MessageActivityEventArgs args, int count)
    {
      SetCount(count);

      bool showMessage = false;
      switch (args.MessageType)
      {
        case MessageType.General:
          showMessage = true;
          break;

        case MessageType.KeyDown:
        case MessageType.KeyUp:
        case MessageType.LockKeySync:
          showMessage = chkShowKbMessages.IsChecked == true;
          break;

        case MessageType.MouseMove:
        case MessageType.MouseDown:
        case MessageType.MouseUp:
        case MessageType.MouseWheel:
        case MessageType.MouseHWheel:
          showMessage = chkShowMouseMessages.IsChecked == true;
          break;
      }

      if (!showMessage)
        return;

      lstMessages.Items.Insert(0, AdaptMessageActivityForDisplay(args));
      if (lstMessages.Items.Count > MaxMessages)
        lstMessages.Items.RemoveAt(MaxMessages);
    }

    private static string AdaptMessageActivityForDisplay(MessageActivityEventArgs args)
    {
      var action = "";
      switch (args.MessageType)
      {
        case MessageType.General:
          action = "gen";
          break;
        case MessageType.KeyDown:
          action = "kDn";
          break;
        case MessageType.KeyUp:
          action = "kUp";
          break;
        case MessageType.MouseMove:
          action = "mMo";
          break;
        case MessageType.MouseDown:
          action = "mDn";
          break;
        case MessageType.MouseUp:
          action = "mUp";
          break;
        case MessageType.MouseWheel:
          action = "mWh";
          break;
        case MessageType.MouseHWheel:
          action = "mHWh";
          break;
        case MessageType.LockKeySync:
          action = "LockKeySync";
          break;
      }

      return $"{action} {args.Message.Substring(2)}";
    }

    private void BtnJiggleNow_Click(object sender, RoutedEventArgs e)
    {
      if (!_teensyLink.JiggleNow())
        lblJiggleResult.Text = "Couldn't send: the FT232RL isn't plugged in or its port isn't open (Fluffy Box mode only).";
      else if (_teensyLink.Status == DestinationStatus.NoReply || _teensyLink.Status == DestinationStatus.Unknown)
        lblJiggleResult.Text = "Sent, but the Fluffy Box isn't answering, so it may not have jiggled.";
      else
        lblJiggleResult.Text = $"Sent at {System.DateTime.Now:T}.";
    }

    private void ChkShowMessages_Changed(object sender, RoutedEventArgs e)
    {
      if (_loading)
        return;

      lstMessages.Items.Clear();
      SaveChoices();
    }

    private void ChkShowCount_Changed(object sender, RoutedEventArgs e)
    {
      if (_loading)
        return;

      UpdateCountVisibility();
      SaveChoices();
    }

    private void UpdateCountVisibility()
    {
      lblCount.Visibility = chkShowCount.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SaveChoices()
    {
      Properties.Settings.Default.showKeyboardMessages = chkShowKbMessages.IsChecked == true;
      Properties.Settings.Default.showMouseMessages = chkShowMouseMessages.IsChecked == true;
      Properties.Settings.Default.showCount = chkShowCount.IsChecked == true;
      Properties.Settings.Default.Save();
    }
  }
}
