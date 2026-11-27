using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Rainy75.App.UI;

/// <summary>
/// Renders a crisp high-DPI PNG cheat-sheet card showing both Main Layer and Fn Layer keymaps.
/// </summary>
internal static class KeymapExporter
{
    public static void ExportPng(
        string filePath,
        string profileName,
        string version,
        bool isDark,
        Func<int, bool, (string Label, bool Modified)> describeKey)
    {
        const int width = 1720;
        const int height = 980;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var bg = isDark ? Color.FromRgb(0x0E, 0x11, 0x17) : Color.FromRgb(0xF5, 0xF8, 0xFD);
            var card = isDark ? Color.FromRgb(0x18, 0x1D, 0x27) : Colors.White;
            var border = isDark ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x22, 0x0F, 0x17, 0x2A);
            var textPrimary = isDark ? Color.FromRgb(0xF2, 0xF5, 0xFA) : Color.FromRgb(0x14, 0x18, 0x21);
            var textSecondary = isDark ? Color.FromRgb(0x94, 0xA0, 0xB4) : Color.FromRgb(0x52, 0x5E, 0x72);
            var accent = isDark ? Color.FromRgb(0x0A, 0x84, 0xFF) : Color.FromRgb(0x00, 0x71, 0xE3);
            var modBg = isDark ? Color.FromArgb(0x36, 0x0A, 0x84, 0xFF) : Color.FromArgb(0x20, 0x00, 0x71, 0xE3);
            var keyBg = isDark ? Color.FromRgb(0x23, 0x29, 0x36) : Color.FromRgb(0xFA, 0xFC, 0xFF);

            dc.DrawRectangle(new SolidColorBrush(bg), null, new Rect(0, 0, width, height));

            var typeface = new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI"),
                FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var regularFace = new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI"),
                FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

            // Header
            DrawText(dc, $"Rainy75 键位备忘卡 · {profileName}", 44, 28, 26, typeface, textPrimary);
            DrawText(dc, $"Rainy75 {version} · 导出时间 {DateTime.Now:yyyy-MM-dd HH:mm} · 蓝色高亮表示已自定义键位",
                44, 62, 13.5, regularFace, textSecondary);

            // Draw Main Layer & Fn Layer
            DrawLayer(dc, "主键层 (Main Layer)", isFn: false, 44, 102, width - 88, 405,
                card, border, keyBg, modBg, accent, textPrimary, textSecondary, typeface, regularFace, describeKey);

            DrawLayer(dc, "Fn 组合层 (Fn Layer)", isFn: true, 44, 532, width - 88, 405,
                card, border, keyBg, modBg, accent, textPrimary, textSecondary, typeface, regularFace, describeKey);
        }

        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(filePath);
        encoder.Save(fs);
    }

    private static void DrawLayer(
        DrawingContext dc, string title, bool isFn, double left, double top, double w, double h,
        Color card, Color border, Color keyBg, Color modBg, Color accent, Color textPrimary, Color textSecondary,
        Typeface boldFace, Typeface regularFace, Func<int, bool, (string Label, bool Modified)> describeKey)
    {
        dc.DrawRoundedRectangle(new SolidColorBrush(card), new Pen(new SolidColorBrush(border), 1.5),
            new Rect(left, top, w, h), 18, 18);
        DrawText(dc, title, left + 24, top + 16, 16, boldFace, textPrimary);

        var rows = LegacyKeyboardLayout.Rows;
        var unit = 96.0;
        var keyH = 50.0;
        var gap = 6.0;
        var startX = left + 24;
        var startY = top + 52;

        for (var r = 0; r < rows.Count; r++)
        {
            double x = startX;
            var y = startY + r * (keyH + gap);
            foreach (var key in rows[r])
            {
                var kw = key.Width * unit - gap;
                var (sub, modified) = describeKey(key.Slot, isFn);
                var rect = new Rect(x, y, kw, keyH);
                var fill = new SolidColorBrush(modified ? modBg : keyBg);
                var pen = new Pen(new SolidColorBrush(modified ? accent : border), modified ? 1.5 : 1.0);
                dc.DrawRoundedRectangle(fill, pen, rect, 8, 8);

                var mainText = CreateFormattedText(key.Label, 12.5, boldFace, textPrimary);
                dc.DrawText(mainText, new Point(x + (kw - mainText.Width) / 2, y + (string.IsNullOrEmpty(sub) ? 16 : 7)));

                if (!string.IsNullOrEmpty(sub))
                {
                    var subText = CreateFormattedText(sub, 10.5, regularFace, modified ? accent : textSecondary, kw - 8);
                    dc.DrawText(subText, new Point(x + (kw - subText.Width) / 2, y + 27));
                }
                x += key.Width * unit;
            }
        }
    }

    private static void DrawText(DrawingContext dc, string text, double x, double y, double size, Typeface face, Color color)
    {
        var ft = CreateFormattedText(text, size, face, color);
        dc.DrawText(ft, new Point(x, y));
    }

    private static FormattedText CreateFormattedText(string text, double size, Typeface face, Color color, double maxWidth = 1600)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            face, size, new SolidColorBrush(color), 1.0)
        {
            MaxTextWidth = Math.Max(12, maxWidth),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis
        };
        return ft;
    }
}
