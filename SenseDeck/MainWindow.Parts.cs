using System.Windows;
using System.Windows.Controls;

namespace SenseDeck;

/// <summary>Building blocks the pages share: cards, section titles, label / value grids.</summary>
internal sealed partial class MainWindow
{
    /// <summary>A card with a title over its content.</summary>
    private static Border Card(string title, UIElement child)
    {
        var panel = new StackPanel();
        panel.Children.Add(Ui.Heading(title, 15));
        if (child is FrameworkElement fe) fe.Margin = new Thickness(fe.Margin.Left, 10 + fe.Margin.Top, fe.Margin.Right, fe.Margin.Bottom);
        panel.Children.Add(child);
        return Card(panel);
    }

    /// <summary>A card around some content, with the space under it the pages use.</summary>
    private static Border Card(UIElement child)
    {
        var card = Ui.CardBorder(child, new Thickness(18, 14, 18, 16));
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }

    /// <summary>A one-line note in a card (the top of a page).</summary>
    private static Border Banner(string text)
    {
        var b = Ui.CardBorder(new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap }, new Thickness(16, 11, 12, 11));
        b.Margin = new Thickness(0, 0, 0, 12);
        return b;
    }

    /// <summary>A small grey title over a group of cards.</summary>
    private static TextBlock Section(string text) =>
        new() { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Ui.R("Muted"), Margin = new Thickness(2, 6, 0, 10) };

    /// <summary>A two-column grid (label, value) for <see cref="FillGrid"/>.</summary>
    private static Grid LineGrid(double labelWidth = double.NaN)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = double.IsNaN(labelWidth) ? GridLength.Auto : new GridLength(labelWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        return grid;
    }

    /// <summary>Fills label / value rows; the rows are made again only when their number changes, else just their text.</summary>
    private static void FillGrid(Grid grid, IReadOnlyList<(string Label, string Value)> lines, double size = 13, bool wrap = true)
    {
        if (grid.RowDefinitions.Count != lines.Count)
        {
            grid.Children.Clear();
            grid.RowDefinitions.Clear();
            var small = size < 13;   // the Overview tiles: a little tighter
            for (var i = 0; i < lines.Count; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition());
                var label = new TextBlock { FontSize = size, Foreground = Ui.R("Muted"), Margin = new Thickness(0, small ? 1 : 2, small ? 12 : 16, 2) };
                var value = new TextBlock { FontSize = size, Margin = new Thickness(0, small ? 1 : 2, 0, 2) };
                if (wrap) value.TextWrapping = TextWrapping.Wrap;
                else value.TextTrimming = TextTrimming.CharacterEllipsis;
                Grid.SetRow(label, i);
                Grid.SetRow(value, i);
                Grid.SetColumn(value, 1);
                grid.Children.Add(label);
                grid.Children.Add(value);
            }
        }
        for (var i = 0; i < lines.Count; i++)
        {
            ((TextBlock)grid.Children[i * 2]).Text = lines[i].Label;
            ((TextBlock)grid.Children[i * 2 + 1]).Text = lines[i].Value;
        }
    }
}
