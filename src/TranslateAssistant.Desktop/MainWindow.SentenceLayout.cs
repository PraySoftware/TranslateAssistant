using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private readonly HashSet<string> mergeSentenceIds = new(StringComparer.Ordinal);
    private bool selectingSentenceMerge;

    private bool CanEditLayout => session is not null && !busyWithFile && !closing && runningOcr is null;

    private void UpdateSentenceLayoutControls()
    {
        SplitSentenceButton.IsEnabled = CanEditLayout && selectedSentenceId is not null && !selectingSentenceMerge;
        MergeSentenceButton.IsEnabled = CanEditLayout && (!selectingSentenceMerge || mergeSentenceIds.Count >= 2);
        MergeSentenceButton.Content = selectingSentenceMerge ? $"合并 · {mergeSentenceIds.Count} 句" : "合并句子";
        MergeSentenceButton.Classes.Set("primary", selectingSentenceMerge);
        CancelMergeButton.IsVisible = selectingSentenceMerge;
        UndoLayoutButton.IsVisible = !selectingSentenceMerge && session?.HasLayoutEdits == true;
        UndoLayoutButton.IsEnabled = CanEditLayout;
    }

    private void SplitSentenceClicked(object? sender, RoutedEventArgs e) => _ = ShowSplitSelectedSentence();
    private void MergeSentenceClicked(object? sender, RoutedEventArgs e) => BeginMergeSelectedSentence();
    private void CancelMergeClicked(object? sender, RoutedEventArgs e)
    {
        ResetMergeSelection();
        StatusText.Text = "已取消合并";
        RefreshSentenceOutline();
    }

    private void ResetMergeSelection()
    {
        selectingSentenceMerge = false;
        mergeSentenceIds.Clear();
    }

    private void ToggleMergeSentence(SentenceOutlineEntry entry)
    {
        if (!CanEditLayout)
            return;
        if (!mergeSentenceIds.Remove(entry.Id))
            mergeSentenceIds.Add(entry.Id);
        RefreshSentenceOutline();
    }

    private void BeginMergeSelectedSentence()
    {
        if (!CanEditLayout || session is not { } owner)
            return;
        if (!selectingSentenceMerge)
        {
            selectingAssistantContext = false;
            SetTool(PageTool.Browse);
            selectingSentenceMerge = true;
            if (selectedSentenceId is { } id)
                mergeSentenceIds.Add(id);
            StatusText.Text = "点选大纲或 PDF 中相邻的句子，再确认合并";
            RefreshSentenceOutline();
            return;
        }
        if (mergeSentenceIds.Count < 2)
            return;
        if (mergeSentenceIds.Any(HasPendingSentenceDraft))
        {
            StatusText.Text = "请先确认待合并条目中编辑过的原文或译文";
            return;
        }
        try
        {
            SentenceOutlineEntry merged = owner.MergeSentences(mergeSentenceIds);
            ResetMergeSelection();
            PublishSentenceLayoutChange("已合并 OCR 条目", merged);
        }
        catch (InvalidOperationException error) { StatusText.Text = error.Message; }
    }

    private async Task ShowSplitSelectedSentence()
    {
        if (!CanEditLayout || selectingSentenceMerge || session is not { } owner ||
            CurrentOutline()?.Entries.FirstOrDefault(entry => entry.Id == selectedSentenceId) is not { } entry)
            return;
        if (HasPendingSentenceDraft(entry.Id))
        {
            StatusText.Text = "请先确认编辑过的原文或译文";
            return;
        }
        var text = new TextBox { Text = entry.Text, IsReadOnly = true, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MaxHeight = 165, Classes = { "outlineInput" } };
        var split = new Button { Content = "在光标处拆分", Classes = { "primary" } };
        var cancel = new Button { Content = "取消" };
        var form = new StackPanel { Spacing = 7, Children =
        {
            new TextBlock { Text = "将光标放在两段文字之间。", TextWrapping = TextWrapping.Wrap },
            text
        } };
        if (owner.GetSentenceEdit(entry) is { OriginalConfirmed: true } or { Translation.Length: > 0 })
            form.Children.Add(new TextBlock { Text = "拆分可撤销。原条目的确认状态和译文保留在原条目中。",
                TextWrapping = TextWrapping.Wrap, Foreground = MutedText });
        var message = new TextBlock { Foreground = OutlineDifference, TextWrapping = TextWrapping.Wrap };
        form.Children.Add(message);
        Window dialog = MakeDialog("拆分 OCR 条目", form, cancel, split);
        cancel.Click += (_, _) => dialog.Close();
        text.GetObservable(TextBox.CaretIndexProperty).Subscribe(new SplitPositionObserver(index =>
            split.IsEnabled = index > 0 && index < entry.Text.Length));
        dialog.Opened += (_, _) => text.Focus();
        split.Click += (_, _) =>
        {
            try { dialog.Close(owner.SplitSentence(entry.Id, text.CaretIndex)[0]); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException) { message.Text = error.Message; }
        };
        if (await dialog.ShowDialog<SentenceOutlineEntry?>(this) is { } first)
            PublishSentenceLayoutChange("已拆分 OCR 条目", first);
    }

    private async void UndoLayoutClicked(object? sender, RoutedEventArgs e)
    {
        if (!CanEditLayout || session is not { HasLayoutEdits: true } owner)
            return;
        var undo = new Button { Content = "撤销", Classes = { "primary" } };
        var cancel = new Button { Content = "取消" };
        Window dialog = MakeDialog("撤销最近一次重组", new TextBlock
        {
            Text = "将恢复重组前的条目。对新条目作出的修改会一并撤销。", TextWrapping = TextWrapping.Wrap
        }, cancel, undo);
        cancel.Click += (_, _) => dialog.Close(false);
        undo.Click += (_, _) => dialog.Close(true);
        if (await dialog.ShowDialog<bool>(this) && ReferenceEquals(session, owner) && owner.UndoSentenceLayout())
        {
            ClearSentenceSelection();
            PublishSentenceLayoutChange("已撤销 OCR 重组");
        }
    }

    private bool HasPendingSentenceDraft(string id) => sentenceDrafts.Keys.Any(key => key.Id == id);

    private void PublishSentenceLayoutChange(string status, SentenceOutlineEntry? entry = null)
    {
        outlineDirty = true;
        InvalidatePageNavigator();
        if (entry is not null)
            SelectSentence(entry, expand: true);
        else
            RefreshSentenceOutline();
        SetControls();
        StatusText.Text = status;
    }

    private sealed class SplitPositionObserver(Action<int> update) : IObserver<int>
    {
        public void OnNext(int value) => update(value);
        public void OnError(Exception error) { }
        public void OnCompleted() { }
    }
}
