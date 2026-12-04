using Avalonia;
using Avalonia.Controls;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private Button MakeAssistantAction(DocumentSession owner, SentenceOutlineEntry entry, OcrComparison comparison,
        TextBox original, TextBox translation, AssistantTask task)
    {
        bool review = task == AssistantTask.OcrReview;
        var button = new Button
        {
            Content = review ? "辅助判断" : "辅助翻译", Classes = { "quiet", "outlineAssistant" },
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        ToolTip.SetTip(button, review ? "用 DeepSeek 核对选区和两份 OCR 结果" : "用 DeepSeek 为选定原文提供译文候选");
        button.Click += async (_, _) =>
        {
            if (!ReferenceEquals(session, owner) || busyWithFile || closing)
                return;
            string source = review ? entry.Text : (original.SelectedText is { Length: > 0 } selected ? selected : original.Text ?? "").Trim();
            string? unavailable = review && comparison.Agreement == OcrAgreement.Unchecked
                ? "请先完成 PaddleOCR 和 Surya 比对，再发起判断。" : !review && source.Length == 0 ? "请先选定待翻译的原文。" : null;
            var start = AssistantConversation.Start(entry.Id, task, source, review ? comparison.PaddleText : "",
                review ? comparison.SuryaText : "", review ? "" : settings.AssistantTargetLanguage,
                review ? settings.AssistantReviewInstructions : settings.AssistantTranslationInstructions,
                review ? EntryImageLocations(owner, entry) : []);
            string apiKey = string.IsNullOrWhiteSpace(deepSeekKey) ? Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY") ?? "" : deepSeekKey;
            var dialog = new AssistantWindow(owner, start, apiKey, unavailable,
                (conversation, token) => CaptureAssistantImages(owner.Document, conversation.ImageLocations, token));
            string? result = await dialog.ShowDialog<string?>(this);
            if (ReferenceEquals(session, owner))
            {
                if (result is not null && selectedSentenceId == entry.Id)
                {
                    TextBox target = review ? sentenceInput ?? original : translationInput ?? translation;
                    target.Text = result;
                    target.Focus();
                    target.CaretIndex = result.Length;
                    StatusText.Text = review ? "候选已填入原文，请确认" : "候选已填入译文，请确认";
                }
                SetControls();
            }
        };
        return button;
    }

    private static IReadOnlyList<SentenceLocation> EntryImageLocations(DocumentSession owner, SentenceOutlineEntry entry) =>
        [.. entry.Locations.Select(location =>
            entry.SelectionId is { } id && owner.State.Ocr.GetValueOrDefault(location.Page)?.SelectionAreas?.GetValueOrDefault(id) is { } areas
                ? new SentenceLocation(location.Page, [.. areas.Select(PageQuad.FromRect)]) : location)];

    private static async Task<AssistantImage[]> CaptureAssistantImages(PdfDocument pdf,
        IReadOnlyList<SentenceLocation> locations, CancellationToken token)
    {
        var images = new List<AssistantImage>();
        foreach (SentenceLocation location in locations.OrderBy(location => location.Page))
        {
            PageSize size = await Task.Run(() => pdf.GetPageSize(location.Page), token);
            foreach (PageRect rect in location.Regions.Select(quad => quad.Bounds).OrderBy(rect => rect.Y).ThenBy(rect => rect.X))
            {
                PageRect crop = rect.Intersect(PageRect.FullPage);
                if (crop.Area <= 0)
                    continue;
                double scale = Math.Min(600.0 / 72, 2000 / Math.Max(size.Width * crop.Width, size.Height * crop.Height));
                int pageWidth = (int)Math.Ceiling(size.Width * scale);
                int pageHeight = (int)Math.Ceiling(size.Height * scale);
                int left = (int)Math.Ceiling(crop.X * pageWidth);
                int top = (int)Math.Ceiling(crop.Y * pageHeight);
                int width = (int)Math.Floor(crop.Right * pageWidth) - left;
                int height = (int)Math.Floor(crop.Bottom * pageHeight) - top;
                if (width <= 0 || height <= 0)
                    continue;

                var area = new RasterArea(pageWidth, pageHeight, left, top, width, height);
                PixelRaster raster = await Task.Run(() => pdf.Render(location.Page, area), token);
                token.ThrowIfCancellationRequested();
                using var bitmap = CreateBitmap(raster);
                using var png = new MemoryStream();
                bitmap.Save(png);
                images.Add(new AssistantImage(location.Page, png.ToArray()));
            }
        }
        return [.. images];
    }
}
