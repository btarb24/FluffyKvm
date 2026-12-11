using System.Windows;

namespace FluffyKVM
{
  /// <summary>Server settings. On OK the jiggler settings are saved; read them from <see cref="JigglerSettings"/>.</summary>
  public partial class SettingsWindow : Window
  {
    public SettingsWindow(JigglerSettings current)
    {
      InitializeComponent();
      FillIn(current);
      JigglerSettings = current;
    }

    public JigglerSettings JigglerSettings { get; private set; }

    private void FillIn(JigglerSettings settings)
    {
      txtMinGap.Text = settings.MinGapSeconds.ToString();
      txtMaxGap.Text = settings.MaxGapSeconds.ToString();
      txtGiveUp.Text = settings.GiveUpMinutes.ToString();
    }

    private void BtnDefaults_Click(object sender, RoutedEventArgs e)
    {
      FillIn(JigglerSettings.Defaults);
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
      if (!int.TryParse(txtMinGap.Text.Trim(), out var minGap) ||
          !int.TryParse(txtMaxGap.Text.Trim(), out var maxGap) ||
          !int.TryParse(txtGiveUp.Text.Trim(), out var giveUp))
      {
        MessageBox.Show(this, "Enter whole numbers.", "Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
        return;
      }

      var settings = new JigglerSettings(minGap, maxGap, giveUp);
      var problem = settings.Validate();
      if (problem != null)
      {
        MessageBox.Show(this, problem, "Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
        return;
      }

      settings.Save();
      JigglerSettings = settings;
      DialogResult = true;
    }
  }
}
