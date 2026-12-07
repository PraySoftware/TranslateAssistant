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
        if (sentenceInput is null || sentenceConfirmButton is null)
        {
            StatusText.Text = "请先展开句子，再快速确认";
            return;
        }

        bool confirmed = false;
        if (sentenceConfirmButton.IsEnabled)
        {
            sentenceConfirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            confirmed = true;
        }
        // Confirming the original rebuilds the editor, so read the field again for the translation.
        if (translationConfirmButton is { IsEnabled: true } translation)
        {
            translation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            confirmed = true;
        }
        if (!confirmed)
            StatusText.Text = "没有待确认的原文或译文";
    }

    private void TriggerAssistantShortcut(bool review)
    {
        if (assistantReviewButton is null && SelectedEntry() is { } entry)
            SelectSentence(entry, expand: true);
        Button? button = review ? assistantReviewButton : assistantTranslationButton;
        if (button is null)
        {
            StatusText.Text = $"请先展开句子，再{(review ? "辅助判断" : "辅助翻译")}";
            return;
        }
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private void ToggleSelectedSentenceDeletion()
    {
        if (!CanEditLayout)
        {
            StatusText.Text = "请等当前任务完成后再删除条目";
            return;
        }
        if (session is not { } owner)
        {
            StatusText.Text = "请先选择一个句子";
            return;
        }
        SentenceOutlineEntry? entry = SelectedEntry();
        if (entry is null && outlineFilter.Scope == OutlineScope.Deleted && selectedSentenceId is { } id)
            entry = unfilteredSentenceOutline?.Entries.FirstOrDefault(item => item.Id == id);
        if (entry is null)
        {
            StatusText.Text = "请先选择一个句子";
            return;
        }
        SetOutlineDeletion(owner, entry, owner.GetSentenceEdit(entry)?.IsDeleted != true);
    }

    private void ToggleSelectedReviewTag()
    {
        if (!CanEditLayout)
        {
            StatusText.Text = "请等当前任务完成后再标记条目";
            return;
        }
        if (session is not { } owner || SelectedEntry() is not { } entry)
        {
            StatusText.Text = "请先选择一个句子";
            return;
        }
        bool marked = owner.GetSentenceEdit(entry)?.Tags?.Contains(ReviewTag, StringComparer.OrdinalIgnoreCase) == true;
        ToggleReviewTag(owner, entry);
        StatusText.Text = marked ? "已取消待复查" : "已标为待复查";
    }

    private async Task CopySelectedOriginal()
    {
        if (session is not { } owner || SelectedEntry() is not { } entry)
        {
            StatusText.Text = "请先选择一个句子";
            return;
        }
        if (Clipboard is not { } clipboard)
        {
            StatusText.Text = "无法访问剪贴板";
            return;
        }
        try
        {
            await clipboard.SetTextAsync(owner.GetSentenceEdit(entry)?.OriginalText ?? entry.Text);
            StatusText.Text = "已复制原文";
        }
        catch (Exception error)
        {
            StatusText.Text = $"复制失败。{error.Message}";
        }
    }
}
