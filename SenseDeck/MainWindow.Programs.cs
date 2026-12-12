using System.Windows;
using System.Windows.Controls;
using SenseDeck.Services;

namespace SenseDeck;

internal sealed partial class MainWindow
{
    private const int ProgramRows = 5;

    /// <summary>"Using it right now": the busiest programs by CPU, memory and graphics card (the Overview page).</summary>
    private (UIElement Card, Action Update) ProgramsCard()
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        var columns = new (string Glyph, string Title, Func<ProgramUse, double> Key, Func<ProgramUse, string> Text)[]
        {
            (G.Cpu, "Processor", p => p.Cpu, p => $"{p.Cpu:0.0} %"),
            (G.Memory, "Memory", p => p.Memory, p => Units.Bytes(p.Memory)),
            (G.Gpu, "Graphics", p => p.Gpu, p => $"{p.Gpu:0} %")
        };
        var cells = new (TextBlock Name, TextBlock Value)[columns.Length, ProgramRows];
        for (var c = 0; c < columns.Length; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var column = new StackPanel { Margin = new Thickness(c == 0 ? 0 : 14, 0, c == columns.Length - 1 ? 0 : 14, 0) };
            var head = Ui.IconText(columns[c].Glyph, columns[c].Title, Ui.R("Accent"), 13);
            head.Margin = new Thickness(0, 0, 0, 8);
            column.Children.Add(head);
            for (var r = 0; r < ProgramRows; r++)
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var value = new TextBlock { FontSize = 12.5, Foreground = Ui.R("Muted"), Margin = new Thickness(10, 0, 0, 0) };
                DockPanel.SetDock(value, Dock.Right);
                row.Children.Add(value);
                var name = new TextBlock { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };
                row.Children.Add(name);
                column.Children.Add(row);
                cells[c, r] = (name, value);
            }
            Grid.SetColumn(column, c);
            grid.Children.Add(column);
        }
        var panel = new StackPanel();
        var title = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var note = Ui.Muted("", 12);
        note.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(note, Dock.Right);
        title.Children.Add(note);
        title.Children.Add(Ui.Heading("Using it right now", 15));
        panel.Children.Add(title);
        panel.Children.Add(grid);
        var card = Ui.CardBorder(panel, new Thickness(18, 14, 18, 14));
        card.Margin = new Thickness(0, 0, 6, 12);
        card.MaxWidth = 1396;
        card.HorizontalAlignment = HorizontalAlignment.Stretch;
        var shown = DateTime.MinValue;

        void Update()
        {
            if (Programs.Time == shown) return;
            shown = Programs.Time;
            var list = Programs.Current;
            note.Text = list.Count == 0 ? "reading…" : $"{list.Count} programs running";
            for (var c = 0; c < columns.Length; c++)
            {
                var top = list.OrderByDescending(columns[c].Key).Take(ProgramRows).ToList();
                for (var r = 0; r < ProgramRows; r++)
                {
                    var (name, value) = cells[c, r];
                    if (r < top.Count && columns[c].Key(top[r]) > (c == 0 ? 0.05 : c == 2 ? 0.5 : 0))
                    {
                        var p = top[r];
                        name.Text = p.Name;
                        name.ToolTip = p.Exe + (p.Processes > 1 ? $" ({p.Processes} processes)" : "") + (p.Path is null ? "" : "\n" + p.Path);
                        value.Text = columns[c].Text(p);
                    }
                    else
                    {
                        name.Text = r == 0 ? "Nothing busy" : "";
                        name.ToolTip = null;
                        value.Text = "";
                    }
                }
            }
        }
        Update();
        return (card, Update);
    }
}
