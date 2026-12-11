using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FluffyKVM
{
  /// <summary>
  /// System tray icon: a paw print tinted by link state. Double-click (or Show) brings the window
  /// back; Exit closes it. The same icons are used for the window/taskbar icon.
  /// </summary>
  public sealed class TrayIcon : IDisposable
  {
    private readonly NotifyIcon _notifyIcon;
    private readonly Dictionary<LinkState, Icon> _icons = new Dictionary<LinkState, Icon>
    {
      { LinkState.Disconnected, DrawPawIcon(Color.FromArgb(210, 50, 50)) },
      { LinkState.Sending, DrawPawIcon(Color.FromArgb(46, 160, 67)) },
      { LinkState.Paused, DrawPawIcon(Color.FromArgb(230, 180, 0)) },
    };

    private readonly ToolStripItem _settingsItem;

    public event EventHandler ShowRequested;
    public event EventHandler SettingsRequested;
    public event EventHandler DebugRequested;
    public event EventHandler ExitRequested;

    public TrayIcon()
    {
      var menu = new ContextMenuStrip();
      menu.Items.Add("Show", null, (s, e) => ShowRequested?.Invoke(this, EventArgs.Empty));
      _settingsItem = menu.Items.Add("Settings", null, (s, e) => SettingsRequested?.Invoke(this, EventArgs.Empty));
      _settingsItem.Visible = false;
      menu.Items.Add("Debug", null, (s, e) => DebugRequested?.Invoke(this, EventArgs.Empty));
      menu.Items.Add("Exit", null, (s, e) => ExitRequested?.Invoke(this, EventArgs.Empty));

      _notifyIcon = new NotifyIcon { ContextMenuStrip = menu, Icon = _icons[LinkState.Disconnected], Visible = true };
      _notifyIcon.DoubleClick += (s, e) => ShowRequested?.Invoke(this, EventArgs.Empty);
    }

    public Icon GetIcon(LinkState state) => _icons[state];

    /// <summary>Server only: the settings are for the Fluffy Box. Hidden until turned on.</summary>
    public bool ShowSettingsItem
    {
      get => _settingsItem.Visible;
      set => _settingsItem.Visible = value;
    }

    public void Update(LinkState state, string tooltip)
    {
      _notifyIcon.Icon = _icons[state];
      _notifyIcon.Text = tooltip.Length > 63 ? tooltip.Substring(0, 63) : tooltip; // Windows' limit
    }

    public void Dispose()
    {
      // Hide first, or a dead icon lingers in the tray until the mouse passes over it.
      _notifyIcon.Visible = false;
      _notifyIcon.Dispose();
      foreach (var icon in _icons.Values)
        icon.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    // Hand-placed 16x16 pixel art (Windows shows these icons at 16x16, where a scaled-down drawing turns to mush):
    // a paw print, for Fluffy, tilted so the toes don't read as eyes in a face. 'c' is the state colour, '.' is clear. The gaps between toes and pad must stay
    // clear (no outline) or the toes merge into a blob at actual size.
    private static readonly string[] PawPixels =
    {
      "................",
      "......cc........",
      "......ccc.......",
      ".....cccc..cc...",
      ".ccc..cc..cccc..",
      ".ccc......ccc...",
      ".ccc......ccc...",
      "..cc..c.........",
      "....ccccc...ccc.",
      "...ccccccc..ccc.",
      "..ccccccccc.ccc.",
      "..ccccccccc.....",
      "...cccccccc.....",
      ".....cccccc.....",
      "........cc......",
      "................",
    };

    private static Icon DrawPawIcon(Color color)
    {
      using (var bitmap = new Bitmap(16, 16))
      {
        for (var y = 0; y < 16; y++)
          for (var x = 0; x < 16; x++)
            bitmap.SetPixel(x, y, PawPixels[y][x] == 'c' ? color : Color.Transparent);

        var handle = bitmap.GetHicon();
        try
        {
          return (Icon)Icon.FromHandle(handle).Clone();
        }
        finally
        {
          DestroyIcon(handle);
        }
      }
    }
  }
}
