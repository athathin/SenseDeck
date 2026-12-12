using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SenseDeck;

/// <summary>Icon glyphs (Segoe Fluent Icons) used across SenseDeck.</summary>
internal static class G
{
    public const string Delete = "\uE74D", Refresh = "\uE72C", Search = "\uE721", Settings = "\uE713", Reset = "\uE81C",
        Folder = "\uE8B7", Shield = "\uE83D", Info = "\uE946", Check = "\uE73E", Close = "\uE711", Copy = "\uE8C8",
        Export = "\uEDE1", Save = "\uE74E", Add = "\uE710", Edit = "\uE70F", Rename = "\uE8AC", Hide = "\uE7B3",
        Overview = "\uEC4A", Sensors = "\uE9D9", Graphs = "\uE9D2", Alerts = "\uE7BA", System = "\uE7F8", Overlay = "\uE7C4",
        Cpu = "\uE950", Gpu = "\uE964", Memory = "\uEEA1", Drive = "\uEDA2", Battery = "\uE83F", Games = "\uE7FC", Stress = "\uEC48", Speed = "\uEC4A", Week = "\uE787", Network = "\uE701",
        Board = "\uE964", Temperature = "\uE9CA", Power = "\uE945", Tray = "\uE8A7", Log = "\uF0E3";

    /// <summary>The icon of a kind of hardware.</summary>
    public static string Of(Services.Group g) => g switch
    {
        Services.Group.Cpu => Cpu,
        Services.Group.Gpu => Gpu,
        Services.Group.Memory => Memory,
        Services.Group.Drive => Drive,
        Services.Group.Battery => Battery,
        Services.Group.Network => Network,
        _ => Board
    };
}

/// <summary>Shared look pieces: theme brushes and styles, cards, headings, quiet text, icons, small buttons.</summary>
internal static class Ui
{
    public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    public static Brush R(string key) => (Brush)Application.Current.Resources[key];

    public static Style S(string key) => (Style)Application.Current.Resources[key];

    public static void AutomationName(DependencyObject element, string name) => System.Windows.Automation.AutomationProperties.SetName(element, name);

    /// <summary>The rounded panel-colored box of cards and dialogs.</summary>
    public static Border CardBorder(UIElement child, Thickness padding) => new()
    {
        Background = R("Panel"),
        BorderBrush = R("Line"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12),
        Padding = padding,
        Child = child
    };

    public static TextBlock Heading(string text, double size = 16) =>
        new() { Text = text, FontSize = size, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };

    public static TextBlock Muted(string text, double size = 13, Thickness? margin = null) =>
        new() { Text = text, FontSize = size, Foreground = R("Muted"), TextWrapping = TextWrapping.Wrap, Margin = margin ?? new Thickness(0) };

    /// <summary>A small label over a field ("Name", "Password").</summary>
    public static TextBlock Label(string text, double top = 14) =>
        new() { Text = text, FontSize = 12.5, Foreground = R("Muted"), Margin = new Thickness(0, top, 0, 6) };

    public static TextBlock Glyph(string glyph, double size, Brush? brush = null) =>
        new() { Text = glyph, FontFamily = Icons, FontSize = size, Foreground = brush ?? R("Muted"), VerticalAlignment = VerticalAlignment.Center };

