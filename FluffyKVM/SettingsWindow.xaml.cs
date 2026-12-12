using System.Windows;

namespace FluffyKVM
{
  /// <summary>
  /// Server settings. On OK everything is saved; the jiggler settings are also in <see cref="JigglerSettings"/>
  /// so they can be sent to the Fluffy Box.
  /// </summary>
  public partial class SettingsWindow : Window
  {
    public SettingsWindow(JigglerSettings current)
    {
      InitializeComponent();
      FillIn(current);
      chkAutoConnect.IsChecked = Properties.Settings.Default.autoConnect;
      chkAutoConnectSending.IsChecked = Properties.Settings.Default.autoConnectSending;
      UpdateAutoConnectSending();
      JigglerSettings = current;
    }

    public JigglerSettings JigglerSettings { get; private set; }

    private void FillIn(JigglerSettings settings)
    {
      txtMinGap.Text = settings.MinGapSeconds.ToString();
      txtMaxGap.Text = settings.MaxGapSeconds.ToString();
      txtGiveUp.Text = settings.GiveUpMinutes.ToString();
      cmbStyle.SelectedIndex = (int)settings.Style;
      cmbSpeed.SelectedIndex = (int)settings.Speed;
      txtMinPixels.Text = settings.MinPixels.ToString();
      txtMaxPixels.Text = settings.MaxPixels.ToString();
      chkReturnToStart.IsChecked = settings.ReturnToStart;
      chkPressF15.IsChecked = settings.PressF15;
      UpdateMovementControls();
    }

    // Distance and returning only apply to gliding and jumping (a full simulation picks its own spots and leaves
    // the pointer at the last one); speed only to the styles that move step by step; F15 to the mouse styles.
    private void UpdateMovementControls()
    {
      var style = (JiggleStyle)cmbStyle.SelectedIndex;
      var smallMove = style == JiggleStyle.Glide || style == JiggleStyle.Jump;
      pnlDistance.IsEnabled = smallMove;
      chkReturnToStart.IsEnabled = smallMove;
      chkPressF15.IsEnabled = style != JiggleStyle.KeyPress; // already presses F15
      lblSpeed.IsEnabled = cmbSpeed.IsEnabled = style == JiggleStyle.Glide || style == JiggleStyle.FullSimulation;
    }

    private void CmbStyle_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
      // SelectionChanged can fire during InitializeComponent, before the other controls exist.
      if (chkPressF15 != null)
        UpdateMovementControls();
    }

    // Send mode only applies to auto connecting.
    private void UpdateAutoConnectSending()
    {
      chkAutoConnectSending.IsEnabled = chkAutoConnect.IsChecked == true;
    }

    private void ChkAutoConnect_Changed(object sender, RoutedEventArgs e)
    {
      // Checked fires during InitializeComponent, before the dependent checkbox exists.
      if (chkAutoConnectSending != null)
        UpdateAutoConnectSending();
    }

    private void BtnDefaults_Click(object sender, RoutedEventArgs e)
    {
      FillIn(JigglerSettings.Defaults);
      chkAutoConnect.IsChecked = false;
      chkAutoConnectSending.IsChecked = false;
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
      if (!int.TryParse(txtMinGap.Text.Trim(), out var minGap) ||
          !int.TryParse(txtMaxGap.Text.Trim(), out var maxGap) ||
          !int.TryParse(txtGiveUp.Text.Trim(), out var giveUp) ||
          !int.TryParse(txtMinPixels.Text.Trim(), out var minPixels) ||
          !int.TryParse(txtMaxPixels.Text.Trim(), out var maxPixels))
      {
        MessageBox.Show(this, "Enter whole numbers.", "Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
        return;
      }

      var settings = new JigglerSettings(minGap, maxGap, giveUp, (JiggleStyle)cmbStyle.SelectedIndex,
        minPixels, maxPixels, chkReturnToStart.IsChecked == true, (JiggleSpeed)cmbSpeed.SelectedIndex,
        chkPressF15.IsChecked == true);
      var problem = settings.Validate();
      if (problem != null)
      {
        MessageBox.Show(this, problem, "Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
        return;
      }

      Properties.Settings.Default.autoConnect = chkAutoConnect.IsChecked == true;
      Properties.Settings.Default.autoConnectSending = chkAutoConnectSending.IsChecked == true;
      settings.Save(); // Saves all of Properties.Settings.Default.
      JigglerSettings = settings;
      DialogResult = true;
    }
  }
}
