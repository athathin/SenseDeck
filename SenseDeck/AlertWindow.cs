using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using SenseDeck.Services;

namespace SenseDeck;

/// <summary>
/// An alert: a card in the bottom right corner, over other windows but without taking the keyboard. It stays until dismissed (or the
/// value is back to normal for a minute); "Show" opens the sensor's graph. Several stack upwards.
/// </summary>
internal sealed class AlertWindow : Window
{
    private static readonly List<AlertWindow> Showing = [];
    private const double CardWidth = 360;

    private readonly string _rule;
    private readonly TextBlock _detail;
    private DispatcherTimer? _closeLater;

    public static void Show(string rule, string title, string text, string? sensor) =>
        Notice(rule, title, text, G.Temperature, "Danger", rule == "test" ? null : () => App.Current.ShowPage("graphs", sensor));

    /// <summary>Any card: an icon and color ("Danger", "Warn", "Accent"), and what "Show" opens (none = no button but Dismiss).</summary>
    public static void Notice(string key, string title, string text, string glyph, string color, Action? open, bool sound = true)
    {
        foreach (var old in Showing.Where(w => w._rule == key).ToList()) old.Done();
        var w = new AlertWindow(key, title, text, glyph, color, open);
        Showing.Add(w);
        w.Show();
        Arrange();
        if (sound && Store.Current.AlertSound) Sound();
    }

    /// <summary>The value is back to normal: the card says so and closes after a minute.</summary>
    public static void Cleared(string rule)
    {
        foreach (var w in Showing.Where(w => w._rule == rule).ToList())
        {
            w._detail.Text += "\nBack to normal now.";
            w._closeLater = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            w._closeLater.Tick += (_, _) => { w._closeLater.Stop(); if (Showing.Contains(w)) w.Done(); };
            w._closeLater.Start();
        }
    }

    /// <summary>A test card (Alerts page).</summary>
    public static void Test() => Show("test", "CPU Package is hot", "96 °C — above 95 °C for 10 s", null);

    public static void CloseAll()
    {
        foreach (var w in Showing.ToList()) w.Close();
        Showing.Clear();
    }

    private static void Sound()
    {
        try
        {
            var wav = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", "Windows Notify System Generic.wav");
            if (File.Exists(wav)) new System.Media.SoundPlayer(wav).Play();
            else System.Media.SystemSounds.Asterisk.Play();
        }
        catch (Exception e) { Log.Write(e, "Alert sound"); }
    }

    /// <summary>Stacks the cards from the bottom right corner upwards.</summary>
    private static void Arrange()
    {
        var area = SystemParameters.WorkArea;
        var bottom = area.Bottom;
        foreach (var w in Showing)
        {
            w.UpdateLayout();
            w.Left = area.Right - w.ActualWidth;
            w.Top = bottom - w.ActualHeight;
            bottom = w.Top + 16;   // the cards' shadow margins overlap
        }
    }

    private AlertWindow(string rule, string title, string text, string glyph, string colorKey, Action? show)
    {
        _rule = rule;
        Title = "SenseDeck: " + title;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = new FontFamily("Segoe UI");
        Foreground = Ui.R("Text");
        UseLayoutRounding = true;

        var color = Ui.R(colorKey);
        var panel = new StackPanel { Width = CardWidth };
        var head = new DockPanel();
        var close = Ui.IconButton(G.Close, "Dismiss", Done, 11);
        close.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        var iconText = Ui.Glyph(glyph, 16, color);
        iconText.HorizontalAlignment = HorizontalAlignment.Center;
        var icon = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(9),
            Background = Ui.R("Card"),
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Child = iconText
        };
        DockPanel.SetDock(icon, Dock.Left);
        head.Children.Add(icon);
        var words = new StackPanel();
        words.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        _detail = Ui.Muted(text, 12.5, new Thickness(0, 3, 0, 0));
        words.Children.Add(_detail);
        head.Children.Add(words);
        panel.Children.Add(head);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var open = new Button { Content = show is null ? "OK" : "Show", Style = Ui.S("AccentButton"), Padding = new Thickness(16, 6, 16, 6) };
        Ui.AutomationName(open, "Show");
        open.Click += (_, _) =>
        {
            Done();
            show?.Invoke();
        };
        buttons.Children.Add(open);
        panel.Children.Add(buttons);

        var card = Ui.CardBorder(panel, new Thickness(16, 14, 12, 14));
        card.BorderBrush = color;
        card.Margin = new Thickness(16);
        card.Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 3, Opacity = 0.55, Color = Colors.Black };
        Content = card;
    }

    private void Done()
    {
        _closeLater?.Stop();
        Showing.Remove(this);
        Close();
        Arrange();
    }
}
