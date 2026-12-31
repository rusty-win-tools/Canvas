using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.UI;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private readonly Image checker = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly Image liveFrame = new()
    {
        Stretch = Stretch.Fill, IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
    };
    private readonly TextBlock cropInfo = new() { Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer liveDelay = new() { Interval = TimeSpan.FromMilliseconds(75) };
    private Rect cropPixels;
    private Point? previewPoint;
    private int liveVersion;
    private bool renderingMark;

    private void UpdateChecker()
    {
        int w = Math.Clamp((int)Math.Ceiling(sheet.Width), 1, 2048);
        int h = Math.Clamp((int)Math.Ceiling(sheet.Height), 1, 2048);
        if (checker.Source is WriteableBitmap old && old.PixelWidth == w && old.PixelHeight == h) return;
        var bitmap = new WriteableBitmap(w, h);
        var rows = new[] { new byte[w * 4], new byte[w * 4] };
        for (int i = 0; i < 2; i++)
        {
            var row = rows[i];
            for (int x = 0; x < w; x++)
            {
                byte value = (x / 10 + i) % 2 == 0 ? (byte)230 : (byte)204;
                int offset = x * 4;
                row[offset] = row[offset + 1] = row[offset + 2] = value;
                row[offset + 3] = 255;
            }
        }
        using (var pixels = bitmap.PixelBuffer.AsStream())
            for (int y = 0; y < h; y++) pixels.Write(rows[y / 10 % 2]);
        bitmap.Invalidate();
        checker.Source = bitmap;
    }

    private float[] PixelPoint(Point p) =>
        [(float)Math.Clamp(p.X / sheet.Width * width, 0, width), (float)Math.Clamp(p.Y / sheet.Height * height, 0, height)];

    private object ComposeMark(Point end)
    {
        var c = palette.Color;
        return new
        {
            tool = tool.ToString().ToLowerInvariant(),
            points = points.Append(end).Select(PixelPoint).ToArray(),
            color = new int[] { c.R, c.G, c.B },
            size = (int)(tool == DrawTool.Text ? font.Value : stroke.Value),
            text = annotation.Text
        };
    }

    private void HideLive()
    {
        liveDelay.Stop();
        liveVersion++;
        previewPoint = null;
        if (liveFrame.Source == null) return;
        liveFrame.Source = null;
        gestures.Opacity = detailTile.Opacity = 1;
        artwork.Opacity = detailTile.Source == null ? 1 : 0;
    }

    private void PreviewAt(Point end)
    {
        HideLive();
        bool flat = points[0].X == end.X || points[0].Y == end.Y;
        if ((tool is DrawTool.Box or DrawTool.Cover && flat) || (tool == DrawTool.Arrow && points[0] == end)) return;
        previewPoint = end;
        liveDelay.Start();
    }

    // Immediate pointer guides remain responsive; after a short pause use the exact Rust commit rasterizer.
    private async void PreviewGesture(object? sender, object args)
    {
        liveDelay.Stop();
        if (renderingMark || previewPoint is not Point end || pointer == null || hostClosing) return;
        previewPoint = null;
        int version = liveVersion;
        renderingMark = true;
        try
        {
            await GuardAsync(async () =>
            {
                var area = VisiblePixels();
                var result = await CallAsync(new { op = "preview_mark", mark = ComposeMark(end), viewport = area });
                if (version != liveVersion || pointer == null || hostClosing) return;
                var rendered = await BitmapAsync(result);
                if (version != liveVersion || pointer == null || hostClosing) return;
                PositionTile(liveFrame, area);
                liveFrame.Source = rendered;
                gestures.Opacity = artwork.Opacity = detailTile.Opacity = 0;
            });
        }
        finally
        {
            renderingMark = false;
            if (previewPoint.HasValue && pointer != null && !hostClosing) liveDelay.Start();
        }
    }

    private Rect CropPixels(Point start, Point end)
    {
        float[] a = PixelPoint(start), b = PixelPoint(end);
        if (a[0] == b[0] || a[1] == b[1]) return default;
        double left = Math.Floor(Math.Min(a[0], b[0])), top = Math.Floor(Math.Min(a[1], b[1]));
        return new Rect(left, top, Math.Ceiling(Math.Max(a[0], b[0])) - left, Math.Ceiling(Math.Max(a[1], b[1])) - top);
    }

    private void DrawCrop(Rect pixels)
    {
        gestures.Children.Clear();
        cropInfo.Visibility = ShowIf(pixels.Width > 0 && pixels.Height > 0);
        if (cropInfo.Visibility != Visibility.Visible) return;
        cropInfo.Text = $"{pixels.Width:0} × {pixels.Height:0} px";
        double x = pixels.Left * sheet.Width / width, y = pixels.Top * sheet.Height / height;
        double w = pixels.Width * sheet.Width / width, h = pixels.Height * sheet.Height / height;
        var shade = new SolidColorBrush(Color.FromArgb(148, 0, 0, 0));
        void Add(double left, double top, double width, double height, Color? stroke = null, double thickness = 0)
        {
            if (width <= 0 || height <= 0) return;
            var block = new Rectangle
            {
                Width = width, Height = height, IsHitTestVisible = false,
                Stroke = stroke.HasValue ? new SolidColorBrush(stroke.Value) : null,
                Fill = stroke.HasValue ? null : shade, StrokeThickness = thickness
            };
            Canvas.SetLeft(block, left);
            Canvas.SetTop(block, top);
            gestures.Children.Add(block);
        }
        Add(0, 0, sheet.Width, y);
        Add(0, y + h, sheet.Width, sheet.Height - y - h);
        Add(0, y, x, h);
        Add(x + w, y, sheet.Width - x - w, h);
        Add(x, y, w, h, Colors.Black, 3);
        Add(x, y, w, h, Colors.White, 1.5);
    }
}
