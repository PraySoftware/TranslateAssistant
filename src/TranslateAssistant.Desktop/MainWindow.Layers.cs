using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private bool showOcrLayer;
    private bool showHoverTranslation;
    private string? hoveredSentenceId;

    private void LoadLayerDefaults()
    {
        showOcrLayer = settings.ShowOcrBounds;
        showHoverTranslation = settings.ShowHoverTranslation;
    }

    private void OcrLayerClicked(object? sender, RoutedEventArgs e) => ToggleOcrLayer();
    private void TranslationLayerClicked(object? sender, RoutedEventArgs e) => ToggleTranslationLayer();
    private void ToggleOcrLayer() { showOcrLayer = !showOcrLayer; RefreshReaderLayers(); }
    private void ToggleTranslationLayer() { showHoverTranslation = !showHoverTranslation; RefreshReaderLayers(); }

    private void RefreshReaderLayers()
    {
        OcrLayerMenu.Header = showOcrLayer ? Ui.Text("隐藏 OCR 边界框") : Ui.Text("显示 OCR 边界框");
        TranslationLayerMenu.Header = showHoverTranslation ? Ui.Text("关闭悬停译文") : Ui.Text("悬停显示译文");
        PageOcr? ocr = session?.State.Ocr.GetValueOrDefault(CurrentPage);
        PageCanvas.ShowOcrBounds(showOcrLayer && ocr is not null
            ? [.. ocr.VisibleLines().Concat(ocr.Surya ?? []).Select(line => line.Region).Distinct()] : []);
        HideHoverTranslation();
    }

    private void TrackHoverTranslation(object? sender, PointerEventArgs e)
    {
        Size size = PageCanvas.Bounds.Size;
        if (!showHoverTranslation || PageCanvas.Tool != PageTool.Browse || busyWithFile || selectingAssistantContext ||
            size.Width <= 0 || size.Height <= 0 || session is not { } owner)
        {
            HideHoverTranslation();
            return;
        }
        Point local = e.GetPosition(PageCanvas);
        var point = new PagePoint(local.X / size.Width, local.Y / size.Height);
        SentenceOutlineEntry? entry = CurrentOutline()?.Find(CurrentPage, point);
        if (entry is null)
        {
            HideHoverTranslation();
            return;
        }
        if (hoveredSentenceId != entry.Id)
        {
            hoveredSentenceId = entry.Id;
            HoverTranslationText.Text = owner.GetSentenceEdit(entry)?.Translation;
            bool wasVisible = HoverTranslationCard.IsVisible;
            HoverTranslationCard.IsVisible = !string.IsNullOrWhiteSpace(HoverTranslationText.Text);
            if (HoverTranslationCard.IsVisible)
                HoverTranslationCard.Measure(new Size(Math.Max(1, HoverTranslationCanvas.Bounds.Width - 16), double.PositiveInfinity));
            if (!wasVisible && HoverTranslationCard.IsVisible)
                MaterialMotion.PopIn(HoverTranslationCard, startScale: 0.96, dy: 4, durationMs: 130);
        }
        if (!HoverTranslationCard.IsVisible)
            return;
        Point cursor = e.GetPosition(HoverTranslationCanvas);
        Size extent = HoverTranslationCard.DesiredSize;
        double left = Math.Clamp(cursor.X + 15, 4, Math.Max(4, HoverTranslationCanvas.Bounds.Width - extent.Width - 6));
        double top = cursor.Y + extent.Height + 20 < HoverTranslationCanvas.Bounds.Height ? cursor.Y + 17 : cursor.Y - extent.Height - 7;
        Canvas.SetLeft(HoverTranslationCard, left);
        Canvas.SetTop(HoverTranslationCard, Math.Max(4, top));
    }

    private void HideHoverTranslation()
    {
        hoveredSentenceId = null;
        HoverTranslationCard.IsVisible = false;
    }
}
