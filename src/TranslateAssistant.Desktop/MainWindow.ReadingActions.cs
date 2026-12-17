using Avalonia.Input.Platform;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private void QuickConfirmSentence()
    {
        if (sentenceInput is null && SelectedEntry() is { } entry)
            SelectSentence(entry, expand: true);
        if (sentenceInput is null || sentenceConfirmButton is null || session is not { } owner)
        {
            StatusText.Text = Ui.Text("请先展开句子，再快速确认");
            return;
        }

        bool confirmed = false;
        owner.GroupSentenceConfirmations(() =>
        {
            if (sentenceConfirmButton is { IsEnabled: true } original)
            {
                original.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                confirmed = true;
            }
            // Confirming the original can rebuild the editor.
            if (translationConfirmButton is { IsEnabled: true } translation)
            {
                translation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                confirmed = true;
            }
        });
        if (confirmed)
            SetControls();
        else
            StatusText.Text = Ui.Text("没有待确认的原文或译文");
    }

    private void TriggerAssistantShortcut(bool review)
    {
        if (assistantReviewButton is null && SelectedEntry() is { } entry)
            SelectSentence(entry, expand: true);
        Button? button = review ? assistantReviewButton : assistantTranslationButton;
        if (button is null)
        {
            StatusText.Text = Ui.Format($"请先展开句子，再{(review ? Ui.Text("辅助判断") : Ui.Text("辅助翻译"))}");
            return;
        }
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private void ToggleSelectedSentenceDeletion()
    {
        if (!CanEditLayout)
        {
            StatusText.Text = Ui.Text("请等当前任务完成后再删除条目");
            return;
        }
        if (session is not { } owner)
        {
            StatusText.Text = Ui.Text("请先选择一个句子");
            return;
        }
        if (mergeSentenceIds.Count > 0)
        {
            DeleteSelectedSentences();
            return;
        }
        SentenceOutlineEntry? entry = SelectedEntry();
        if (entry is null && outlineFilter.Scope == OutlineScope.Deleted && selectedSentenceId is { } id)
            entry = unfilteredSentenceOutline?.Entries.FirstOrDefault(item => item.Id == id);
        if (entry is null)
        {
            StatusText.Text = Ui.Text("请先选择一个句子");
            return;
        }
        SetOutlineDeletion(owner, entry, owner.GetSentenceEdit(entry)?.IsDeleted != true);
    }

    private void ToggleSelectedReviewTag()
    {
        if (!CanEditLayout)
        {
            StatusText.Text = Ui.Text("请等当前任务完成后再标记条目");
            return;
        }
        if (session is not { } owner || SelectedEntry() is not { } entry)
        {
            StatusText.Text = Ui.Text("请先选择一个句子");
            return;
        }
        bool marked = owner.GetSentenceEdit(entry)?.Tags?.Contains(ReviewTag, StringComparer.OrdinalIgnoreCase) == true;
        ToggleReviewTag(owner, entry);
        StatusText.Text = marked ? Ui.Text("已取消待复查") : Ui.Text("已标为待复查");
    }

    private async Task CopySelectedOriginal()
    {
        if (session is not { } owner || SelectedEntry() is not { } entry)
        {
            StatusText.Text = Ui.Text("请先选择一个句子");
            return;
        }
        if (Clipboard is not { } clipboard)
        {
            StatusText.Text = Ui.Text("无法访问剪贴板");
            return;
        }
        try
        {
            await clipboard.SetTextAsync(owner.GetSentenceEdit(entry)?.OriginalText ?? entry.Text);
            StatusText.Text = Ui.Text("已复制原文");
        }
        catch (Exception error)
        {
            StatusText.Text = Ui.Format($"复制失败。{error.Message}");
        }
    }
}
