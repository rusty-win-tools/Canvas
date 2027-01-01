using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Storage.Pickers;
using Windows.UI;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private static readonly string[] Sizes = ["Wide", "FullHd", "Link", "Square", "Portrait"];
    private static readonly string[] Frames = ["Bare", "Outline", "Title"];
    private readonly ComboBox outputSize = Choices("Output size", "Wide · 1600 × 900", "HD · 1920 × 1080",
        "Link · 1200 × 630", "Square · 1080 × 1080", "Portrait · 1080 × 1350");
    private readonly ComboBox framing = Choices("Frame", "Bare", "Outline", "Title");
    private readonly ComboBox shots = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox brand = new() { Header = "Product name", MaxLength = 32 };
    private readonly Slider padding = new() { Minimum = 0, Maximum = 180, StepFrequency = 1 };
    private readonly Slider tolerance = new() { Minimum = 0, Maximum = 32, StepFrequency = 1 };
    private readonly CheckBox trim = new() { Content = "Auto-trim border" };
    private readonly CheckBox gradient = new() { Content = "Gradient" };
    private readonly CheckBox shadow = new() { Content = "Shadow" };
    private readonly ColorPicker background = new() { IsAlphaEnabled = false };
    private readonly ColorPicker endColor = new() { IsAlphaEnabled = false };
    private readonly ColorPicker accent = new() { IsAlphaEnabled = false };
    private readonly Button endSwatch = new(), accentSwatch = new();
    private readonly Button useEditor = new() { Content = "Use editor" };
    private readonly Button stopShots = new() { Content = "Stop", Visibility = Visibility.Collapsed };
    private readonly Button undoCover = new() { Content = "Undo cover" };
    private readonly Button coverTop = new() { Content = "Cover top" };
    private readonly Button coverBottom = new() { Content = "Cover bottom" };
    private readonly Button reload = new() { Content = "Reload and clear covers", Visibility = Visibility.Collapsed };
    private readonly Button recallStyle = new() { Content = "Recall" };
    private readonly TextBlock setStatus = Explain("");
    private readonly TextBlock shotZoom = Caption("");
    private readonly TextBlock reviewCount = Caption("");
    private readonly Button prevShot = IconButton("\uE76B", "Previous shot (Alt+Left)");
    private readonly Button nextShot = IconButton("\uE76C", "Next shot (Alt+Right)");
    private readonly Grid shotSelection = new() { Visibility = Visibility.Collapsed };
    private readonly Grid shotFooter = new() { Visibility = Visibility.Collapsed };
    private readonly ContentControl review = new() { Visibility = Visibility.Collapsed, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Border shotDimensions = new();
    private readonly Border shotEmpty = RustyUi.Empty("\uE8B9", "Build a screenshot set",
        "Add files or drop up to 100 local images here. Choose a frame, then cover private details and check each shot before exporting.");
    private readonly TextBlock coverSummary = Explain("");
    private readonly Grid shotSheet = new();
    private readonly Canvas coverLayer = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly ScrollViewer shotView = new()
    {
        ZoomMode = ZoomMode.Enabled, MinZoomFactor = .05f, MaxZoomFactor = 32,
        HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center
    };
    private readonly ContentControl studioTools = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel coverActions = new() { Spacing = 8 };
    private bool studioLoaded, studioDirty, applyingStyle, stylePending, styleRejected, stopSet, pendingStudio;
    private int shotIndex, shotCount, shotWidth, shotHeight, styleVersion;
    private Rect picture;
    private ulong? proofToken;
    private sealed record CoverDrag(uint Id, Point Start);
    private CoverDrag? coverDrag;

    private void BuildProductShot()
    {
        void Swatch(Button button, string name, ColorPicker picker)
        {
            var marker = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(4) };
            button.Content = Bar(marker, new TextBlock { Text = name });
            button.Flyout = new Flyout { Content = picker };
            AutomationProperties.SetName(button, name + " color");
            marker.Background = new SolidColorBrush(picker.Color);
            picker.ColorChanged += (_, e) => { marker.Background = new SolidColorBrush(e.NewColor); StyleChanged(); };
        }
        var startSwatch = new Button();
        Swatch(startSwatch, "Fill", background);
        Swatch(endSwatch, "End", endColor);
        Swatch(accentSwatch, "Accent", accent);
        outputSize.SelectionChanged += (_, _) => StyleChanged();
        framing.SelectionChanged += (_, _) => StyleChanged();
        brand.TextChanging += (_, _) => StyleChanged();
        padding.ValueChanged += (_, _) => StyleChanged();
        tolerance.ValueChanged += (_, _) => StyleChanged();
        foreach (var toggle in new[] { trim, gradient, shadow }) toggle.Click += (_, _) => StyleChanged();
        var keep = Command("Keep style", async () =>
        {
            if (!await ConfirmAsync("Keep this style?", "Replace the saved product style, including its title. Images, covers and approvals are never saved.", "Keep style")) return;
            await StudioAsync(new { op = "studio", cmd = "keep" });
            Notify("Style saved for next time.", InfoBarSeverity.Success);
        });
        Wire(recallStyle, () => StudioAsync(new { op = "studio", cmd = "recall" }, true));
        var reset = Command("Reset", () => StudioAsync(new { op = "studio", cmd = "reset" }, true));
        Wire(undoCover, UndoCoverAsync);
        Wire(reload, async () =>
        {
            if (await ConfirmAsync("Reload this screenshot?", "Remove this shot’s covers and review, then load the current file.", "Reload"))
                await StudioAsync(new { op = "studio", cmd = "reload" });
        });
        Wire(coverTop, () => StudioAsync(new { op = "studio", cmd = "band", bottom = false, token = proofToken }));
        Wire(coverBottom, () => StudioAsync(new { op = "studio", cmd = "band", bottom = true, token = proofToken }));
        ToolTipService.SetToolTip(coverTop, "Cover the top 10% of the cropped screenshot");
        ToolTipService.SetToolTip(coverBottom, "Cover the bottom 10% of the cropped screenshot");
        AutomationProperties.SetName(coverBottom, "Cover bottom");
        coverActions.Children.Add(RustyUi.Toolbar(coverTop, coverBottom));
        coverActions.Children.Add(RustyUi.Toolbar(undoCover, coverSummary));
        coverActions.Children.Add(privacy);
        coverActions.Children.Add(edges);
        foreach (var check in new[] { privacy, edges })
            check.Click += async (_, _) => await GuardAsync(() => RunAsync(ReviewShotAsync));
        review.Content = Inspector("Privacy review",
            Explain("Drag to cover private pixels in this shot only. Check the title and exposed edges too."), reload, coverActions);
        var tools = new StackPanel { Spacing = 12, Children =
        {
            review,
            Inspector("Set layout", Explain("Changing the style resets every review."), outputSize, padding, trim, tolerance, shotDimensions),
            Inspector("Background and frame", gradient, RustyUi.Toolbar(startSwatch, endSwatch), shadow,
                framing, accentSwatch, brand, RustyUi.Toolbar(keep, recallStyle, reset))
        }};
        studioTools.Content = tools;
        shots.SelectionChanged += async (_, _) =>
        {
            if (busy || applyingStyle || shots.SelectedIndex < 0 || shots.SelectedIndex == shotIndex) return;
            int index = shots.SelectedIndex;
            await GuardAsync(() => RunAsync(() => StudioAsync(new { op = "studio", cmd = "select", index })));
        };
        AutomationProperties.SetName(shots, "Product screenshot and review status");
        AutomationProperties.SetName(shot, "Flattened product shot preview");
        AutomationProperties.SetName(coverLayer, "Drag to cover screenshot pixels");
        AutomationProperties.SetName(shotView, "Zoom and pan the reviewed output");
        var remove = IconButton("\uE74D", "Remove this shot from the set");
        Wire(remove, async () =>
        {
            if (shotCount > 0 && await ConfirmAsync("Remove this shot?", "Discard its covers and review. No files will be removed.", "Remove"))
                await StudioAsync(new { op = "studio", cmd = "remove" });
        });
        var clear = Command("Clear set", async () =>
        {
            if (shotCount > 0 && await ConfirmAsync("Discard this set?", "Remove all shots, covers and reviews. The editor and files are unaffected.", "Clear set"))
                await StudioAsync(new { op = "studio", cmd = "clear" });
        });
        Wire(prevShot, () => StepShotAsync(-1));
        Wire(nextShot, () => StepShotAsync(1));
        shotSheet.Children.Add(shot);
        shotSheet.Children.Add(coverLayer);
        shotSheet.Visibility = Visibility.Collapsed;
        shotView.Content = shotSheet;
        shotView.SizeChanged += (_, _) => FitShot();
        shotView.ViewChanged += (_, _) => UpdateShotZoom();
        WireView(shotView, coverLayer, () => false);
        WireCovers();
        shotHint.Visibility = Visibility.Collapsed;
        shotEmpty.MaxWidth = 420;
        shotEmpty.HorizontalAlignment = HorizontalAlignment.Center;
        shotEmpty.VerticalAlignment = VerticalAlignment.Center;
        var body = new Grid { RowSpacing = 8 };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition());
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shotSelection.Children.Add(Row(prevShot, shots, Bar(nextShot, remove, clear)));
        body.Children.Add(shotSelection);
        var board = RustyUi.Inset(shotView);
        board.Padding = new Thickness(0);
        var canvas = new Grid { Children = { board, shotEmpty, shotHint, rendering } };
        shotHint.HorizontalAlignment = HorizontalAlignment.Center;
        shotHint.VerticalAlignment = VerticalAlignment.Center;
        shotHint.Margin = new Thickness(16);
        reviewCount.VerticalAlignment = VerticalAlignment.Center;
        var status = new ScrollViewer { Content = new StackPanel { Children = { shotZoom, setStatus } }, MaxHeight = 84 };
        shotFooter.Children.Add(ViewBar(reviewCount, status, factor => ChangeZoom(shotView, shotSheet, shotWidth, factor), .8f, 1.25f));
        Grid.SetRow(canvas, 1);
        Grid.SetRow(shotFooter, 2);
        body.Children.Add(canvas);
        body.Children.Add(shotFooter);
        exportShot.Style = StyleFor("AccentButtonStyle");
        Wire(exportShot, ExportSetAsync);
        Wire(useEditor, () => StudioAsync(new { op = "studio", cmd = "snapshot" }));
        stopShots.Click += (_, _) => stopSet = true;
        AddPage("Product shots", "\uE8B9", Workspace(body, studioTools), async () =>
        {
            CancelGesture();
            if (busy) pendingStudio = true;
            else await RunAsync(ShowStudioAsync);
        }, RustyUi.Toolbar(Command("Add files", PickShotsAsync), useEditor, exportShot, stopShots));
    }

    private bool hasSnapshot;

    private async Task ShowStudioAsync()
    {
        await InitStudioAsync();
        if (shotCount == 0 && width > 0) await StudioAsync(new { op = "studio", cmd = "snapshot" });
        else if (shotCount > 0) await StudioAsync(new { op = "studio", cmd = "select", index = shotIndex });
        useEditor.IsEnabled = width > 0 && !hasSnapshot && shotCount < 100;
    }

    private async Task InitStudioAsync()
    {
        if (studioLoaded) return;
        JsonElement result;
        try { result = await CallAsync(new { op = "studio", cmd = "init" }); }
        catch (PreviewException ex) when (!ex.Disconnected)
        {
            Notify($"Saved style unavailable. {ex.Message}", InfoBarSeverity.Warning);
            result = await CallAsync(new { op = "studio", cmd = "reset" });
        }
        await ApplySetAsync(result, true);
        studioLoaded = true;
    }

    private async Task PickShotsAsync()
    {
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        foreach (string ext in new[] { ".jpg", ".jpeg", ".bmp", ".png", ".webp" }) picker.FileTypeFilter.Add(ext);
        var paths = (await picker.PickMultipleFilesAsync()).Select(f => f.Path).ToArray();
        if (paths.Length > 0) await ImportImagesAsync(paths);
    }

    private void SetStyle(JsonElement style)
    {
        static Color Rgb(JsonElement values) => Color.FromArgb(255, values[0].GetByte(), values[1].GetByte(), values[2].GetByte());
        outputSize.SelectedIndex = Array.IndexOf(Sizes, style.GetProperty("size").GetString());
        framing.SelectedIndex = Array.IndexOf(Frames, style.GetProperty("frame").GetString());
        brand.Text = style.GetProperty("brand").GetString() ?? "";
        padding.Value = style.GetProperty("padding").GetDouble();
        tolerance.Value = style.GetProperty("tolerance").GetDouble();
        trim.IsChecked = style.GetProperty("trim").GetBoolean();
        gradient.IsChecked = style.GetProperty("gradient").GetBoolean();
        shadow.IsChecked = style.GetProperty("shadow").GetBoolean();
        background.Color = Rgb(style.GetProperty("background"));
        endColor.Color = Rgb(style.GetProperty("end"));
        accent.Color = Rgb(style.GetProperty("accent"));
        UpdateStyleControls();
    }

    private void UpdateStyleControls()
    {
        padding.Header = $"Padding · {padding.Value:0} px";
        tolerance.Header = $"Trim tolerance · {tolerance.Value:0}";
        tolerance.Visibility = ShowIf(trim.IsChecked == true);
        endSwatch.Visibility = ShowIf(gradient.IsChecked == true);
        brand.Visibility = ShowIf(framing.SelectedIndex == 2);
        accentSwatch.Visibility = ShowIf(framing.SelectedIndex > 0);
    }

    private void StyleChanged()
    {
        if (applyingStyle || !studioLoaded) return;
        UpdateStyleControls();
        stylePending = true;
        styleRejected = false;
        proofToken = null;
        exportShot.IsEnabled = false;
        review.IsEnabled = false;
        shotEmpty.Visibility = Visibility.Collapsed;
        shotSheet.Visibility = Visibility.Collapsed;
        shotHint.Text = "Updating set style…";
        shotHint.Visibility = Visibility.Visible;
        ScheduleStyle();
    }

    private async void ScheduleStyle()
    {
        int version = ++styleVersion;
        await Task.Delay(220);
        if (busy || hostClosing || version != styleVersion || !stylePending || !InStudio) return;
        await GuardAsync(() => RunAsync(ApplyPendingAsync, liveStyle: true));
    }

    private async Task ApplyPendingAsync()
    {
        if (styleRejected) throw new InvalidOperationException("Correct the style or choose Reset or Recall.");
        if (!stylePending) return;
        stylePending = false;
        static int[] Rgb(Color c) => [c.R, c.G, c.B];
        var style = new
        {
            size = Sizes[outputSize.SelectedIndex], frame = Frames[framing.SelectedIndex], brand = brand.Text,
            trim = trim.IsChecked == true, tolerance = (int)tolerance.Value, padding = (int)padding.Value,
            gradient = gradient.IsChecked == true, background = Rgb(background.Color), end = Rgb(endColor.Color),
            accent = Rgb(accent.Color), shadow = shadow.IsChecked == true
        };
        try { await ApplySetAsync(await CallAsync(new { op = "studio", cmd = "configure", style })); }
        catch (PreviewException) when (!stylePending)
        {
            styleRejected = true;
            shotHint.Text = "Could not apply the style. Correct it or choose Reset or Recall.";
            throw;
        }
    }

    private async Task StudioAsync(object command, bool replaceStyle = false)
    {
        if (replaceStyle) stylePending = styleRejected = false;
        else await ApplyPendingAsync();
        await ApplySetAsync(await CallAsync(command), replaceStyle);
    }

    private async Task ApplySetAsync(JsonElement data, bool replaceStyle = false)
    {
        var rendered = data.TryGetProperty("image", out _) ? await BitmapAsync(data) : null;
        if (!replaceStyle && stylePending) return;
        applyingStyle = true;
        try
        {
            if (replaceStyle) SetStyle(data.GetProperty("style"));
            studioDirty = data.GetProperty("dirty").GetBoolean();
            hasSnapshot = data.GetProperty("snapshot").GetBoolean();
            var items = data.GetProperty("shots");
            int index = data.GetProperty("selected").GetInt32();
            int count = data.GetProperty("checked").GetInt32();
            bool reset = index != shotIndex || items.GetArrayLength() != shotCount || replaceStyle || proofToken == null;
            shotIndex = index;
            shotCount = items.GetArrayLength();
            shotSelection.Visibility = shotFooter.Visibility = review.Visibility = ShowIf(shotCount > 0);
            shotEmpty.Visibility = ShowIf(shotCount == 0);
            prevShot.IsEnabled = index > 0;
            nextShot.IsEnabled = index + 1 < shotCount;
            reviewCount.Text = $"{count}/{shotCount} checked";
            ToolTipService.SetToolTip(exportShot, $"{count} of {shotCount} shots checked. Review every shot to export (Ctrl+S).");
            review.IsEnabled = true;
            shots.Items.Clear();
            for (int i = 0; i < shotCount; i++)
            {
                string label = items[i].GetProperty("reviewed").GetBoolean() ? "Checked" : "Review";
                shots.Items.Add($"{i + 1:000} · {label} · {items[i].GetProperty("name").GetString()}");
            }
            shots.SelectedIndex = shotCount > 0 ? index : -1;
            int masks = data.GetProperty("masks").GetInt32();
            coverSummary.Text = masks >= 32 ? "32 covers. Undo one to draw another." : $"{masks} of 32 covers";
            coverTop.IsEnabled = coverBottom.IsEnabled = masks < 32;
            undoCover.IsEnabled = masks > 0;
            recallStyle.IsEnabled = data.GetProperty("kept").GetBoolean();
            useEditor.IsEnabled = width > 0 && !hasSnapshot && shotCount < 100;
            shotWidth = data.GetProperty("width").GetInt32();
            shotHeight = data.GetProperty("height").GetInt32();
            ulong token = data.GetProperty("token").GetUInt64();
            if (rendered != null)
            {
                exportShot.IsEnabled = false;
                proofToken = null;
                shot.Source = rendered;
                if (reset) shotView.ChangeView(0, 0, 1, true);
                proofToken = token;
                privacy.IsChecked = edges.IsChecked = items[index].GetProperty("reviewed").GetBoolean();
                shotSheet.Visibility = coverActions.Visibility = Visibility.Visible;
                shotHint.Visibility = reload.Visibility = Visibility.Collapsed;
                var area = data.GetProperty("crop");
                var source = data.GetProperty("source");
                var bounds = data.GetProperty("picture");
                picture = new Rect(bounds[0].GetDouble(), bounds[1].GetDouble(), bounds[2].GetDouble(), bounds[3].GetDouble());
                setStatus.Text = "";
                Grid Dimensions(string label, string w, string h, bool header = false) => RustyUi.Cells(
                    (RustyUi.Cell(label, muted: header), 1.1), (RustyUi.Cell(w, true, header), 1), (RustyUi.Cell(h, true, header), 1));
                shotDimensions.Child = RustyUi.Inset(new StackPanel { Spacing = 4, Children =
                {
                    Dimensions("Pixels", "Width", "Height", true),
                    Dimensions("Source", source[0].ToString(), source[1].ToString()),
                    Dimensions("Crop", area[2].ToString(), area[3].ToString()),
                    Dimensions("PNG", shotWidth.ToString(), shotHeight.ToString())
                }});
                FitShot();
            }
            else if (shotCount == 0 || data.TryGetProperty("error", out _))
            {
                proofToken = null;
                shot.Source = null;
                shotSheet.Visibility = coverActions.Visibility = Visibility.Collapsed;
                shotDimensions.Child = null;
                shotHint.Visibility = ShowIf(shotCount > 0);
                reload.Visibility = ShowIf(shotCount > 0);
                shotHint.Text = shotCount == 0 ? "" : data.GetProperty("error").GetString() ?? "";
                setStatus.Text = shotZoom.Text = "";
            }
            exportShot.IsEnabled = proofToken == token && data.GetProperty("ready").GetBoolean() && !stylePending;
            if (data.TryGetProperty("skipped", out var n) && n.GetInt32() > 0) Notify($"Skipped {n} duplicate files.");
        }
        finally { applyingStyle = false; }
    }

    private Task StepShotAsync(int delta) => shotCount == 0 ? Task.CompletedTask :
        StudioAsync(new { op = "studio", cmd = "select", index = Math.Clamp(shotIndex + delta, 0, shotCount - 1) });

    private Task UndoCoverAsync() => StudioAsync(new { op = "studio", cmd = "undo_cover" });

    private async Task ReviewShotAsync()
    {
        exportShot.IsEnabled = false;
        if (proofToken == null) return;
        await StudioAsync(new { op = "studio", cmd = "review", token = proofToken,
            @private = privacy.IsChecked == true, edges = edges.IsChecked == true });
    }

    private async Task ExportSetAsync()
    {
        if (!exportShot.IsEnabled || stylePending) { Notify("Inspect and check both reminders on each shot first."); return; }
        if (await OpenFolderAsync() is not string folder) return;
        if (!await ConfirmAsync($"Export {shotCount} reviewed PNGs?",
            $"Save the flattened {shotWidth} × {shotHeight} previews starting with Shot-001.png in:\n{folder}\nExisting files are never replaced. Covers apply only to this set.", "Export")) return;
        stopSet = false;
        stopShots.Visibility = Visibility.Visible;
        HeaderActions.IsHitTestVisible = true;
        try
        {
            var result = await CallAsync(new { op = "studio", cmd = "publish", folder });
            while (result.GetProperty("running").GetBoolean())
            {
                setStatus.Text = stopSet ? "Stopping after this shot…" : $"Saving {result.GetProperty("position")} of {shotCount}…";
                await Task.Delay(110);
                result = await CallAsync(new { op = "studio", cmd = stopSet ? "stop" : "poll" });
            }
            await ApplySetAsync(result);
            var report = result.GetProperty("report");
            var errors = report.GetProperty("issues").EnumerateArray().Select(x => x.GetString()).ToArray();
            bool stopped = report.GetProperty("stopped").GetBoolean();
            string prefix = stopped ? "Stopped. " : "";
            setStatus.Text = string.Join("\n", errors);
            Notify($"{prefix}{report.GetProperty("done")} of {shotCount} saved to {folder}.",
                stopped || errors.Length > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
        }
        finally { stopShots.Visibility = Visibility.Collapsed; }
    }

    private void FitShot()
    {
        if (shotWidth == 0 || shotView.ActualWidth < 2 || shotView.ActualHeight < 2) return;
        if (coverDrag != null) CancelCover();
        double fit = Math.Min((shotView.ActualWidth - 1) / shotWidth, (shotView.ActualHeight - 1) / shotHeight);
        fit = Math.Min(fit, 1 / shotView.XamlRoot.RasterizationScale);
        shotSheet.Width = shotWidth * fit;
        shotSheet.Height = shotHeight * fit;
        UpdateShotZoom();
    }

    private void UpdateShotZoom()
    {
        if (proofToken == null || !(shotSheet.Width > 0) || shotView.XamlRoot == null) return;
        double zoom = shotSheet.Width * shotView.ZoomFactor * shotView.XamlRoot.RasterizationScale / shotWidth;
        shotZoom.Text = $"Shot-{shotIndex + 1:000}.png · {zoom:P0}";
        ToolTipService.SetToolTip(shotZoom, $"{shotZoom.Text}. Wheel to zoom. Hold Space or the middle button and drag to pan.");
    }

    private Rect CoverBounds(Point start, Point end)
    {
        double sx = shotSheet.Width / shotWidth, sy = shotSheet.Height / shotHeight;
        double x = Math.Max(picture.Left * sx, Math.Min(start.X, end.X));
        double y = Math.Max(picture.Top * sy, Math.Min(start.Y, end.Y));
        double right = Math.Min(picture.Right * sx, Math.Max(start.X, end.X));
        double bottom = Math.Min(picture.Bottom * sy, Math.Max(start.Y, end.Y));
        return right > x && bottom > y ? new Rect(x, y, right - x, bottom - y) : default;
    }

    private void CancelCover()
    {
        coverDrag = null;
        coverLayer.ReleasePointerCaptures();
        coverLayer.Children.Clear();
    }

    private void WireCovers()
    {
        coverLayer.PointerPressed += (_, e) =>
        {
            if (busy || proofToken == null || !coverTop.IsEnabled || panning != null || coverDrag != null) return;
            var point = e.GetCurrentPoint(coverLayer);
            if (!point.Properties.IsLeftButtonPressed || !coverLayer.CapturePointer(e.Pointer)) return;
            coverDrag = new(e.Pointer.PointerId, point.Position);
            e.Handled = true;
        };
        coverLayer.PointerMoved += (_, e) =>
        {
            if (coverDrag is not CoverDrag d || d.Id != e.Pointer.PointerId) return;
            Rect bounds = CoverBounds(d.Start, e.GetCurrentPoint(coverLayer).Position);
            coverLayer.Children.Clear();
            if (bounds.Width == 0) return;
            var cover = new Rectangle { Width = bounds.Width, Height = bounds.Height, Stroke = new SolidColorBrush(Colors.White),
                StrokeThickness = 1, Fill = new SolidColorBrush(Color.FromArgb(255, 15, 19, 29)) };
            Canvas.SetLeft(cover, bounds.Left);
            Canvas.SetTop(cover, bounds.Top);
            coverLayer.Children.Add(cover);
        };
        coverLayer.PointerReleased += async (_, e) =>
        {
            if (coverDrag is not CoverDrag d || d.Id != e.Pointer.PointerId) return;
            var bounds = CoverBounds(d.Start, e.GetCurrentPoint(coverLayer).Position);
            CancelCover();
            e.Handled = true;
            if (bounds.Width == 0) { Notify("Drag across the screenshot, not the frame or title."); return; }
            double sx = shotWidth / shotSheet.Width, sy = shotHeight / shotSheet.Height;
            var request = new { op = "studio", cmd = "cover", token = proofToken,
                rect = new[] { bounds.Left * sx, bounds.Top * sy, bounds.Right * sx, bounds.Bottom * sy } };
            await GuardAsync(() => RunAsync(() => StudioAsync(request)));
        };
        coverLayer.PointerCaptureLost += (_, e) => { if (coverDrag?.Id == e.Pointer.PointerId) CancelCover(); };
        coverLayer.PointerCanceled += (_, e) => { if (coverDrag?.Id == e.Pointer.PointerId) CancelCover(); };
    }
}
