using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;
using SkiaSharp;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop.Typesetting;

internal enum SourceText { Original, Translation }

internal sealed record SourcePicture(byte[] Png, float Width, float Height)
{
    public static SourcePicture Read(PdfDocument document, int page, PageRect rect, PdfImageRegion? image)
    {
        var size = document.GetPageSize(page);
        var raster = document.RenderPicture(page, rect, image);
        var info = new SKImageInfo(raster.Width, raster.Height, SKColorType.Bgra8888,
            image is null ? SKAlphaType.Opaque : SKAlphaType.Unpremul);
        using var bitmap = SKImage.FromPixelCopy(info, raster.Pixels, raster.Stride);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return new SourcePicture(png.ToArray(), (float)(rect.Width * size.Width * 96 / 72),
            (float)(rect.Height * size.Height * 96 / 72));
    }
}

internal sealed partial class WordEditor
{
    public static string? ConfirmedText(SentenceOutlineEntry entry, SentenceEdit? edit, SourceText tool)
    {
        if (edit is null || edit.IsDeleted) return null;
        var text = tool switch
        {
            SourceText.Original when edit.OriginalConfirmed => edit.OriginalText ?? entry.Text,
            SourceText.Translation => edit.Translation,
            _ => null
        };
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    public bool InsertText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        Focus();
        return view.HandleHostedTextInput(text);
    }

    public bool InsertParagraphs(IReadOnlyList<string> paragraphs)
    {
        var content = paragraphs.Where(text => !string.IsNullOrWhiteSpace(text)).ToArray();
        if (content.Length == 0 || view.IsReadOnly || view.IsHeaderFooterEditing ||
            !view.TryGetService<IEditorBatchEdit>(out var service) || service is not IEditorMutableSession editor ||
            !ReferenceEquals(editor.Document, view.Document) ||
            !view.TryGetService<IEditorHistorySnapshotService>(out var snapshots)) return false;
        Focus();
        var before = snapshots.CaptureSnapshot();
        try
        {
            for (int i = 0; i < content.Length; i++)
            {
                if (i > 0) editor.InsertParagraphBreak();
                editor.InsertText(content[i].AsSpan());
            }
            editor.RefreshLayout();
            snapshots.RecordSnapshot(before);
        }
        catch
        {
            snapshots.RestoreSnapshot(before);
            throw;
        }
        Changed?.Invoke();
        return true;
    }

    public bool InsertPicture(SourcePicture picture)
    {
        if (view.IsReadOnly || view.IsHeaderFooterEditing || !view.TryGetService<IEditorBatchEdit>(out var service) ||
            service is not IEditorMutableSession editor || !ReferenceEquals(editor.Document, view.Document) ||
            !view.TryGetService<IEditorHistorySnapshotService>(out var snapshots) ||
            !editor.TryGetCaretPoint(out var point, out int line)) return false;
        var page = editor.Layout.LineIndex.GetPageForLine(line);
        if ((uint)page >= editor.Layout.Pages.Count) return false;

        var content = editor.Layout.Pages[page].ContentBounds;
        var config = preferences?.Word ?? new();
        float maxWidth = config.Shrink ? content.Width : float.PositiveInfinity;
        float maxHeight = config.Shrink ? content.Height : float.PositiveInfinity;
        if (config.MaxWidth > 0) maxWidth = Math.Min(maxWidth, config.MaxWidth * WordTemplateBuilder.Mm);
        if (config.MaxHeight > 0) maxHeight = Math.Min(maxHeight, config.MaxHeight * WordTemplateBuilder.Mm);
        var scale = Math.Min(1, Math.Min(maxWidth / picture.Width, maxHeight / picture.Height));
        if (!(scale > 0)) return false;
        float width = picture.Width * scale, height = picture.Height * scale;
        var floating = new FloatingObject(new ImageInline(picture.Png, width, height, "image/png"));
        var anchor = floating.Anchor;
        anchor.AnchorOffset = editor.Caret.Offset;
        anchor.HorizontalReference = FloatingHorizontalReference.Margin;
        // A line-relative anchor can follow the text it just displaced during
        // ProEdit reflow. Fix the caret position relative to this page's margins.
        anchor.VerticalReference = FloatingVerticalReference.Margin;
        anchor.OffsetX = Math.Clamp(point.X - content.X, 0, Math.Max(0, content.Width - width));
        float top = editor.Layout.Lines[line].Y;
        float left = content.X + anchor.OffsetX;
        foreach (var occupied in editor.Layout.FloatingObjects.Where(f => f.PageIndex == page &&
                     !f.Object.Anchor.BehindText).OrderBy(f => f.Bounds.Top))
        {
            var box = occupied.Bounds;
            if (box.Right > left && box.Left < left + width && box.Bottom > top && box.Top < top + height)
                top = box.Bottom + 6;
        }
        anchor.OffsetY = Math.Clamp(top - content.Y, 0, Math.Max(0, content.Height - height));
        anchor.WrapStyle = config.Wrap switch
        {
            1 => FloatingWrapStyle.Square, 2 => FloatingWrapStyle.Through, 3 => FloatingWrapStyle.TopBottom,
            4 or 5 => FloatingWrapStyle.None, _ => FloatingWrapStyle.Tight
        };
        anchor.BehindText = config.Wrap == 4;
        anchor.WrapSide = config.Side switch
        {
            1 => FloatingWrapSide.Both, 2 => FloatingWrapSide.Left, 3 => FloatingWrapSide.Right, _ => FloatingWrapSide.Largest
        };
        // Avoid ProEdit 0.1 shifting this same object against its previous
        // layout pass, which can leave text underneath the image.
        anchor.AllowOverlap = true;
        anchor.Distance = DocThickness.Uniform(config.PictureGap * WordTemplateBuilder.Mm);

        // Attach the floating picture in one history step. Converting a selected
        // inline image afterward could instead change a previously selected object.
        var before = snapshots.CaptureSnapshot();
        try
        {
            editor.Document.GetParagraph(editor.Caret.ParagraphIndex).FloatingObjects.Add(floating);
            editor.RefreshLayout();
            snapshots.RecordSnapshot(before);
        }
        catch
        {
            snapshots.RestoreSnapshot(before);
            throw;
        }
        Changed?.Invoke();
        return true;
    }
}
