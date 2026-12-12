using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using LibreHardwareMonitor.Hardware;
using SenseDeck.Services;

namespace SenseDeck;

/// <summary>The tray icon with a live value: the number filling a rounded square, slate when fine, orange when warm, red when hot.</summary>
internal static class TrayIcon
{
    /// <summary>The value as the icon shows it: whole numbers, no unit ("59", "100").</summary>
    public static string Short(SensorType t, float v, bool fahrenheit)
    {
        var shown = Units.Shown(t, v, fahrenheit);
        return t switch
        {
            SensorType.Clock => (shown / 1000).ToString("0.0", CultureInfo.CurrentCulture),
            SensorType.Power => Math.Round(shown).ToString("0", CultureInfo.CurrentCulture),
            _ => Math.Clamp(Math.Round(shown), -99, 999).ToString("0", CultureInfo.CurrentCulture)
        };
    }

    /// <summary>The icon and its handle (free the handle with DestroyIcon once the icon is replaced).</summary>
    public static (Icon Icon, IntPtr Handle) Render(string text, int level, int size)
    {
        size = Math.Max(16, size);
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            var back = level switch
            {
                2 => Color.FromArgb(0xE5, 0x48, 0x4D),
                1 => Color.FromArgb(0xF5, 0xA5, 0x24),
                _ => Color.FromArgb(0x3A, 0x3F, 0x55)
            };
            var fore = level == 1 ? Color.FromArgb(0x15, 0x16, 0x1C) : Color.White;
            var r = size / 4f;
            using (var path = Rounded(new RectangleF(0, 0, size, size), r))
            using (var brush = new SolidBrush(back))
                g.FillPath(brush, path);

            // the number as large as fits, centered
            using var family = new FontFamily("Segoe UI");
            using var textPath = new GraphicsPath();
            textPath.AddString(text, family, (int)FontStyle.Bold, size, PointF.Empty, StringFormat.GenericTypographic);
            var bounds = textPath.GetBounds();
            var room = size * (text.Length >= 3 ? 0.94f : 0.86f);
            var scale = Math.Min(room / bounds.Width, size * 0.72f / bounds.Height);
            using var m = new Matrix();
            m.Translate(size / 2f, size / 2f);
            m.Scale(scale, scale);
            m.Translate(-(bounds.X + bounds.Width / 2), -(bounds.Y + bounds.Height / 2));
            textPath.Transform(m);
            using var fill = new SolidBrush(fore);
            g.FillPath(fill, textPath);
        }
        var handle = bmp.GetHicon();
        return (Icon.FromHandle(handle), handle);
    }

    private static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
