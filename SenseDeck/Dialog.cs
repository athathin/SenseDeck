using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace SenseDeck;

/// <summary>
/// SenseDeck's own message box: a dark rounded card, a title, the message, optionally a field, and the buttons on the right.
/// Enter = the main button, Esc = Cancel. Without an owner (a right-click job) it's centered on the screen, in the taskbar.
/// </summary>
internal sealed class Dialog : Window
{
    private int _picked = -1;

    private Dialog(Window? owner, string title, string message, IReadOnlyList<string> buttons, string? cancel, string mainStyle, UIElement? field = null, double width = 400)
    {
        SizeToContent = SizeToContent.WidthAndHeight;
        var panel = new StackPanel { Width = width };
        panel.Children.Add(Ui.Heading(title));
        if (message.Length > 0) panel.Children.Add(Ui.Muted(message, margin: new Thickness(0, 8, 0, field is null ? 0 : 12)));
        if (field is not null) panel.Children.Add(field);

        var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        Button? cancelButton = null;
        if (cancel is not null)
        {
            cancelButton = new Button { Content = cancel, IsCancel = true, MinWidth = 84, Margin = new Thickness(8, 0, 0, 0) };
            row.Children.Add(cancelButton);
        }
        Button? main = null;
        for (var i = 0; i < buttons.Count; i++)
        {
            var index = i;
            var last = i == buttons.Count - 1;
            var b = new Button { Content = buttons[i], MinWidth = 84, Margin = new Thickness(8, 0, 0, 0), IsDefault = last };
            if (last) { b.Style = Ui.S(mainStyle); main = b; }
            b.Click += (_, _) => { _picked = index; DialogResult = true; };
            row.Children.Add(b);
        }
        if (cancelButton is null && main is not null) main.IsCancel = true;
        panel.Children.Add(row);

        Card(this, owner, title, panel);
        Loaded += (_, _) => (field is not null ? FirstInput(field) ?? field : cancelButton ?? (UIElement?)main)?.Focus();
    }

    private static UIElement? FirstInput(UIElement field) => field switch
    {
        TextBox or PasswordBox => field,
        Panel p => p.Children.OfType<UIElement>().Select(FirstInput).FirstOrDefault(x => x is not null),
        Decorator d when d.Child is not null => FirstInput(d.Child),
        _ => null
    };

    /// <summary>Makes <paramref name="w"/> a dark rounded card (over its owner, or alone on the screen), holding <paramref name="child"/>.</summary>
    public static void Card(Window w, Window? owner, string title, UIElement child)
    {
        if (owner is { IsVisible: true }) { w.Owner = owner; w.WindowStartupLocation = WindowStartupLocation.CenterOwner; w.ShowInTaskbar = false; }
        else
        {
            w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            w.ShowInTaskbar = true;
            w.Topmost = true;
            w.Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/icon.ico"));
        }
        w.Title = title;
        w.SizeToContent = SizeToContent.WidthAndHeight;
        w.WindowStyle = WindowStyle.None;
        w.AllowsTransparency = true;
        w.Background = Brushes.Transparent;
        w.ResizeMode = ResizeMode.NoResize;
        w.FontFamily = new FontFamily("Segoe UI");
        w.Foreground = Ui.R("Text");
        w.UseLayoutRounding = true;
        var card = Ui.CardBorder(child, new Thickness(22, 20, 22, 18));
        card.Margin = new Thickness(16);
        card.Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.5, Color = Colors.Black };
        w.Content = card;
        w.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is not (Button or TextBox or PasswordBox)) try { w.DragMove(); } catch (InvalidOperationException) { }
        };
        // centered over a small or low window, a tall card can go past the screen's edge: keep it inside the work area
        w.ContentRendered += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            if (w.Top + w.ActualHeight > area.Bottom) w.Top = area.Bottom - w.ActualHeight;
            if (w.Top < area.Top) w.Top = area.Top;
            if (w.Left + w.ActualWidth > area.Right) w.Left = area.Right - w.ActualWidth;
            if (w.Left < area.Left) w.Left = area.Left;
        };
    }

    /// <summary>Tells something, with one OK button.</summary>
    public static void Tell(Window? owner, string title, string message, UIElement? extra = null, double? width = null) =>
        new Dialog(owner, title, message, ["OK"], null, "AccentButton", extra, width ?? (extra is null ? 400 : 480)).ShowDialog();

    /// <summary>Asks before something that can't be undone; true when the user picked <paramref name="yes"/> (a red button).</summary>
    public static bool Confirm(Window? owner, string title, string message, string yes) =>
        new Dialog(owner, title, message, [yes], "Cancel", "DangerFillButton").ShowDialog() == true;

    /// <summary>Asks to pick one of the buttons (the last one is the main one); -1 = Cancel.</summary>
    public static int Choose(Window? owner, string title, string message, params string[] buttons)
    {
        var d = new Dialog(owner, title, message, buttons, "Cancel", "AccentButton", width: 440);
        return d.ShowDialog() == true ? d._picked : -1;
    }

    /// <summary>Asks for a line of text; null when cancelled (or empty, unless <paramref name="allowEmpty"/>).</summary>
    public static string? Ask(Window? owner, string title, string message, string initial, string yes, bool allowEmpty = false)
    {
        var box = new TextBox { Text = initial };
        Ui.AutomationName(box, title);
        box.GotKeyboardFocus += (_, _) => box.SelectAll();
        if (new Dialog(owner, title, message, [yes], "Cancel", "AccentButton", box).ShowDialog() != true) return null;
        var answer = box.Text.Trim();
        return answer.Length > 0 || allowEmpty ? answer : null;
    }

    /// <summary>Tells something and offers one thing to do next; true when the user picked <paramref name="action"/>.</summary>
    public static bool Offer(Window? owner, string title, string message, string action, string close = "Close", UIElement? extra = null) =>
        new Dialog(owner, title, message, [action], close, "AccentButton", extra, extra is null ? 440 : 500).ShowDialog() == true;
}
