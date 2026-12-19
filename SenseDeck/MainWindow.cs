using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SenseDeck.Services;

namespace SenseDeck;

/// <summary>
/// SenseDeck's window: pages on the left (Overview, Sensors, Graphs, Alerts, System, then Settings), the chosen page on the right.
/// Pages are made when opened and updated after every reading while the window shows.
/// </summary>
internal sealed partial class MainWindow : Window
{
    private readonly StackPanel _nav = new();
    private readonly TextBlock _title = new() { FontSize = 21, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _subtitle = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 5, 0, 0) };
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl _body = new() { Focusable = false };
    private readonly Border _banner = new() { Visibility = Visibility.Collapsed };

    private string _page = "overview";
    private Action<Snapshot>? _update;
    /// <summary>Undoes what the open page hooked up (events), when another page opens.</summary>
    private Action? _leavePage;
    /// <summary>The open page's search box (Ctrl+F).</summary>
    private TextBox? _searchBox;

    public MainWindow()
    {
        var s = Store.Current;
        Title = "SenseDeck" + (App.Limited && !Paths.TestCopy ? " (limited)" : "");
        Width = s.Width;
        Height = s.Height;
        MinWidth = 900;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (s.Maximized) WindowState = WindowState.Maximized;
        Background = Ui.R("Bg");
        Foreground = Ui.R("Text");
        FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true;
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/icon.ico"));
        App.DarkTitleBar(this);

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(212) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.Children.Add(BuildNav());
        var body = BuildBody();
        Grid.SetColumn(body, 1);
        root.Children.Add(body);
        Content = root;

        InputBindings.Add(new KeyBinding(new Command(() => Go(_page)), Key.F5, ModifierKeys.None));
        InputBindings.Add(new KeyBinding(new Command(() => { _searchBox?.Focus(); _searchBox?.SelectAll(); }), Key.F, ModifierKeys.Control));
        Closing += (_, _) => SaveSize();
        // a theme switch: the open page is made again, so the graphs, sparks and colours picked in code follow
        Action onTheme = () => { if (IsLoaded) Go(_page); };
        DeckUpdates.Theme.Changed += onTheme;
        Closed += (_, _) =>
        {
            DeckUpdates.Theme.Changed -= onTheme;
            _leavePage?.Invoke();
            _leavePage = null;
            _update = null;
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) SaveSize();
            else if (Sensors.Ready) OnReading(Sensors.Current);
        };
        Loaded += (_, _) => Go(Pages.Any(p => p.Page == s.Page) ? s.Page : "overview");
    }

    private void SaveSize() => Store.Update(x =>
    {
        x.Maximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal) { x.Width = Width; x.Height = Height; }
    });

    // ---------- the frame ----------

    private static readonly (string Page, string Glyph, string Label)[] Pages =
    [
        ("overview", G.Overview, "Overview"),
        ("sensors", G.Sensors, "Sensors"),
        ("graphs", G.Graphs, "Graphs"),
        ("alerts", G.Alerts, "Alerts"),
        ("battery", G.Battery, "Battery"),
        ("games", G.Games, "Games"),
        ("stress", G.Stress, "Stress test"),
        ("system", G.System, "System and health")
    ];

    private UIElement BuildNav()
    {
        var dock = new DockPanel { Background = Ui.R("Panel") };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 18, 12, 18) };
        head.Children.Add(new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Assets/icon-256.png")), Width = 30, Height = 30 });
        head.Children.Add(new TextBlock { Text = "SenseDeck", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(head, Dock.Top);
        dock.Children.Add(head);

        var bottom = new StackPanel { Margin = new Thickness(10, 0, 10, 14) };
        bottom.Children.Add(NavButton(G.Settings, "Settings", () => Go("settings"), "settings"));
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);

        _nav.Margin = new Thickness(10, 0, 10, 0);
        foreach (var (page, glyph, label) in Pages)
        {
            var button = NavButton(glyph, label, () => { _graphWindow = null; Go(page); }, page);
            // no battery page on a desktop
            if (page == "battery" && Sensors.Ready && !Sensors.Current.Hardware.Any(h => h.Group == Group.Battery)) button.Visibility = Visibility.Collapsed;
            _nav.Children.Add(button);
        }
        dock.Children.Add(_nav);
        return new Border { BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(0, 0, 1, 0), Child = dock };
    }

    private readonly List<Button> _navButtons = [];

    private Button NavButton(string glyph, string label, Action click, string page)
    {
        var b = new Button
        {
            Content = Ui.IconText(glyph, label, null, 14),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 3),
            Background = Brushes.Transparent,
            Tag = page
        };
        Ui.AutomationName(b, label);
        b.Click += (_, _) => click();
        _navButtons.Add(b);
        return b;
    }

    private UIElement BuildBody()
    {
        var dock = new DockPanel();
        var header = new DockPanel { Margin = new Thickness(26, 18, 22, 12) };
        DockPanel.SetDock(_actions, Dock.Right);
        header.Children.Add(_actions);
        _subtitle.Foreground = Ui.R("Muted");
        var titles = new StackPanel { Orientation = Orientation.Horizontal };
        titles.Children.Add(_title);
        titles.Children.Add(_subtitle);
        header.Children.Add(titles);
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);

        _banner.Margin = new Thickness(26, 0, 22, 12);
        DockPanel.SetDock(_banner, Dock.Top);
        dock.Children.Add(_banner);
        UpdateBanner();

        dock.Children.Add(_body);
        return dock;
    }

    /// <summary>Says what can't be read and why: not running as administrator, or the PawnIO driver missing.</summary>
    private void UpdateBanner()
    {
        string? text = null;
        Button? action = null;
        if (App.Limited)
        {
            text = "SenseDeck isn't running as administrator, so the CPU's temperatures, clocks and power and the RAM's temperatures can't be read.";
            if (!Paths.TestCopy) action = Ui.Button(G.Shield, "Restart as admin", () => App.Current.RestartAsAdmin(), "AccentButton");
        }
        else if (!Sensors.HasDriver)
            text = "The PawnIO driver isn't installed, so the CPU's temperatures, clocks and power and the RAM's temperatures can't be read. Its installer is at pawnio.eu.";
        if (text is null)
        {
            _banner.Visibility = Visibility.Collapsed;
            return;
        }
        var dock = new DockPanel();
        if (action is not null)
        {
            action.Margin = new Thickness(14, 0, 0, 0);
            DockPanel.SetDock(action, Dock.Right);
            dock.Children.Add(action);
        }
        var glyph = Ui.Glyph(G.Shield, 16, Ui.R("Warn"));
        glyph.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(glyph, Dock.Left);
        dock.Children.Add(glyph);
        dock.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        _banner.Child = Ui.CardBorder(dock, new Thickness(16, 11, 12, 11));
        _banner.Visibility = Visibility.Visible;
    }

    /// <summary>Opens a page (and on the Graphs page, adds a sensor to it).</summary>
    public void Go(string page, string? sensor = null)
    {
        if (page == "settings")
        {
            // (the settings are a window of their own, the same in every Deck app)
            ShowSettings();
            return;
        }
        if (page != "graphs" || sensor is not null) _graphWindow = null;
        _page = page;
        if (Store.Current.Page != page) Store.Update(x => x.Page = page);
        foreach (var b in _navButtons)
        {
            var on = (string)b.Tag == page;
            b.Background = on ? Ui.R("Card") : Brushes.Transparent;
            b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
        _leavePage?.Invoke();
        _leavePage = null;
        _searchBox = null;
        _actions.Children.Clear();
        _subtitle.Text = "";
        _update = null;
        UIElement content = page switch
        {
            "sensors" => SensorsPage(),
            "graphs" => GraphsPage(sensor),
            "alerts" => AlertsPage(),
            "system" => SystemPage(),
            "battery" => BatteryPage(),
            "games" => GamesPage(),
            "stress" => StressPage(),
            _ => OverviewPage()
        };
        _title.Text = page switch
        {
            _ => Pages.FirstOrDefault(p => p.Page == page).Label ?? "Overview"
        };
        _body.Content = content;
        if (Sensors.Ready) _update?.Invoke(Sensors.Current);
    }

    /// <summary>A new reading (from App, while the window shows).</summary>
    public void OnReading(Snapshot s) => _update?.Invoke(s);

    /// <summary>The overlay went on or off (tray, hotkey): the settings' switch follows.</summary>
    public void OverlayChanged() => DeckUpdates.SettingsKit.Refresh();

    public void LoggingChanged() => DeckUpdates.SettingsKit.Refresh();

    /// <summary>A page in a scroll viewer with the usual margins.</summary>
    private static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Padding = new Thickness(26, 0, 22, 20),
        Focusable = false
    };

    private void Action(Button b)
    {
        b.Margin = new Thickness(8, 0, 0, 0);
        _actions.Children.Add(b);
    }
}
