namespace FluffyKVM
{
  /// <summary>How each jiggle moves. Values are sent to the Teensy; must match JiggleStyle in TeensyKVM.ino.</summary>
  public enum JiggleStyle
  {
    /// <summary>One pixel at a time.</summary>
    Glide = 0,
    /// <summary>The whole distance in one move.</summary>
    Jump = 1,
    /// <summary>Taps F15, which does nothing but counts as input; the pointer doesn't move.</summary>
    KeyPress = 2,
    /// <summary>
    /// Acts like a person using the mouse: several long, curved moves to other parts of the screen, with
    /// pauses of varying length between them. Ignores the pixel distances and ReturnToStart; with Mixed speed,
    /// each move picks its own.
    /// </summary>
    FullSimulation = 3
  }

  /// <summary>How fast a glide moves. Values are sent to the Teensy; must match JiggleSpeed in TeensyKVM.ino.</summary>
  public enum JiggleSpeed
  {
    Slow = 0,
    Normal = 1,
    Fast = 2,
    /// <summary>Slow, Normal or Fast, picked at random for each jiggle (each move, in a full simulation).</summary>
    Mixed = 3
  }

  /// <summary>
  /// How the Teensy's jiggler behaves. The server sends these as
  /// "10_&lt;min gap s&gt;_&lt;max gap s&gt;_&lt;give-up min&gt;_&lt;style&gt;_&lt;min px&gt;_&lt;max px&gt;_&lt;return 0|1&gt;_&lt;speed&gt;_&lt;press F15 0|1&gt;";
  /// the Teensy saves them in its EEPROM so they still apply when the server isn't running.
  /// </summary>
  public sealed class JigglerSettings
  {
    // Must match the limits in TeensyKVM.ino, which ignores anything outside them.
    public const int MinGapSecondsLimit = 5;
    public const int MaxGapSecondsLimit = 3600;
    public const int MinGiveUpMinutes = 1;
    public const int MaxGiveUpMinutes = 1440;
    public const int MinPixelsLimit = 1;
    public const int MaxPixelsLimit = 50;

    public const int DefaultMinGapSeconds = 90;
    public const int DefaultMaxGapSeconds = 270;
    public const int DefaultGiveUpMinutes = 60;
    public const JiggleStyle DefaultStyle = JiggleStyle.Glide;
    public const int DefaultMinPixels = 2;
    public const int DefaultMaxPixels = 5;
    public const bool DefaultReturnToStart = true;
    public const JiggleSpeed DefaultSpeed = JiggleSpeed.Normal;
    public const bool DefaultPressF15 = false;

    public JigglerSettings(int minGapSeconds, int maxGapSeconds, int giveUpMinutes,
      JiggleStyle style, int minPixels, int maxPixels, bool returnToStart, JiggleSpeed speed, bool pressF15)
    {
      MinGapSeconds = minGapSeconds;
      MaxGapSeconds = maxGapSeconds;
      GiveUpMinutes = giveUpMinutes;
      Style = style;
      MinPixels = minPixels;
      MaxPixels = maxPixels;
      ReturnToStart = returnToStart;
      Speed = speed;
      PressF15 = pressF15;
    }

    public static JigglerSettings Defaults => new JigglerSettings(DefaultMinGapSeconds, DefaultMaxGapSeconds, DefaultGiveUpMinutes,
      DefaultStyle, DefaultMinPixels, DefaultMaxPixels, DefaultReturnToStart, DefaultSpeed, DefaultPressF15);

    /// <summary>Shortest random gap between jiggles.</summary>
    public int MinGapSeconds { get; }

    /// <summary>Longest random gap between jiggles.</summary>
    public int MaxGapSeconds { get; }

    /// <summary>Stop jiggling after this long without real input, so the target still locks if you've left.</summary>
    public int GiveUpMinutes { get; }

    public JiggleStyle Style { get; }

