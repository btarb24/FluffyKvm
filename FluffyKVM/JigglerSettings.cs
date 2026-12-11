namespace FluffyKVM
{
  /// <summary>
  /// How the Teensy's jiggler behaves. The server sends these as "10_&lt;min seconds&gt;_&lt;max seconds&gt;_&lt;give-up minutes&gt;";
  /// the Teensy saves them in its EEPROM so they still apply when the server isn't running.
  /// </summary>
  public sealed class JigglerSettings
  {
    // Must match the limits in TeensyKVM.ino, which ignores anything outside them.
    public const int MinGapSecondsLimit = 5;
    public const int MaxGapSecondsLimit = 3600;
    public const int MinGiveUpMinutes = 1;
    public const int MaxGiveUpMinutes = 1440;

    public const int DefaultMinGapSeconds = 90;
    public const int DefaultMaxGapSeconds = 270;
    public const int DefaultGiveUpMinutes = 60;

    public JigglerSettings(int minGapSeconds, int maxGapSeconds, int giveUpMinutes)
    {
      MinGapSeconds = minGapSeconds;
      MaxGapSeconds = maxGapSeconds;
      GiveUpMinutes = giveUpMinutes;
    }

    public static JigglerSettings Defaults => new JigglerSettings(DefaultMinGapSeconds, DefaultMaxGapSeconds, DefaultGiveUpMinutes);

    /// <summary>Shortest random gap between jiggles.</summary>
    public int MinGapSeconds { get; }

    /// <summary>Longest random gap between jiggles.</summary>
    public int MaxGapSeconds { get; }

    /// <summary>Stop jiggling after this long without real input, so the target still locks if you've left.</summary>
    public int GiveUpMinutes { get; }

    /// <summary>Why these can't be used, or null if they can.</summary>
    public string Validate()
    {
      if (MinGapSeconds < MinGapSecondsLimit || MinGapSeconds > MaxGapSecondsLimit ||
          MaxGapSeconds < MinGapSecondsLimit || MaxGapSeconds > MaxGapSecondsLimit)
        return $"Both jiggle times must be between {MinGapSecondsLimit} and {MaxGapSecondsLimit} seconds.";
      if (MaxGapSeconds < MinGapSeconds)
        return "The second jiggle time can't be smaller than the first.";
      if (GiveUpMinutes < MinGiveUpMinutes || GiveUpMinutes > MaxGiveUpMinutes)
        return $"Deactivate after must be between {MinGiveUpMinutes} and {MaxGiveUpMinutes} minutes.";
      return null;
    }

    public string ToMessage() => $"{(int)MessageType.JigglerSettings}_{MinGapSeconds}_{MaxGapSeconds}_{GiveUpMinutes}";

    public static JigglerSettings Load()
    {
      var s = Properties.Settings.Default;
      var settings = new JigglerSettings(s.jiggleMinGapSeconds, s.jiggleMaxGapSeconds, s.jiggleGiveUpMinutes);
      return settings.Validate() == null ? settings : Defaults;
    }

    public void Save()
    {
      var s = Properties.Settings.Default;
      s.jiggleMinGapSeconds = MinGapSeconds;
      s.jiggleMaxGapSeconds = MaxGapSeconds;
      s.jiggleGiveUpMinutes = GiveUpMinutes;
      s.Save();
    }
  }
}
