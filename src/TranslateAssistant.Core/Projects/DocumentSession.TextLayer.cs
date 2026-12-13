using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Core.Projects;

public sealed partial class DocumentSession
{
    public bool TryApplyTextLayer(int page, PageOcr extracted, CancellationToken token, Guid undoOperation)
    {
        lock (gate)
        {
            if (disposed || token.IsCancellationRequested || State.Ocr.ContainsKey(page))
                return false;
            ArgumentOutOfRangeException.ThrowIfNegative(page);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(page, Document.PageCount);
            RecordOcrUndo(page, ProjectUndoKind.Ocr, undoOperation);
            State.Ocr[page] = extracted;
            revision++;
            return true;
        }
    }
}
