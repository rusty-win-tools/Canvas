using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private sealed record Pan(uint Id, Point From, double X, double Y);
    private Pan? panning;
    private int detailVersion;
    private readonly Image detailTile = new()
    {
        Stretch = Stretch.Fill, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top
    };

    private static bool Down(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    private Grid Swatches()
    {
        var swatches = new List<(FrameworkElement, double)>();
        foreach (var (name, color) in new[] { ("Red", Color.FromArgb(255, 244, 56, 78)), ("Amber", Color.FromArgb(255, 255, 182, 30)),
            ("Green", Color.FromArgb(255, 11, 179, 127)), ("Blue", Color.FromArgb(255, 45, 114, 244)),
            ("Black", Color.FromArgb(255, 18, 24, 38)), ("White", Colors.White) })
        {
            var dot = new Border { Width = 17, Height = 17, CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(color) };
            var button = new Button { Content = dot, Padding = new Thickness(3), HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(button, name + " ink");
            ToolTipService.SetToolTip(button, $"{name} · #{color.R:X2}{color.G:X2}{color.B:X2}");
            button.Click += (_, _) => palette.Color = color;
            swatches.Add((button, 1));
        }
        return RustyUi.Cells(swatches.ToArray());
    }

    private void ConnectInput()
    {
        PageSurface.AllowDrop = true;
        PageSurface.DragOver += (_, e) =>
        {
            e.AcceptedOperation = !busy && pointer == null && panning == null && coverDrag == null && e.DataView.Contains(StandardDataFormats.StorageItems)
                ? DataPackageOperation.Copy : DataPackageOperation.None;
            e.DragUIOverride.Caption = InStudio ? "Add product screenshots" : "Open one image or add a set of product shots";
            e.Handled = true;
        };
        PageSurface.Drop += async (_, e) =>
        {
            e.Handled = true;
            if (busy || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var deferral = e.GetDeferral();
            try
            {
                await GuardAsync(async () =>
                {
                    var items = await e.DataView.GetStorageItemsAsync();
                    if (items.Any(item => item is not StorageFile)) throw new InvalidOperationException("Drop image files, not folders.");
                    await RunAsync(() => ImportImagesAsync(items.Select(item => item.Path).ToArray()));
                });
            }
            finally { deferral.Complete(); }
        };
        Root.PreviewKeyDown += Shortcuts;
        var menu = new MenuFlyout();
        void Add(string label, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = label };
            item.Click += async (_, _) => await GuardAsync(() => RunAsync(action));
            menu.Items.Add(item);
        }
        Add("Fit image", () => ChangeEditorZoom(0));
        Add("Actual pixels", () => ChangeEditorZoom(-1));
        Add("Resize…", FocusResize);
        Add("Rotate left", () => EditAsync(new { op = "rotate", right = false }));
        Add("Rotate right", () => EditAsync(new { op = "rotate", right = true }));
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Copy bitmap", CopyAsync);
        Add("Save copy…", SaveCopyAsync);
        gestures.ContextFlyout = menu;
    }

    private async Task ImportImagesAsync(string[] paths)
    {
        if (paths.Length is < 1 or > 100 || paths.Any(p => !LocalImagePath(p)))
            throw new InvalidOperationException("Choose up to 100 image files on local drives.");
        if (paths.Length == 1 && !InStudio) { await ReplaceAsync("open", paths[0]); return; }
        await InitStudioAsync();
        await StudioAsync(new { op = "studio", cmd = "add", paths });
        if (!InStudio)
        {
            GoTo(ProductPage);
            pendingStudio = false;
        }
    }

    private static bool LocalImagePath(string path) => path.Length >= 3 && char.IsAsciiLetter(path[0]) &&
        path[1] == ':' && path[2] == '\\' && !path.AsSpan(2).Contains(':') &&
        new DriveInfo(path[..3]).DriveType != DriveType.Network;

    private Task FocusResize()
    {
        targetWidth.StartBringIntoView();
        targetWidth.Focus(FocusState.Programmatic);
        return Task.CompletedTask;
    }

    private Task ChangeEditorZoom(float factor)
    {
        ChangeZoom(viewport, sheet, width, factor);
        return Task.CompletedTask;
    }

    private async void Shortcuts(object sender, KeyRoutedEventArgs e)
    {
        if (hostDialog || hostClosing || hostCheckingClose) return;
        if (e.Key == VirtualKey.Escape)
        {
            if (stopShots.Visibility == Visibility.Visible) stopSet = true;
            else if (pointer != null || crop != null || coverDrag != null || panning != null) CancelGesture();
            else return;
            e.Handled = true;
            return;
        }
        if (busy || pointer != null || coverDrag != null || panning != null) return;
        bool ctrl = Down(VirtualKey.Control), alt = Down(VirtualKey.Menu), shift = Down(VirtualKey.Shift);
        if (ctrl && !alt && e.Key == VirtualKey.E) { e.Handled = true; GoTo(ProductPage); return; }
        bool text = FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox or NumberBox;
        Func<Task>? action = null;
        if (ctrl && !alt && e.Key == VirtualKey.O)
            action = InStudio ? PickShotsAsync : () => ReplaceAsync("open");
        else if (ctrl && !alt && e.Key == VirtualKey.S && (InStudio || width != 0))
            action = InStudio ? ExportSetAsync : SaveCopyAsync;
        else if (text) return;
        else if (InStudio)
        {
            if (ctrl && e.Key == VirtualKey.Z && undoCover.IsEnabled) action = UndoCoverAsync;
            else if (alt && e.Key == VirtualKey.Left) action = () => StepShotAsync(-1);
            else if (alt && e.Key == VirtualKey.Right) action = () => StepShotAsync(1);
        }
        else if (ctrl && !alt)
        {
            action = e.Key switch
            {
                VirtualKey.N => () => ReplaceAsync("blank"),
                VirtualKey.V => () => ReplaceAsync("paste"),
                VirtualKey.C when width > 0 => CopyAsync,
                VirtualKey.Z when !shift && undo.IsEnabled => () => EditAsync(new { op = "undo" }),
                VirtualKey.Y or VirtualKey.Z when redo.IsEnabled => () => EditAsync(new { op = "redo" }),
                VirtualKey.R when width > 0 => FocusResize,
                VirtualKey.Number0 => () => ChangeEditorZoom(0),
                VirtualKey.Number1 => () => ChangeEditorZoom(-1),
                VirtualKey.Add or (VirtualKey)187 => () => ChangeEditorZoom(1.25f),
                VirtualKey.Subtract or (VirtualKey)189 => () => ChangeEditorZoom(.8f),
                _ => null
            };
        }
        else if (!alt && !shift && width > 0)
        {
            if (e.Key == VirtualKey.Enter && crop != null) action = ApplyCropAsync;
            DrawTool? next = e.Key switch
            {
                VirtualKey.P => DrawTool.Pen, VirtualKey.A => DrawTool.Arrow, VirtualKey.R => DrawTool.Box,
                VirtualKey.T => DrawTool.Text, VirtualKey.C => DrawTool.Crop, VirtualKey.H => DrawTool.Pan,
                _ => null
            };
            if (next != null)
            {
                e.Handled = true;
                GoTo((int)next.Value);
            }
        }
        if (action == null) return;
        e.Handled = true;
        await GuardAsync(() => RunAsync(action));
    }

    private void CancelGesture()
    {
        panning = null;
        ClearGuide();
        gestures.ReleasePointerCaptures();
        CancelCover();
    }

    private static void ChangeZoom(ScrollViewer viewer, Grid content, int pixels, float factor)
    {
        if (pixels == 0 || !(content.Width > 0)) return;
        float requested = factor switch
        {
            0 => 1,
            < 0 => (float)(pixels / (content.Width * viewer.XamlRoot.RasterizationScale)),
            _ => viewer.ZoomFactor * factor
        };
        float next = Math.Clamp(requested, viewer.MinZoomFactor, viewer.MaxZoomFactor);
        if (factor == 0) viewer.ChangeView(0, 0, next);
        else ZoomAt(viewer, content, next, new Point(viewer.ViewportWidth / 2, viewer.ViewportHeight / 2));
    }

    private static void ZoomAt(ScrollViewer viewer, FrameworkElement content, float next, Point anchor)
    {
        double Offset(double previous, double cursor, double extent, double viewportSize)
        {
            double margin = Math.Max(0, (viewportSize - extent * viewer.ZoomFactor) / 2);
            double point = (previous + cursor - margin) / viewer.ZoomFactor;
            return Math.Clamp(point * next - cursor, 0, Math.Max(0, extent * next - viewportSize));
        }
        viewer.ChangeView(Offset(viewer.HorizontalOffset, anchor.X, content.ActualWidth, viewer.ViewportWidth),
            Offset(viewer.VerticalOffset, anchor.Y, content.ActualHeight, viewer.ViewportHeight), next, true);
    }

    private void WireView(ScrollViewer viewer, Canvas surface, Func<bool> hand)
    {
        surface.PointerPressed += (_, e) =>
        {
            if (busy || pointer != null || coverDrag != null || panning != null) return;
            var p = e.GetCurrentPoint(viewer);
            if (!p.Properties.IsMiddleButtonPressed && !(p.Properties.IsLeftButtonPressed && (hand() || Down(VirtualKey.Space)))) return;
            if (!surface.CapturePointer(e.Pointer)) return;
            panning = new(e.Pointer.PointerId, p.Position, viewer.HorizontalOffset, viewer.VerticalOffset);
            e.Handled = true;
        };
        surface.PointerMoved += (_, e) =>
        {
            if (panning is not Pan p || p.Id != e.Pointer.PointerId) return;
            var at = e.GetCurrentPoint(viewer).Position;
            viewer.ChangeView(p.X + p.From.X - at.X, p.Y + p.From.Y - at.Y, null, true);
            e.Handled = true;
        };
        surface.PointerReleased += (_, e) =>
        {
            if (panning?.Id != e.Pointer.PointerId) return;
            panning = null;
            surface.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
        };
        surface.PointerCaptureLost += (_, e) => { if (panning?.Id == e.Pointer.PointerId) panning = null; };
        surface.PointerWheelChanged += (_, e) =>
        {
            if (pointer != null || coverDrag != null) return;
            var point = e.GetCurrentPoint(viewer);
            var zoom = Math.Clamp(viewer.ZoomFactor * (point.Properties.MouseWheelDelta > 0 ? 1.2f : 1 / 1.2f),
                viewer.MinZoomFactor, viewer.MaxZoomFactor);
            ZoomAt(viewer, surface, zoom, point.Position);
            e.Handled = true;
        };
    }

    private int[]? VisiblePixels()
    {
        if (Math.Max(width, height) <= 2048 || !(sheet.Width > 0) || !(sheet.Height > 0)) return null;
        var transform = viewport.TransformToVisual(sheet);
        Point start = transform.TransformPoint(new Point(0, 0));
        Point end = transform.TransformPoint(new Point(viewport.ActualWidth, viewport.ActualHeight));
        int x = Math.Clamp((int)Math.Floor(start.X * width / sheet.Width), 0, width);
        int y = Math.Clamp((int)Math.Floor(start.Y * height / sheet.Height), 0, height);
        int w = Math.Min(width, (int)Math.Ceiling(end.X * width / sheet.Width)) - x;
        int h = Math.Min(height, (int)Math.Ceiling(end.Y * height / sheet.Height)) - y;
        return w is < 1 or > 2048 || h is < 1 or > 2048 ? null : [x, y, w, h];
    }

    private void PositionTile(Image tile, int[]? area)
    {
        tile.Width = (area?[2] ?? width) * sheet.Width / width;
        tile.Height = (area?[3] ?? height) * sheet.Height / height;
        tile.Margin = new Thickness((area?[0] ?? 0) * sheet.Width / width, (area?[1] ?? 0) * sheet.Height / height, 0, 0);
    }

    // Fetch native pixels only for the visible part of very large images.
    private async void QueueDetail()
    {
        int version = ++detailVersion;
        detailTile.Source = null;
        if (liveFrame.Source == null) artwork.Opacity = 1;
        if (Math.Max(width, height) <= 2048 || InStudio) return;
        await Task.Delay(140);
        if (version != detailVersion || hostClosing || InStudio) return;
        await GuardAsync(async () =>
        {
            if (VisiblePixels() is not int[] area) return;
            var tile = await BitmapAsync(await CallAsync(new { op = "detail", x = area[0], y = area[1], width = area[2], height = area[3] }));
            if (version != detailVersion || hostClosing || InStudio) return;
            PositionTile(detailTile, area);
            detailTile.Source = tile;
            artwork.Opacity = 0;
        });
    }
}
