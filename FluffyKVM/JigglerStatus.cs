namespace FluffyKVM
{
  public enum JigglerState
  {
    /// <summary>The switch on the Fluffy Box is off.</summary>
    Off,
    /// <summary>On, and will jiggle once the gap passes without input.</summary>
    Waiting,
    /// <summary>In the middle of a jiggle (a full simulation takes a few seconds).</summary>
    Jiggling,
    /// <summary>On, but stopped after the give-up time without input, so the target can lock.</summary>
    GaveUp
  }

  /// <summary>
  /// What the Teensy says about its jiggler, from the end of each heartbeat reply:
  /// "_&lt;switch 0|1&gt;_&lt;O|W|J|G&gt;_&lt;s to next jiggle&gt;_&lt;s to give up&gt;_&lt;s since last jiggle, -1 if none&gt;_&lt;count&gt;"
  /// then its settings, in JigglerSettings.ToMessage's order. Must match printJigglerStatus in TeensyKVM.ino.
  /// </summary>
  public sealed class JigglerStatus
  {
    // Firmware from before Press F15 sends one field fewer; it's read as off.
    private const int MinFieldCount = 14;
    private const int FieldCount = 15;

    public bool SwitchOn { get; private set; }
    public JigglerState State { get; private set; }
    /// <summary>Only meaningful while Waiting.</summary>
    public int SecondsToNextJiggle { get; private set; }
    public int SecondsToGiveUp { get; private set; }
    /// <summary>Null if it hasn't jiggled since it powered up.</summary>
    public int? SecondsSinceLastJiggle { get; private set; }
    /// <summary>Since it powered up.</summary>
    public int JiggleCount { get; private set; }
    /// <summary>The settings the Teensy is actually using.</summary>
    public JigglerSettings Settings { get; private set; }

    /// <summary>Reads the fields starting at <paramref name="start"/>, or returns null if they're missing or malformed (e.g. older firmware).</summary>
    public static JigglerStatus Parse(string[] parts, int start)
    {
      if (parts.Length < start + MinFieldCount || parts[start + 1].Length != 1)
        return null;

      var numbers = new int[FieldCount];
      for (var i = 0; i < FieldCount && start + i < parts.Length; i++)
        if (i != 1 && !int.TryParse(parts[start + i], out numbers[i]))
          return null;

      JigglerState state;
      switch (parts[start + 1][0])
      {
        case 'O': state = JigglerState.Off; break;
        case 'W': state = JigglerState.Waiting; break;
        case 'J': state = JigglerState.Jiggling; break;
        case 'G': state = JigglerState.GaveUp; break;
        default: return null;
      }

      return new JigglerStatus
      {
        SwitchOn = numbers[0] != 0,
        State = state,
        SecondsToNextJiggle = numbers[2],
        SecondsToGiveUp = numbers[3],
        SecondsSinceLastJiggle = numbers[4] < 0 ? (int?)null : numbers[4],
        JiggleCount = numbers[5],
        Settings = new JigglerSettings(numbers[6], numbers[7], numbers[8], (JiggleStyle)numbers[9],
          numbers[10], numbers[11], numbers[12] != 0, (JiggleSpeed)numbers[13], numbers[14] != 0),
      };
    }
  }
}
