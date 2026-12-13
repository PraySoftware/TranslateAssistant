using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private bool CanUndoProject => ReaderWorkspace.IsVisible && !busyWithFile && !closing &&
        runningOcr is null && (PageCanvas.OcrSelections.Count > 0 || session?.CanUndo == true);

    private void ConnectProjectUndo(Window window) =>
        window.AddHandler(KeyDownEvent, ProjectUndoKeyDown, RoutingStrategies.Tunnel);

    private void ProjectUndoKeyDown(object? sender, KeyEventArgs e)
    {
        if ((WordWorkspace.IsVisible && sender == this) || e.Handled || !Chord(ShortcutAction.UndoProject).Matches(e))
            return;

        // Native undo owns the keystroke while the editor has a text change to undo.
        if (e.Source is TextBox { IsReadOnly: false, CanUndo: true } editor &&
            e.Key == Key.Z && HasCommandModifier(e.KeyModifiers))
        {
            editor.Undo();
            e.Handled = true;
        }
        else
            e.Handled = UndoProjectChange();
    }

    private void UndoProjectClicked(object? sender, RoutedEventArgs e)
    {
        if (FocusManager?.GetFocusedElement() is TextBox { IsReadOnly: false, CanUndo: true } editor)
            editor.Undo();
        else
            UndoProjectChange();
    }

    private static void ResetTextUndo(TextBox input)
    {
        if (!input.IsUndoEnabled)
            return;
        input.IsUndoEnabled = false;
        input.IsUndoEnabled = true;
    }

    private bool UndoProjectChange()
    {
        if (!CanUndoProject || session is not { } owner)
            return false;
        if (PageCanvas.OcrSelections.Count > 0)
        {
            RemoveLastOcrSelection();
            return true;
        }
        if (owner.UndoLastChange() is not { } kind)
            return false;

        if (kind == ProjectUndoKind.Document) InvalidateEmbedded();
        if (kind is ProjectUndoKind.BoxedOcr or ProjectUndoKind.Ocr)
        {
            backgroundBoxedOutline = null;
            ClearSelection();
        }
        if (kind is ProjectUndoKind.Layout or ProjectUndoKind.BoxedOcr or ProjectUndoKind.Ocr)
            ResetMergeSelection();
        outlineDirty = true;
        InvalidatePageNavigator();
        RefreshSentenceOutline();
        ListAnnotations(CurrentAnnotations);
        terminologyWindow?.RefreshAfterProjectUndo(kind);
        App.Log.Write("工程", "撤销工程修改", "完成", $"工程 {owner.DiagnosticId} · {kind}");
        SetControls();
        RefreshSearch();
        StatusText.Text = Ui.Format($"已撤销：{UndoKindLabel(kind)}");
        return true;
    }

    private static string UndoKindLabel(ProjectUndoKind kind) => kind switch
    {
        ProjectUndoKind.Document => Ui.Text("工程文档"),
        ProjectUndoKind.Tags => Ui.Text("标签"),
        ProjectUndoKind.Deletion => Ui.Text("删除或恢复条目"),
        ProjectUndoKind.Layout => Ui.Text("拆分或合并句子"),
        ProjectUndoKind.Annotations => Ui.Text("批注"),
        ProjectUndoKind.BoxedOcr => Ui.Text("框选 OCR"),
        ProjectUndoKind.Ocr => Ui.Text("文字识别"),
        ProjectUndoKind.Terminology => Ui.Text("术语修改"),
        ProjectUndoKind.AgentEdits => Ui.Text("AI 修改"),
        ProjectUndoKind.PdfLink => Ui.Text("PDF 链接"),
        ProjectUndoKind.OcrResolution => Ui.Text("OCR 分辨率"),
        _ => Ui.Text("原文或译文")
    };
}
