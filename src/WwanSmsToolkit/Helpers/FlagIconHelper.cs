using System.Windows;
using System.Windows.Media;

namespace WwanSmsToolkit.Helpers;

/// <summary>
/// 生成高清矢量国旗图标（DrawingImage），避免 Windows 11 Segoe UI Emoji 将国旗渲染为 CN/US 字母的问题。
/// </summary>
public static class FlagIconHelper
{
    private static readonly Dictionary<string, ImageSource> Cache = new();

    public static ImageSource GetFlagForConstellation(string system)
    {
        string key = system ?? string.Empty;
        if (Cache.TryGetValue(key, out var cached)) return cached;

        ImageSource img = key switch
        {
            "北斗" => BuildChinaFlag(),
            "GPS" => BuildUsaFlag(),
            "Galileo" => BuildEuFlag(),
            "GLONASS" => BuildRussiaFlag(),
            "QZSS" => BuildJapanFlag(),
            "NavIC" => BuildIndiaFlag(),
            _ => BuildGenericSatelliteBadge()
        };
        img.Freeze();
        Cache[key] = img;
        return img;
    }

    private static DrawingImage Wrap(DrawingGroup g)
    {
        // 统一 24x16 (3:2) 比例并加 0.5px 细微边框
        g.Children.Add(new GeometryDrawing(null, new Pen(new SolidColorBrush(Color.FromArgb(70, 0, 0, 0)), 0.6),
            new RectangleGeometry(new Rect(0, 0, 24, 16), 2, 2)));
        g.ClipGeometry = new RectangleGeometry(new Rect(0, 0, 24, 16), 2, 2);
        return new DrawingImage(g);
    }

    private static DrawingImage BuildChinaFlag()
    {
        var g = new DrawingGroup();
        var red = new SolidColorBrush(Color.FromRgb(0xDE, 0x29, 0x10));
        var yellow = new SolidColorBrush(Color.FromRgb(0xFF, 0xDE, 0x00));
        g.Children.Add(new GeometryDrawing(red, null, new RectangleGeometry(new Rect(0, 0, 24, 16))));
        // 大五角星 + 4 颗小星
        g.Children.Add(new GeometryDrawing(yellow, null, CreateStar(5.0, 5.2, 2.4, 1.0)));
        g.Children.Add(new GeometryDrawing(yellow, null, new EllipseGeometry(new Point(9.2, 2.6), 0.75, 0.75)));
        g.Children.Add(new GeometryDrawing(yellow, null, new EllipseGeometry(new Point(10.6, 4.4), 0.75, 0.75)));
        g.Children.Add(new GeometryDrawing(yellow, null, new EllipseGeometry(new Point(10.6, 6.8), 0.75, 0.75)));
        g.Children.Add(new GeometryDrawing(yellow, null, new EllipseGeometry(new Point(9.2, 8.6), 0.75, 0.75)));
        return Wrap(g);
    }

    private static DrawingImage BuildUsaFlag()
    {
        var g = new DrawingGroup();
        var white = Brushes.White;
        var red = new SolidColorBrush(Color.FromRgb(0xB2, 0x22, 0x34));
        var blue = new SolidColorBrush(Color.FromRgb(0x3C, 0x3B, 0x6E));
        g.Children.Add(new GeometryDrawing(white, null, new RectangleGeometry(new Rect(0, 0, 24, 16))));
        for (int i = 0; i < 13; i += 2)
        {
            double y = i * (16.0 / 13.0);
            g.Children.Add(new GeometryDrawing(red, null, new RectangleGeometry(new Rect(0, y, 24, 16.0 / 13.0))));
        }
        g.Children.Add(new GeometryDrawing(blue, null, new RectangleGeometry(new Rect(0, 0, 10.5, 8.6))));
        // 简化星阵点
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 4; c++)
            {
                g.Children.Add(new GeometryDrawing(white, null,
                    new EllipseGeometry(new Point(1.6 + c * 2.4, 1.8 + r * 2.5), 0.55, 0.55)));
            }
        }
        return Wrap(g);
    }

    private static DrawingImage BuildEuFlag()
    {
        var g = new DrawingGroup();
        var blue = new SolidColorBrush(Color.FromRgb(0x00, 0x33, 0x99));
        var gold = new SolidColorBrush(Color.FromRgb(0xFF, 0xCC, 0x00));
        g.Children.Add(new GeometryDrawing(blue, null, new RectangleGeometry(new Rect(0, 0, 24, 16))));
        for (int i = 0; i < 12; i++)
        {
            double ang = i * Math.PI * 2.0 / 12.0;
            double x = 12.0 + 4.8 * Math.Cos(ang);
            double y = 8.0 + 4.8 * Math.Sin(ang);
            g.Children.Add(new GeometryDrawing(gold, null, new EllipseGeometry(new Point(x, y), 0.72, 0.72)));
        }
        return Wrap(g);
    }

    private static DrawingImage BuildRussiaFlag()
    {
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, 24, 5.4))));
        g.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0x00, 0x39, 0xA6)), null, new RectangleGeometry(new Rect(0, 5.3, 24, 5.4))));
        g.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0xD5, 0x2B, 0x1E)), null, new RectangleGeometry(new Rect(0, 10.6, 24, 5.4))));
        return Wrap(g);
    }

    private static DrawingImage BuildJapanFlag()
    {
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, 24, 16))));
        g.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0xBC, 0x00, 0x2D)), null,
            new EllipseGeometry(new Point(12, 8), 4.6, 4.6)));
        return Wrap(g);
    }

    private static DrawingImage BuildIndiaFlag()
    {
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0xFF, 0x99, 0x33)), null, new RectangleGeometry(new Rect(0, 0, 24, 5.4))));
        g.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 5.3, 24, 5.4))));
        g.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0x13, 0x88, 0x08)), null, new RectangleGeometry(new Rect(0, 10.6, 24, 5.4))));
        g.Children.Add(new GeometryDrawing(null, new Pen(new SolidColorBrush(Color.FromRgb(0x00, 0x00, 0x80)), 0.9),
            new EllipseGeometry(new Point(12, 8), 2.1, 2.1)));
        return Wrap(g);
    }

    private static DrawingImage BuildGenericSatelliteBadge()
    {
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0x00, 0x78, 0xD4)), null, new RectangleGeometry(new Rect(0, 0, 24, 16))));
        g.Children.Add(new GeometryDrawing(Brushes.White, null, new EllipseGeometry(new Point(12, 8), 3.2, 3.2)));
        return Wrap(g);
    }

    private static StreamGeometry CreateStar(double cx, double cy, double outerR, double innerR)
    {
        var geo = new StreamGeometry();
        using var ctx = geo.Open();
        for (int i = 0; i < 10; i++)
        {
            double r = (i % 2 == 0) ? outerR : innerR;
            double a = -Math.PI / 2.0 + i * Math.PI / 5.0;
            var pt = new Point(cx + r * Math.Cos(a), cy + r * Math.Sin(a));
            if (i == 0) ctx.BeginFigure(pt, true, true);
            else ctx.LineTo(pt, true, false);
        }
        geo.Freeze();
        return geo;
    }
}
