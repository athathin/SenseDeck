using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using SenseDeck.Services;

namespace SenseDeck;

/// <summary>
/// The overlay: a small see-through box in a corner of the main screen, over every window (also games in windowed or borderless mode),
/// listing the chosen sensors. Clicks go through it. Shown and hidden from the tray, Settings or the hotkey (Ctrl+Alt+O).
/// </summary>
internal sealed class OverlayWindow : Window
{
    private readonly Grid _grid = new();
    private readonly Border _box;
    private readonly List<(string Id, TextBlock Name, TextBlock Value)> _rows = [];
    private int _topTicks;

    public OverlayWindow()
    {
        Title = "SenseDeck overlay";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true;
        _box = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6, 12, 7), Child = _grid };
        Content = _box;
        SourceInitialized += (_, _) => Native.ClickThrough(new WindowInteropHelper(this).Handle);
        SizeChanged += (_, _) => Place();
        Rebuild();
        base.Show();
    }

    /// <summary>Makes the rows again (the sensors, size or look changed).</summary>
    public void Rebuild()
    {
        var s = Store.Current;
        _box.Background = new SolidColorBrush(Color.FromArgb((byte)(Math.Clamp(s.OverlayOpacity, 0.2, 1) * 255), 0x10, 0x11, 0x16));
        _grid.Children.Clear();
        _grid.RowDefinitions.Clear();
        _grid.ColumnDefinitions.Clear();
        _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _rows.Clear();
        var size = Math.Clamp(s.OverlaySize, 9, 28);
        foreach (var id in s.OverlaySensors)
        {
            var row = _grid.RowDefinitions.Count;
            _grid.RowDefinitions.Add(new RowDefinition());
            var name = new TextBlock { FontSize = size, Foreground = new SolidColorBrush(Color.FromRgb(0xB8, 0xBB, 0xCC)), Margin = new Thickness(0, 1, 14, 1) };
            var value = new TextBlock { FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 1, 0, 1) };
            Grid.SetRow(name, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            _grid.Children.Add(name);
            _grid.Children.Add(value);
            _rows.Add((id, name, value));
        }
        if (_rows.Count == 0)
        {
            _grid.RowDefinitions.Add(new RowDefinition());
            _grid.Children.Add(new TextBlock { Text = "No sensors chosen (Settings › Overlay)", FontSize = size, Foreground = Brushes.White });
        }
        Place();
    }

    /// <summary>The latest values.</summary>
    public void Show(Snapshot snap)
    {
        foreach (var (id, name, value) in _rows)
        {
            var s = snap.Find(id);
            name.Text = s is null ? "…" : s.LongLabel;
            var level = s is null ? 0 : Picks.Level(s.Type, s.Value);
            var asleep = s is not null && snap.Hardware.FirstOrDefault(h => h.Id == s.HardwareId)?.Asleep == true;
            value.Text = s is null ? "" : s.Value is null ? (asleep ? "asleep" : "—") : Units.Format(s, s.Value);
            value.Foreground = level switch { 2 => Ui.R("Danger"), 1 => Ui.R("Warn"), _ => Brushes.White };
        }
        // every few seconds, back on top (a game or another always-on-top window may have covered it)
        if (++_topTicks % 5 == 0) Native.BringToTop(new WindowInteropHelper(this).Handle);
    }

    private void Place()
    {
        var area = SystemParameters.WorkArea;
        const double margin = 12;
        var corner = Store.Current.OverlayCorner;
        Left = corner is 0 or 2 ? area.Left + margin : area.Right - ActualWidth - margin;
        Top = corner is 0 or 1 ? area.Top + margin : area.Bottom - ActualHeight - margin;
    }
}
