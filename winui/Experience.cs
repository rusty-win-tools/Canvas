using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Line = Microsoft.UI.Xaml.Shapes.Line;
using Polyline = Microsoft.UI.Xaml.Shapes.Polyline;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;
using Windows.Foundation;
using Windows.Storage.Streams;
using Windows.UI;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private enum DrawTool { Pen, Arrow, Box, Text, Cover, Crop, Pan }
    private static readonly string[] ToolIcons = ["\uE76D", "\uE7C9", "\uE739", "\uE8D2", "\uE72E", "\uE7A8", "\uE7C2"];
    private static int ProductPage => ToolIcons.Length;
    private bool InStudio => hostIndex == ProductPage;
    private DrawTool tool;
    private readonly Image artwork = new() { Stretch = Stretch.Fill };
    private readonly Canvas gestures = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly Grid sheet = new();
    private readonly ScrollViewer viewport = new()
    {
        ZoomMode = ZoomMode.Enabled, MinZoomFactor = .05f, MaxZoomFactor = 64,
        HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
    };
    private readonly ColorPicker palette = new() { Color = Color.FromArgb(255, 244, 56, 78), IsAlphaEnabled = false };
    private readonly Slider stroke = new() { Minimum = 1, Maximum = 100, Value = 5, StepFrequency = 1 };
    private readonly Slider font = new() { Minimum = 8, Maximum = 200, Value = 36, StepFrequency = 1 };
    private readonly TextBox annotation = new() { Header = "Text to place", MaxLength = 180 };
    private readonly NumberBox targetWidth = Dimension("Width");
    private readonly NumberBox targetHeight = Dimension("Height");
    private readonly CheckBox keepAspect = new() { Content = "Keep proportions", IsChecked = true };
    private readonly TextBox output = new() { Header = "Copy name", MaxLength = 180, PlaceholderText = "Name or file.png" };
    private readonly ComboBox encoding = Choices("File format", "PNG · lossless", "JPEG · white matte");
    private readonly TextBlock documentInfo = Caption("");
    private readonly Grid editorSurface = new() { Visibility = Visibility.Collapsed };
    private readonly Grid editorCommands = new() { Visibility = Visibility.Collapsed };
    private readonly ScrollViewer start = new() { VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ProgressRing loading = new() { IsActive = false, Width = 44, Height = 44 };
    private readonly Button undo = IconButton("\uE7A7", "Undo (Ctrl+Z)");
    private readonly Button redo = IconButton("\uE7A6", "Redo (Ctrl+Y)");
    private readonly Button save = new() { Content = "Save copy", IsEnabled = false };
    private readonly Image shot = new() { Stretch = Stretch.Fill };
    private readonly CheckBox privacy = new() { Content = Explain("Checked names, email, avatars and alerts") };
    private readonly CheckBox edges = new() { Content = Explain("Checked URLs, paths, tabs and access keys") };
    private readonly Button exportShot = new() { Content = "Export PNG", IsEnabled = false };
    private readonly TextBlock shotHint = Explain("");
    private readonly ProgressRing rendering = new() { IsActive = false, Width = 44, Height = 44 };
    private int width, height;
    private bool dirty, busy, linking;
    private string name = "";
    private uint? pointer;
    private object? crop;
    private readonly Border cropActions = new() { Visibility = Visibility.Collapsed };
    private readonly List<Point> points = [];

    private static ComboBox Choices(string header, params string[] values) =>
        new() { Header = header, ItemsSource = values, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    private static NumberBox Dimension(string title) =>
        new() { Header = title, MinWidth = 0, Minimum = 1, Maximum = 8192, SmallChange = 1 };
    private static TextBlock Explain(string text) =>
        new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13 };

    private static StackPanel Bar(params UIElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var child in children) row.Children.Add(child);
        return row;
    }

    private static Border Inspector(string title, params UIElement[] fields)
    {
        var content = new StackPanel { Spacing = 8, Children = { Heading(title) } };
        foreach (var field in fields) content.Children.Add(field);
        var card = Card(content);
        card.Padding = new Thickness(14);
        return card;
    }

    private static Grid Workspace(Grid center, FrameworkElement tools)
    {
        var layout = new Grid { ColumnSpacing = 12 };
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        var side = new ColumnDefinition { Width = new GridLength(268) };
        var lower = new RowDefinition { Height = new GridLength(0) };
        layout.ColumnDefinitions.Add(side);
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(lower);
        var aside = new ScrollViewer { Content = tools, Padding = new Thickness(0, 0, 6, 0) };
        Grid.SetColumn(aside, 1);
        var surface = Card(center);
        surface.Padding = new Thickness(10);
        layout.Children.Add(surface);
        layout.Children.Add(aside);
        // The two zoom surfaces must always have a bounded viewport, even with a long inspector.
        layout.SizeChanged += (_, e) =>
        {
            var width = e.NewSize.Width;
            bool stack = width < 640;
            layout.ColumnSpacing = stack ? 0 : 12;
            layout.RowSpacing = stack ? 12 : 0;
            Grid.SetColumn(aside, stack ? 0 : 1);
            Grid.SetRow(aside, stack ? 1 : 0);
            side.Width = new GridLength(stack ? 0 : Math.Clamp(width * .3, 268, 320));
            lower.Height = stack ? new GridLength(.64, GridUnitType.Star) : new GridLength(0);
        };
        return layout;
    }

    private static Grid ViewBar(FrameworkElement left, FrameworkElement status, Action<float> changeZoom,
        float smaller, float larger)
    {
        Button Zoom(string label, string name, float factor)
        {
            var button = new Button { Content = label, Padding = new Thickness(9, 4, 9, 4) };
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
            button.Click += (_, _) => changeZoom(factor);
            return button;
        }
        var zoom = Bar(Zoom("−", "Zoom out", smaller), Zoom("Fit", "Fit image", 0),
            Zoom("1:1", "Actual pixels", -1), Zoom("+", "Zoom in", larger));
        zoom.Spacing = 4;
        status.VerticalAlignment = VerticalAlignment.Center;
        var footer = Row(left, status, zoom);
        footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        footer.SizeChanged += (_, e) =>
        {
            bool stack = e.NewSize.Width < 460;
            Grid.SetRow(status, stack ? 1 : 0);
            Grid.SetColumn(status, stack ? 0 : 1);
            Grid.SetColumnSpan(status, stack ? 3 : 1);
            footer.RowSpacing = stack ? 4 : 0;
        };
        return footer;
    }

    private Button Command(string title, Func<Task> action, bool primary = false)
    {
        var button = new Button { Content = title };
        if (primary) button.Style = StyleFor("AccentButtonStyle");
        Wire(button, action);
        return button;
    }

    private void Wire(Button button, Func<Task> action) =>
        button.Click += async (_, _) => await GuardAsync(() => RunAsync(action));

    private async Task RunAsync(Func<Task> work, bool liveStyle = false)
    {
        if (busy || pointer != null || coverDrag != null || panning != null) return;
        busy = true;
        loading.IsActive = rendering.IsActive = true;
        HeaderActions.IsHitTestVisible = false;
        PageSurface.IsHitTestVisible = studioTools.IsEnabled = liveStyle;
        try
        {
            await work();
            if (pendingStudio && InStudio) await ShowStudioAsync();
        }
        finally
        {
            pendingStudio = false;
            busy = false;
            loading.IsActive = rendering.IsActive = false;
            PageSurface.IsHitTestVisible = HeaderActions.IsHitTestVisible = true;
            studioTools.IsEnabled = true;
            if (InStudio && stylePending) ScheduleStyle();
        }
    }

    private void BuildPages()
    {
        Button Source(string title, string op, string shortcut, bool primary = false)
        {
            var button = Command(title, () => ReplaceAsync(op), primary);
            ToolTipService.SetToolTip(button, $"{title} ({shortcut})");
            return button;
        }
        save.Style = StyleFor("AccentButtonStyle");
        ToolTipService.SetToolTip(save, "Save a new file (Ctrl+S)");
        editorCommands.Children.Add(RustyUi.Toolbar(Source("New", "blank", "Ctrl+N"), Source("Paste", "paste", "Ctrl+V"),
            Source("Open image", "open", "Ctrl+O"), save));
        Wire(save, SaveCopyAsync);
        undo.IsEnabled = redo.IsEnabled = false;
        Wire(undo, () => EditAsync(new { op = "undo" }));
        Wire(redo, () => EditAsync(new { op = "redo" }));

        var entry = RustyUi.Toolbar(Source("Open image", "open", "Ctrl+O", true), Source("Paste", "paste", "Ctrl+V"),
            Source("New 1280 × 720", "blank", "Ctrl+N"));
        entry.HorizontalAlignment = HorizontalAlignment.Center;
        var studioLink = ActionButton("Product shots", () => { GoTo(ProductPage); return Task.CompletedTask; });
        ToolTipService.SetToolTip(studioLink, "Review a set of screenshots (Ctrl+E)");
        start.Content = new StackPanel
        {
            Spacing = 14, MaxWidth = 490, HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                RustyUi.Empty("\uE91B", "Annotate an image", "Drop a PNG, JPEG, BMP or WebP here. To paste a screenshot, take a snip with Win + Shift + S first."),
                entry,
                Row(new FontIcon { Glyph = "\uE8B9", FontSize = 16 },
                    Explain("Drop several images to frame and review them as a set."), studioLink)
            }
        };
        sheet.Children.Add(checker);
        sheet.Children.Add(artwork);
        sheet.Children.Add(detailTile);
        sheet.Children.Add(liveFrame);
        sheet.Children.Add(gestures);
        sheet.Visibility = Visibility.Collapsed;
        viewport.Content = sheet;
        viewport.SizeChanged += (_, _) => FitSheet();
        AutomationProperties.SetName(artwork, "Edited image");
        AutomationProperties.SetName(gestures, "Draw on the image");
        WireView(viewport, gestures, () => tool == DrawTool.Pan);
        viewport.ViewChanged += (_, _) => { SetInfo(); QueueDetail(); };
        liveDelay.Tick += PreviewGesture;
        gestures.PointerPressed += BeginMark;
        gestures.PointerMoved += ContinueMark;
        gestures.PointerReleased += EndMark;
        gestures.PointerCaptureLost += (_, args) => { if (pointer == args.Pointer.PointerId) ClearGuide(); };
        gestures.PointerCanceled += (_, args) => { if (pointer == args.Pointer.PointerId) ClearGuide(); };
        var board = RustyUi.Inset(viewport);
        board.Padding = new Thickness(0);
        var footer = ViewBar(Bar(undo, redo), documentInfo, factor => ChangeZoom(viewport, sheet, width, factor), .75f, 1.33f);
        var center = new Grid { RowSpacing = 8 };
        center.RowDefinitions.Add(new RowDefinition());
        center.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(footer, 1);
        center.Children.Add(board);
        center.Children.Add(footer);

        var swatch = new Border { Width = 25, Height = 16, CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(palette.Color) };
        var inkValue = new TextBlock();
        var ink = new Button { Content = Bar(swatch, inkValue), Flyout = new Flyout { Content = palette },
            HorizontalAlignment = HorizontalAlignment.Stretch };
        void ShowInk(Color color)
        {
            swatch.Background = new SolidColorBrush(color);
            inkValue.Text = $"Ink · #{color.R:X2}{color.G:X2}{color.B:X2}";
            AutomationProperties.SetName(ink, $"Choose {inkValue.Text}");
        }
        ShowInk(palette.Color);
        palette.ColorChanged += (_, e) => ShowInk(e.NewColor);
        var colors = Swatches();
        cropActions.Child = RustyUi.Toolbar(Command("Apply crop", ApplyCropAsync, true),
            ActionButton("Cancel", () => { ClearGuide(); return Task.CompletedTask; }));
        var help = Explain("");
        void UpdateTool(DrawTool selected)
        {
            tool = selected;
            stroke.Visibility = ShowIf(tool is DrawTool.Pen or DrawTool.Arrow or DrawTool.Box);
            colors.Visibility = ink.Visibility = ShowIf(tool is DrawTool.Pen or DrawTool.Arrow or DrawTool.Box or DrawTool.Text);
            annotation.Visibility = font.Visibility = ShowIf(tool == DrawTool.Text);
            help.Text = tool switch
            {
                DrawTool.Text => "Type a label, then click or drag to place its top left.",
                DrawTool.Cover => "Drag to replace sensitive pixels with an opaque cover.",
                DrawTool.Crop => "Drag to select. Enter applies, Esc cancels.",
                DrawTool.Pan => "Drag to pan. Use the wheel to zoom at the pointer.",
                DrawTool.Box => "Drag between opposite corners to outline an area.",
                DrawTool.Arrow => "Drag toward the point you want the arrow to mark.",
                _ => "Draw on the image. Release to finish each stroke."
            };
        }
        stroke.ValueChanged += (_, _) => stroke.Header = $"Stroke · {stroke.Value:0} px";
        font.ValueChanged += (_, _) => font.Header = $"Text height · {font.Value:0} px";
        stroke.Header = "Stroke · 5 px";
        font.Header = "Text height · 36 px";
        targetWidth.ValueChanged += (_, _) => LinkDimensions(true);
        targetHeight.ValueChanged += (_, _) => LinkDimensions(false);
        keepAspect.Checked += (_, _) => LinkDimensions(true);
        var transform = RustyUi.Toolbar(
            Command("Rotate left", () => EditAsync(new { op = "rotate", right = false })),
            Command("Rotate right", () => EditAsync(new { op = "rotate", right = true })));
        var resize = Command("Resize", ResizeAsync);
        var copy = Command("Copy bitmap", CopyAsync);
        ToolTipService.SetToolTip(copy, "Copy the full-resolution image (Ctrl+C)");
        var controls = new StackPanel { Spacing = 12, Children =
        {
            Inspector("Tool settings", help, annotation, colors, ink, stroke, font, cropInfo, cropActions),
            Inspector("Transform", transform, RustyUi.Cells((targetWidth, 1), (targetHeight, 1)), keepAspect, resize),
            Inspector("Export", output, encoding, Explain("Use .png, .jpg or .jpeg, or omit the extension. Save copy always creates a new file."), copy)
        }};
        output.TextChanged += (_, _) =>
        {
            switch (Path.GetExtension(output.Text).ToLowerInvariant())
            {
                case ".png": encoding.SelectedIndex = 0; break;
                case ".jpg" or ".jpeg": encoding.SelectedIndex = 1; break;
            }
        };
        encoding.SelectionChanged += (_, _) =>
        {
            var ext = Path.GetExtension(output.Text).ToLowerInvariant();
            if ((ext == ".png" && encoding.SelectedIndex == 1) || (ext is ".jpg" or ".jpeg" && encoding.SelectedIndex == 0))
                output.Text = Path.ChangeExtension(output.Text, encoding.SelectedIndex == 0 ? ".png" : ".jpg");
        };
        editorSurface.Children.Add(Workspace(center, controls));
        var workspace = new Grid { Children = { editorSurface, start, loading } };
        Grid? editor = null;
        foreach (var mode in Enum.GetValues<DrawTool>())
        {
            var page = new Grid();
            AddPage(mode.ToString(), ToolIcons[(int)mode], page, () =>
            {
                if (!ReferenceEquals(editor, page))
                {
                    CancelGesture();
                    editor?.Children.Remove(workspace);
                    page.Children.Add(workspace);
                    editor = page;
                    UpdateTool(mode);
                }
                if (mode == DrawTool.Text && width > 0) annotation.Focus(FocusState.Programmatic);
                return Task.CompletedTask;
            }, editorCommands);
        }
        BuildProductShot();
        ReceivePathsAsync = paths => busy || pointer != null || coverDrag != null || panning != null
            ? throw new InvalidOperationException("Finish the current edit or export first.")
            : RunAsync(() => ImportImagesAsync(paths));
        ConnectInput();
        CanClosePreviewAsync = async () =>
        {
            if (busy) { stopSet = true; Notify("Wait for the current operation to finish, then close again."); return false; }
            return (!dirty && !studioDirty && !stylePending && crop == null && pointer == null && coverDrag == null) ||
                await ConfirmAsync("Discard unsaved work?", "Closing Canvas removes the editor image, history, product set, covers and reviews. Saved files are unchanged.", "Discard");
        };
    }

    private void FitSheet()
    {
        if (width == 0 || viewport.ActualWidth < 2 || viewport.ActualHeight < 2) return;
        if (pointer != null) CancelGesture();
        double scale = Math.Min((viewport.ActualWidth - 1) / width, (viewport.ActualHeight - 1) / height);
        scale = Math.Min(scale, 1 / viewport.XamlRoot.RasterizationScale);
        sheet.Width = Math.Max(1, width * scale);
        sheet.Height = Math.Max(1, height * scale);
        UpdateChecker();
        if (crop != null) DrawCrop(cropPixels);
        SetInfo();
        QueueDetail();
    }

    private void LinkDimensions(bool byWidth)
    {
        if (linking || width == 0 || keepAspect.IsChecked != true) return;
        linking = true;
        double factor = Math.Min(byWidth ? targetWidth.Value / width : targetHeight.Value / height, 8192d / Math.Max(width, height));
        if (double.IsFinite(factor))
        {
            targetWidth.Value = Math.Max(1, Math.Round(width * factor));
            targetHeight.Value = Math.Max(1, Math.Round(height * factor));
        }
        linking = false;
    }

    private async Task ReplaceAsync(string op, string? selectedPath = null)
    {
        string? path = op == "open" ? selectedPath ?? await OpenFileAsync(".png", ".jpg", ".jpeg", ".bmp", ".webp") : "";
        if (path == null) return;
        if (op == "open" && !LocalImagePath(path)) throw new InvalidOperationException("Choose a file on a local drive.");
        if ((dirty || crop != null) && !await ConfirmAsync("Replace the current image?", "Unsaved changes will be discarded.", "Discard")) return;
        await EditAsync(new { op, path }, true);
    }

    private static async Task<BitmapImage> BitmapAsync(JsonElement data)
    {
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(data.GetProperty("image").GetBytesFromBase64());
            await writer.StoreAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        var source = new BitmapImage();
        await source.SetSourceAsync(stream);
        return source;
    }

    private void SetInfo()
    {
        if (width == 0 || !(sheet.Width > 0) || viewport.XamlRoot == null) return;
        double zoom = sheet.Width * viewport.ZoomFactor * viewport.XamlRoot.RasterizationScale / width;
        documentInfo.Text = $"{(dirty ? "● " : "")}{zoom:P0}  ·  {width} × {height}  ·  {name}";
        ToolTipService.SetToolTip(documentInfo, documentInfo.Text);
    }

    private async Task EditAsync(object request, bool replacing = false)
    {
        var result = await CallAsync(request);
        ClearGuide();
        detailTile.Source = null;
        artwork.Opacity = 1;
        detailVersion++;
        var source = await BitmapAsync(result);
        int w = result.GetProperty("width").GetInt32(), h = result.GetProperty("height").GetInt32();
        if (replacing || w != width || h != height) viewport.ChangeView(0, 0, 1, true);
        width = w;
        height = h;
        name = result.GetProperty("name").GetString() ?? "Untitled";
        dirty = result.GetProperty("dirty").GetBoolean();
        artwork.Source = source;
        linking = true;
        targetWidth.Value = width;
        targetHeight.Value = height;
        linking = false;
        if (replacing)
        {
            output.Text = Path.GetFileNameWithoutExtension(name) + "-edited";
            encoding.SelectedIndex = 0;
        }
        undo.IsEnabled = result.GetProperty("undo").GetBoolean();
        redo.IsEnabled = result.GetProperty("redo").GetBoolean();
        save.IsEnabled = true;
        editorSurface.Visibility = editorCommands.Visibility = sheet.Visibility = Visibility.Visible;
        start.Visibility = Visibility.Collapsed;
        SetInfo();
        FitSheet();
        if (replacing && tool == DrawTool.Text) annotation.Focus(FocusState.Programmatic);
    }

    private bool CanExportEditor()
    {
        if (crop == null) return true;
        Notify("Apply the crop or cancel it first. Exporting now would include the shaded pixels.", InfoBarSeverity.Warning);
        return false;
    }

    private async Task SaveCopyAsync()
    {
        if (!CanExportEditor()) return;
        if (await OpenFolderAsync() is not string folder) return;
        var result = await CallAsync(new { op = "save", folder, name = output.Text, jpeg = encoding.SelectedIndex == 1 });
        var path = result.GetProperty("path").GetString() ?? throw new InvalidOperationException("Missing output path.");
        name = Path.GetFileName(path);
        dirty = false;
        SetInfo();
        Notify($"Saved {path}", InfoBarSeverity.Success);
    }

    private Point Position(PointerRoutedEventArgs args)
    {
        Point p = args.GetCurrentPoint(gestures).Position;
        return new Point(Math.Clamp(p.X, 0, sheet.Width), Math.Clamp(p.Y, 0, sheet.Height));
    }

    private void BeginMark(object sender, PointerRoutedEventArgs args)
    {
        if (pointer != null || busy || panning != null || tool == DrawTool.Pan || width == 0 || !args.GetCurrentPoint(gestures).Properties.IsLeftButtonPressed) return;
        if (tool == DrawTool.Text && string.IsNullOrWhiteSpace(annotation.Text))
        {
            annotation.Focus(FocusState.Programmatic);
            args.Handled = true;
            return;
        }
        ClearGuide();
        if (!gestures.CapturePointer(args.Pointer)) return;
        viewport.Focus(FocusState.Pointer);
        pointer = args.Pointer.PointerId;
        points.Add(Position(args));
        if (tool is DrawTool.Pen or DrawTool.Text) PreviewAt(points[0]);
        args.Handled = true;
    }

    private void ContinueMark(object sender, PointerRoutedEventArgs args)
    {
        if (pointer != args.Pointer.PointerId) return;
        Point a = points[0], b = Position(args);
        if (tool == DrawTool.Crop)
        {
            DrawCrop(CropPixels(a, b));
            return;
        }
        PreviewAt(b);
        double scale = sheet.Width / width;
        var brush = new SolidColorBrush(tool == DrawTool.Cover ? Color.FromArgb(255, 15, 19, 29) : palette.Color);
        if (tool == DrawTool.Pen)
        {
            if (points.Count >= 65_535) return;
            if (points.Count == 1)
            {
                var ink = new Polyline { Stroke = brush, StrokeThickness = Math.Max(1, stroke.Value * scale) };
                ink.Points.Add(a);
                gestures.Children.Add(ink);
            }
            points.Add(b);
            ((Polyline)gestures.Children[0]).Points.Add(b);
            return;
        }
        gestures.Children.Clear();
        if (tool == DrawTool.Arrow)
        {
            void Segment(double x, double y) => gestures.Children.Add(new Line
            {
                X1 = x, Y1 = y, X2 = b.X, Y2 = b.Y, Stroke = brush, StrokeThickness = Math.Max(1, stroke.Value * scale),
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            });
            Segment(a.X, a.Y);
            double dx = a.X - b.X, dy = a.Y - b.Y, length = Math.Sqrt(dx * dx + dy * dy);
            if (length > 0)
            {
                double factor = Math.Min(Math.Max(10, stroke.Value * 4) * scale, length / 2) / length;
                Segment(b.X + (dx - dy * .55) * factor, b.Y + (dy + dx * .55) * factor);
                Segment(b.X + (dx + dy * .55) * factor, b.Y + (dy - dx * .55) * factor);
            }
            return;
        }
        FrameworkElement guide = tool == DrawTool.Text
            ? new TextBlock { Text = annotation.Text, FontSize = Math.Max(1, font.Value * scale), Foreground = brush }
            : new Rectangle
            {
                Width = Math.Abs(b.X - a.X), Height = Math.Abs(b.Y - a.Y), Stroke = brush,
                Fill = tool == DrawTool.Cover ? brush : null, StrokeThickness = tool == DrawTool.Cover ? 1 : Math.Max(1, stroke.Value * scale)
            };
        Canvas.SetLeft(guide, tool == DrawTool.Text ? b.X : Math.Min(a.X, b.X));
        Canvas.SetTop(guide, tool == DrawTool.Text ? b.Y : Math.Min(a.Y, b.Y));
        gestures.Children.Add(guide);
    }

    private void ClearGuide()
    {
        HideLive();
        pointer = null;
        crop = null;
        cropInfo.Visibility = cropActions.Visibility = Visibility.Collapsed;
        gestures.Children.Clear();
        points.Clear();
    }

    private async void EndMark(object sender, PointerRoutedEventArgs args)
    {
        if (pointer != args.Pointer.PointerId) return;
        Point end = Position(args);
        var mark = ComposeMark(end);
        pointer = null;
        gestures.ReleasePointerCapture(args.Pointer);
        args.Handled = true;
        if (tool == DrawTool.Crop)
        {
            cropPixels = CropPixels(points[0], end);
            if (cropPixels.Width == 0 || cropPixels.Height == 0) { ClearGuide(); return; }
            crop = mark;
            DrawCrop(cropPixels);
            cropActions.Visibility = Visibility.Visible;
            return;
        }
        await GuardAsync(() => RunAsync(async () =>
        {
            try
            {
                await EditAsync(new { op = "mark", mark });
            }
            finally { ClearGuide(); }
        }));
    }

    private Task ApplyCropAsync() => crop == null ? Task.CompletedTask : EditAsync(new { op = "mark", mark = crop });

    private async Task CopyAsync()
    {
        if (!CanExportEditor()) return;
        await CallAsync(new { op = "copy" });
        Notify("Full-resolution image copied.", InfoBarSeverity.Success);
    }

    private Task ResizeAsync()
    {
        if (!double.IsInteger(targetWidth.Value) || !double.IsInteger(targetHeight.Value))
            throw new InvalidOperationException("Enter a width and height in whole pixels.");
        return EditAsync(new { op = "resize", width = (int)targetWidth.Value, height = (int)targetHeight.Value });
    }
}