    /// <summary>Shortest random distance moved, in pixels. Only used for Glide and Jump.</summary>
    public int MinPixels { get; }

    /// <summary>Longest random distance moved, in pixels. Only used for Glide and Jump.</summary>
    public int MaxPixels { get; }

    /// <summary>Move back afterwards, so the pointer doesn't drift. Only used for Glide and Jump.</summary>
    public bool ReturnToStart { get; }

    /// <summary>Only used for Glide and FullSimulation.</summary>
    public JiggleSpeed Speed { get; }

    /// <summary>Also tap F15 after each mouse jiggle, for programs that only watch the keyboard. Not used for KeyPress, which already does.</summary>
    public bool PressF15 { get; }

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
      if (!System.Enum.IsDefined(typeof(JiggleStyle), Style) || !System.Enum.IsDefined(typeof(JiggleSpeed), Speed))
        return "Choose a movement and a speed.";
      if (MinPixels < MinPixelsLimit || MinPixels > MaxPixelsLimit ||
          MaxPixels < MinPixelsLimit || MaxPixels > MaxPixelsLimit)
        return $"Both distances must be between {MinPixelsLimit} and {MaxPixelsLimit} pixels.";
      if (MaxPixels < MinPixels)
        return "The second distance can't be smaller than the first.";
      return null;
    }

    /// <summary>One line for the Debug window, e.g. "Every 5–7 s, off after 60 min; Glide 20–50 px, Fast, returns".</summary>
    public string Describe()
    {
      string movement;
      switch (Style)
      {
        case JiggleStyle.Glide: movement = $"Glide {MinPixels}–{MaxPixels} px, {Speed}"; break;
        case JiggleStyle.Jump: movement = $"Jump {MinPixels}–{MaxPixels} px"; break;
        case JiggleStyle.KeyPress: movement = "Key press (F15)"; break;
        case JiggleStyle.FullSimulation: movement = $"Full simulation, {Speed}"; break;
        default: movement = $"Unknown movement {(int)Style}"; break;
      }
      if (Style == JiggleStyle.Glide || Style == JiggleStyle.Jump)
        movement += ReturnToStart ? ", returns" : ", doesn't return";
      if (PressF15 && Style != JiggleStyle.KeyPress)
        movement += ", then F15";

      return $"Every {MinGapSeconds}–{MaxGapSeconds} s, off after {GiveUpMinutes} min; {movement}";
    }

    public string ToMessage() =>
      $"{(int)MessageType.JigglerSettings}_{MinGapSeconds}_{MaxGapSeconds}_{GiveUpMinutes}" +
      $"_{(int)Style}_{MinPixels}_{MaxPixels}_{(ReturnToStart ? 1 : 0)}_{(int)Speed}_{(PressF15 ? 1 : 0)}";

    public static JigglerSettings Load()
    {
      var s = Properties.Settings.Default;
      var settings = new JigglerSettings(s.jiggleMinGapSeconds, s.jiggleMaxGapSeconds, s.jiggleGiveUpMinutes,
        (JiggleStyle)s.jiggleStyle, s.jiggleMinPixels, s.jiggleMaxPixels, s.jiggleReturnToStart, (JiggleSpeed)s.jiggleSpeed, s.jigglePressF15);
      return settings.Validate() == null ? settings : Defaults;
    }

    public void Save()
    {
      var s = Properties.Settings.Default;
      s.jiggleMinGapSeconds = MinGapSeconds;
      s.jiggleMaxGapSeconds = MaxGapSeconds;
      s.jiggleGiveUpMinutes = GiveUpMinutes;
      s.jiggleStyle = (int)Style;
      s.jiggleMinPixels = MinPixels;
      s.jiggleMaxPixels = MaxPixels;
      s.jiggleReturnToStart = ReturnToStart;
      s.jiggleSpeed = (int)Speed;
      s.jigglePressF15 = PressF15;
      s.Save();
    }
  }
}