    public static StackPanel IconText(string glyph, string text, Brush? brush = null, double size = 13.5)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Glyph(glyph, size, brush ?? R("Text")));
        row.Children.Add(new TextBlock { Text = text, FontSize = size, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = brush ?? R("Text") });
        return row;
    }

    /// <summary>A button with an icon and words.</summary>
    public static Button Button(string glyph, string text, Action click, string? style = null, string? tip = null)
    {
        var b = new Button { Content = IconText(glyph, text, style is "AccentButton" or "DangerFillButton" ? Brushes.White : null, 13), Padding = new Thickness(12, 7, 13, 7), ToolTip = tip };
        if (style is not null) b.Style = S(style);
        AutomationName(b, text);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A square quiet button with one icon.</summary>
    public static Button IconButton(string glyph, string name, Action click, double size = 15, string? tip = null)
    {
        var b = new Button
        {
            Content = Glyph(glyph, size, R("Text")),
            Width = 34,
            Height = 32,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            ToolTip = tip ?? name
        };
        AutomationName(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    public static CheckBox Switch(string label, bool on, Action<bool> changed)
    {
        var box = new CheckBox { Content = label, IsChecked = on, Style = S("Switch") };
        AutomationName(box, label);
        box.Checked += (_, _) => changed(true);
        box.Unchecked += (_, _) => changed(false);
        return box;
    }

    /// <summary>A row of choices where one is picked (drawn as joined buttons).</summary>
    public static WrapPanel Choices(string group, IReadOnlyList<string> labels, int selected, Action<int> picked, string? name = null)
    {
        var row = new WrapPanel();
        for (var i = 0; i < labels.Count; i++)
        {
            var index = i;
            var r = new RadioButton { Content = labels[i], GroupName = group + "-" + Guid.NewGuid().ToString("N")[..6], IsChecked = i == selected, Margin = new Thickness(0, 0, 6, 6) };
            AutomationName(r, (name is null ? "" : name + ": ") + labels[i]);
            r.Checked += (_, _) => picked(index);
            row.Children.Add(r);
        }
        // one group for the row (the name above is unique per row)
        var g = ((RadioButton)row.Children[0]).GroupName;
        foreach (RadioButton r in row.Children) r.GroupName = g;
        return row;
    }

    /// <summary>A settings card: a title, what it's about, then its controls.</summary>
    public static Border Card(string title, string text, UIElement child)
    {
        var panel = new StackPanel();
        panel.Children.Add(Heading(title, 15));
        if (text.Length > 0) panel.Children.Add(Muted(text, margin: new Thickness(0, 5, 0, 12)));
        else panel.Children.Add(new Border { Height = 10 });
        panel.Children.Add(child);
        var card = CardBorder(panel, new Thickness(20, 16, 20, 18));
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }

    /// <summary>A menu item (with a tick on the right when it's the current choice).</summary>
    public static MenuItem Item(string label, Action click, string? glyph = null, string? keys = null, bool enabled = true)
    {
        var header = new DockPanel { MinWidth = 200 };
        if (keys is not null)
        {
            var k = new TextBlock { Text = keys, Foreground = R("Muted"), Margin = new Thickness(24, 0, 0, 0), FontSize = 12 };
            DockPanel.SetDock(k, Dock.Right);
            header.Children.Add(k);
        }
        var icon = Glyph(glyph ?? "", 14);
        icon.Width = 16;
        icon.Margin = new Thickness(0, 0, 10, 0);
        header.Children.Add(icon);
        header.Children.Add(new TextBlock { Text = label });
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        AutomationName(item, label);
        item.Click += (_, _) => click();
        return item;
    }

    /// <summary>Every text box gets a dark Cut / Copy / Paste / Select all menu.</summary>
    public static void DarkTextMenus() =>
        EventManager.RegisterClassHandler(typeof(TextBox), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is not TextBox { ContextMenu: null } box) return;
            var menu = new ContextMenu();
            foreach (var command in new[] { ApplicationCommands.Cut, ApplicationCommands.Copy, ApplicationCommands.Paste })
                menu.Items.Add(new MenuItem { Command = command, CommandTarget = box });
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Command = ApplicationCommands.SelectAll, Header = "Select all", CommandTarget = box });
            box.ContextMenu = menu;
        }));

    /// <summary>A text box with a grey hint while it's empty.</summary>
    public static Grid HintBox(TextBox box, string hint, double hintLeft = 9)
    {
        var grid = new Grid();
        var text = new TextBlock { Text = hint, Foreground = R("Muted"), FontSize = box.FontSize, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(hintLeft + 2, 0, 0, 0) };
        grid.Children.Add(box);
        grid.Children.Add(text);
        void Update() => text.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) => Update();
        Update();
        AutomationName(box, hint);
        return grid;
    }
}

/// <summary>A command that runs an action (for keyboard shortcuts).</summary>
internal sealed class Command(Action run) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => run();
}
