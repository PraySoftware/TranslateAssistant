using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private readonly HashSet<string> assistantContextIds = new(StringComparer.Ordinal);
    private bool selectingAssistantContext;

    private void ToggleAssistantContextClicked(object? sender, RoutedEventArgs e)
    {
        if (session is null || busyWithFile || closing)
            return;
        DismissDictionary();
        ResetMergeSelection();
        PageCanvas.Tool = PageTool.Browse;
        selectingAssistantContext = !selectingAssistantContext;
        StatusText.Text = selectingAssistantContext ? Ui.Text("点击大纲或 PDF 中的句子来添加或移除上下文") :
            Ui.Text("已退出上下文选择，可继续选取待判断或翻译的句子");
        SetControls();
        RefreshSentenceOutline();
    }

    private void ClearAssistantContextClicked(object? sender, RoutedEventArgs e)
    {
        assistantContextIds.Clear();
        RefreshSentenceOutline();
    }

    private void ToggleAssistantContext(SentenceOutlineEntry entry)
    {
        if (session is not { } owner || busyWithFile || closing)
            return;
        if (!assistantContextIds.Remove(entry.Id))
        {
            if (string.IsNullOrWhiteSpace(owner.GetSentenceEdit(entry)?.OriginalText ?? entry.Text))
            {
                StatusText.Text = Ui.Text("这句没有可加入上下文的原文");
                return;
            }
            assistantContextIds.Add(entry.Id);
        }
        RefreshSentenceOutline();
    }

    private void RefreshAssistantContextControls(SentenceOutline? outline, int page)
    {
        SentenceOutlineEntry[] entries = assistantContextIds.Count == 0 ? [] :
            outline?.Entries.Where(entry => assistantContextIds.Contains(entry.Id)).ToArray() ?? [];
        if (entries.Length != assistantContextIds.Count)
            assistantContextIds.IntersectWith(entries.Select(entry => entry.Id));
        AssistantContextMode.Content = selectingAssistantContext ? Ui.Text("完成选择") : Ui.Text("选上下文");
        AssistantContextMode.Classes.Set("primary", selectingAssistantContext);
        AssistantContextMode.Classes.Set("secondary", !selectingAssistantContext);
        AssistantContextCount.Text = entries.Length > 0 ? Ui.Format($"已选 {entries.Length} 句") :
            selectingAssistantContext ? Ui.Text("点击大纲或 PDF 选句") : "";
        AssistantContextClear.IsVisible = entries.Length > 0;
        PageCanvas.ShowAssistantContext([.. entries.SelectMany(entry => entry.Locations)
            .Where(location => location.Page == page).SelectMany(location => location.Regions)]);
    }

    private async Task<string?> AssistWordText(Window parent, string text, bool polish)
    {
        if (session is not { } owner || closing || busyWithFile) return null;
        var task = polish ? AssistantTask.Polish : AssistantTask.Translation;
        var start = AssistantConversation.Start($"word:{Guid.NewGuid():N}", task, text, "", "",
            polish ? "" : settings.AssistantTargetLanguage,
            polish ? "请润色用户选中的文字，使措辞流畅、准确。" : settings.AssistantTranslationInstructions, []) with
        {
            UseGlossary = !polish && settings.UseGlossaryInTranslation
        };
        var dialog = new AssistantWindow(owner, start, ActiveProviders, null,
            (_, _) => Task.FromResult(Array.Empty<AssistantImage>()), settings.ThinkingEffortFor(task));
        string? result = await dialog.ShowFromActionAsync(parent);
        return ReferenceEquals(session, owner) ? result : null;
    }

    private Button MakeAssistantAction(DocumentSession owner, SentenceOutlineEntry entry, OcrComparison comparison,
        TextBox original, TextBox translation, AssistantTask task)
    {
        bool review = task == AssistantTask.OcrReview;
        var button = new Button
        {
            Content = review ? Ui.Text("辅助判断") : Ui.Text("辅助翻译"), Classes = { "quiet", "outlineAssistant" },
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        ToolTip.SetTip(button, $"{(review ? Ui.Text("用 AI 核对选区和两份 OCR 结果") : Ui.Text("用 AI 为选定原文提供译文候选"))} · " +
            Chord(review ? ShortcutAction.AssistReview : ShortcutAction.AssistTranslation).Label);
        if (review)
            assistantReviewButton = button;
        else
            assistantTranslationButton = button;
        button.Click += async (_, _) =>
        {
            if (!ReferenceEquals(session, owner) || busyWithFile || closing)
                return;
            string source = review ? entry.Text : (original.SelectedText is { Length: > 0 } selected ? selected : original.Text ?? "").Trim();
            string? unavailable = review && comparison.Agreement == OcrAgreement.Unchecked
                ? Ui.Text("请先完成 PaddleOCR 和 Surya 比对，再发起判断。") : !review && source.Length == 0 ? Ui.Text("请先选定待翻译的原文。") : null;
            AssistantContextLine[] context = ChosenAssistantContext(owner);
            IReadOnlyList<AssistantGlossaryTerm> glossary = owner.GetActiveAssistantGlossary(
                settings.AssistantTargetLanguage, focusText: source);
            var start = AssistantConversation.Start(entry.Id, task, source, review ? comparison.PaddleText : "",
                review ? comparison.SuryaText : "", review ? "" : settings.AssistantTargetLanguage,
                review ? settings.AssistantReviewInstructions : settings.AssistantTranslationInstructions,
                review ? EntryImageLocations(owner, entry) : []) with
            {
                Context = context,
                Glossary = glossary,
                UseGlossary = settings.UseGlossaryInTranslation
            };
            var dialog = new AssistantWindow(owner, start, ActiveProviders, unavailable,
                (conversation, token) => CaptureAssistantImages(owner.Document, conversation.ImageLocations, token),
                settings.ThinkingEffortFor(start.Task));
            string? result = await dialog.ShowFromActionAsync(this);
            if (ReferenceEquals(session, owner))
            {
                if (result is not null && selectedSentenceId == entry.Id)
                {
                    TextBox target = review ? sentenceInput ?? original : translationInput ?? translation;
                    target.Text = result;
                    target.Focus();
                    target.CaretIndex = result.Length;
                    StatusText.Text = review ? Ui.Text("候选已填入原文，请确认") : Ui.Text("候选已填入译文，请确认");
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

    internal static async Task<AssistantImage[]> CaptureAssistantImages(PdfDocument pdf,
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
