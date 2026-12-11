using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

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
      {
        pnlJiggle.Visibility = Visibility.Visible;
        ShowJigglerStatus();
        // The report arrives once a second; check twice as often so the countdowns don't lag by most of a second.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (s, e) => ShowJigglerStatus();
        timer.Start();
        Closed += (s, e) => timer.Stop();
      }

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

    private void ShowJigglerStatus()
    {
      var jiggler = _teensyLink.JigglerStatus;
      txtJigglerUnavailable.Visibility = jiggler == null ? Visibility.Visible : Visibility.Collapsed;
      grdJiggler.Visibility = jiggler == null ? Visibility.Collapsed : Visibility.Visible;
      if (jiggler == null)
        return;

      txtJigSwitch.Text = jiggler.SwitchOn ? "On" : "Off";
      txtJigSwitch.Foreground = jiggler.SwitchOn ? Brushes.Green : Brushes.DimGray;

      switch (jiggler.State)
      {
        case JigglerState.Off:
          txtJigState.Text = "Off: won't jiggle until the switch is turned on (Jiggle Now still works)";
          break;
        case JigglerState.Waiting:
          txtJigState.Text = "Waiting for a gap without input";
          break;
        case JigglerState.Jiggling:
          txtJigState.Text = "Jiggling now";
          break;
        case JigglerState.GaveUp:
          txtJigState.Text = "Gave up after the give-up time without input; any input restarts it";
          break;
      }

      txtJigNext.Text = jiggler.State == JigglerState.Waiting
        ? $"in {FormatDuration(jiggler.SecondsToNextJiggle)} (input restarts the wait)"
        : "–";
      txtJigGiveUp.Text = jiggler.State == JigglerState.Waiting || jiggler.State == JigglerState.Jiggling
        ? $"in {FormatDuration(jiggler.SecondsToGiveUp)} without input"
        : "–";
      txtJigLast.Text = jiggler.SecondsSinceLastJiggle.HasValue
        ? $"{FormatDuration(jiggler.SecondsSinceLastJiggle.Value)} ago; {jiggler.JiggleCount:N0} since the Fluffy Box powered up"
        : "None since the Fluffy Box powered up";

      txtJigSettings.Text = jiggler.Settings.Describe();
      txtJigMismatch.Visibility = jiggler.Settings.ToMessage() == JigglerSettings.Load().ToMessage()
        ? Visibility.Collapsed
        : Visibility.Visible;
    }

    private static string FormatDuration(int seconds)
    {
      if (seconds < 60)
        return $"{seconds} s";
      if (seconds < 3600)
        return $"{seconds / 60} min {seconds % 60} s";
      return $"{seconds / 3600} h {seconds / 60 % 60} min";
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
