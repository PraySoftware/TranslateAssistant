using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Media;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private readonly HashSet<string> mergeSentenceIds = new(StringComparer.Ordinal);
    private bool selectingSentenceMerge;

    private bool CanEditLayout => session is not null && !busyWithFile && !closing && runningOcr is null;

    private bool HasMultiSelection => selectingSentenceMerge || mergeSentenceIds.Count > 0;

    private void UpdateSentenceLayoutControls()
    {
        bool showMergeBar = selectingSentenceMerge || mergeSentenceIds.Count >= 2;
        MergeSentenceButton.IsVisible = showMergeBar;
        MergeSentenceButton.IsEnabled = CanEditLayout && mergeSentenceIds.Count >= 2;
        MergeSentenceButton.Content = Ui.Format($"合并所选 · {mergeSentenceIds.Count} 句");
        MergeSentenceButton.Classes.Set("primary", mergeSentenceIds.Count >= 2);
        DeleteSelectionButton.IsVisible = mergeSentenceIds.Count > 0;
        DeleteSelectionButton.IsEnabled = CanEditLayout;
        CancelMergeButton.IsVisible = HasMultiSelection;
        UndoLayoutButton.IsVisible = !showMergeBar && session?.HasLayoutEdits == true;
        UndoLayoutButton.IsEnabled = CanEditLayout;
    }

    private void DeleteSelectionClicked(object? sender, RoutedEventArgs e) => DeleteSelectedSentences();
    private void MergeSentenceClicked(object? sender, RoutedEventArgs e) => BeginMergeSelectedSentence();
    private void CancelMergeClicked(object? sender, RoutedEventArgs e)
    {
        ResetMergeSelection();
        StatusText.Text = Ui.Text("已清空多选");
        RefreshSentenceOutline();
    }

    private void ResetMergeSelection()
    {
        selectingSentenceMerge = false;
        mergeSentenceIds.Clear();
    }

    private void ToggleMergeSentence(SentenceOutlineEntry entry, bool seedWithActive = false)
    {
        if (!CanEditLayout)
            return;
        if (seedWithActive && mergeSentenceIds.Count == 0 && selectedSentenceId is { } current && current != entry.Id)
            mergeSentenceIds.Add(current);
        if (!mergeSentenceIds.Remove(entry.Id))
            mergeSentenceIds.Add(entry.Id);
        if (mergeSentenceIds.Count > 0 && !mergeSentenceIds.Contains(selectedSentenceId ?? ""))
        {
            selectedSentenceId = mergeSentenceIds.First();
            sentenceExpanded = false;
        }
        if (mergeSentenceIds.Count > 0)
            StatusText.Text = Ui.Format($"已多选 {mergeSentenceIds.Count} 句");
        else
        {
            ClearSentenceSelection();
            StatusText.Text = Ui.Text("已清空多选");
        }
        RefreshSentenceOutline();
    }

    private void SelectSentencesInArea(PageRect area, Avalonia.Input.KeyModifiers modifiers)
    {
        if (!CanEditLayout || CurrentOutline() is not { } outline)
            return;
        int page = CurrentPage;
        SentenceOutlineEntry[] hits =
        [
            .. outline.Entries.Where(entry => entry.Locations.Any(location =>
                location.Page == page && location.Regions.Any(quad => quad.Bounds.Intersect(area).Area > 0)))
        ];
        if (hits.Length == 0)
            return;

        bool additive = HasCommandModifier(modifiers) || modifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift) || selectingSentenceMerge;
        if (!additive)
        {
            if (hits.Length == 1)
            {
                ResetMergeSelection();
                SelectSentence(hits[0], expand: true);
                return;
            }
            mergeSentenceIds.Clear();
        }
        else if (mergeSentenceIds.Count == 0 && selectedSentenceId is { } active)
        {
            mergeSentenceIds.Add(active);
        }

        foreach (SentenceOutlineEntry hit in hits)
            mergeSentenceIds.Add(hit.Id);

        if (mergeSentenceIds.Count >= 2)
        {
            selectedSentenceId = hits[0].Id;
            sentenceExpanded = false;
            StatusText.Text = Ui.Format($"已多选 {mergeSentenceIds.Count} 句");
            RefreshSentenceOutline();
        }
        else if (hits.Length == 1)
        {
            SelectSentence(hits[0], expand: true);
        }
    }

    private void MergeSpecificSentences(IReadOnlyCollection<string> ids)
    {
        if (!CanEditLayout || session is not { } owner || ids.Count < 2)
            return;
        if (ids.Any(HasPendingSentenceDraft))
        {
            StatusText.Text = Ui.Text("请先确认待合并条目中编辑过的原文或译文");
            return;
        }
        try
        {
            SentenceOutlineEntry merged = owner.MergeSentences(ids);
            ResetMergeSelection();
            PublishSentenceLayoutChange(Ui.Format($"已合并 {ids.Count} 条 OCR 句子"), merged);
        }
        catch (InvalidOperationException error) { StatusText.Text = error.Message; }
    }

    private void BeginMergeSelectedSentence()
    {
        if (!CanEditLayout || session is not { } owner)
            return;
        if (mergeSentenceIds.Count >= 2)
        {
            MergeSpecificSentences([.. mergeSentenceIds]);
            return;
        }
        if (!selectingSentenceMerge)
        {
            selectingAssistantContext = false;
            SetTool(PageTool.Browse);
            selectingSentenceMerge = true;
            if (selectedSentenceId is { } id)
                mergeSentenceIds.Add(id);
            StatusText.Text = Ui.Text("在 PDF 或大纲中点选任意需要合并的句子（支持非相邻），选完按 Enter 或右键合并");
            RefreshSentenceOutline();
        }
    }

    private async Task ShowSplitSelectedSentence()
    {
        if (!CanEditLayout || selectingSentenceMerge || session is not { } owner ||
            CurrentOutline()?.Entries.FirstOrDefault(entry => entry.Id == selectedSentenceId) is not { } entry)
            return;
        if (HasPendingSentenceDraft(entry.Id))
        {
            StatusText.Text = Ui.Text("请先确认编辑过的原文或译文");
            return;
        }
        if (owner.GetSentenceEdit(entry) is not { OriginalConfirmed: true } confirmed)
        {
            StatusText.Text = Ui.Text("请先确认原文，再拆分句子。");
            return;
        }
        string original = confirmed.OriginalText ?? entry.Text;
        var text = new TextBox { Text = original, IsReadOnly = true, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MaxHeight = 165, Classes = { "outlineInput" } };
        var split = new Button { Content = Ui.Text("在光标处拆分"), Classes = { "primary" } };
        var splitAtPeriods = new Button
        {
            Content = Ui.Text("按句号拆分"),
            IsEnabled = SentenceLayoutEdit.CanSplitAtPeriods(original)
        };
        var splitByRegex = new Button { Content = Ui.Text("正则分割…") };
        var cancel = new Button { Content = Ui.Text("取消") };
        var form = new StackPanel { Spacing = 7, Children =
        {
            new TextBlock { Text = Ui.Text("将光标放在两段文字之间，或一次按句号拆分。"), TextWrapping = TextWrapping.Wrap },
            text
        } };
        if (confirmed.Translation is { Length: > 0 })
            form.Children.Add(new TextBlock { Text = Ui.Text("撤销拆分可恢复原条目和整句译文。"),
                TextWrapping = TextWrapping.Wrap, Foreground = MutedText });
        var message = new TextBlock { Foreground = OutlineDifference, TextWrapping = TextWrapping.Wrap };
        form.Children.Add(message);
        Window dialog = MakeDialog(Ui.Text("拆分 OCR 条目"), form, cancel, splitByRegex, splitAtPeriods, split);
        dialog.Width = 550;
        cancel.Click += (_, _) => dialog.Close();
        text.GetObservable(TextBox.CaretIndexProperty).Subscribe(new SplitPositionObserver(index =>
            split.IsEnabled = index > 0 && index < original.Length));
        dialog.Opened += (_, _) => text.Focus();
        split.Click += (_, _) => Apply(() => owner.SplitSentence(entry.Id, text.CaretIndex));
        splitAtPeriods.Click += (_, _) => Apply(() => owner.SplitSentenceAtPeriods(entry.Id));
        splitByRegex.Click += async (_, _) =>
        {
            if (await ShowRegexSplitDialog(dialog, owner, entry, original) is { } result)
                dialog.Close(result);
        };
        if (await dialog.ShowDialog<SentenceOutlineEntry?>(this) is { } first)
            PublishSentenceLayoutChange(Ui.Text("已拆分 OCR 条目"), first);

        void Apply(Func<IReadOnlyList<SentenceOutlineEntry>> performSplit)
        {
            try { dialog.Close(performSplit()[0]); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException) { message.Text = Ui.Text(error.Message); }
        }
    }

    private async Task<SentenceOutlineEntry?> ShowRegexSplitDialog(Window parent, DocumentSession owner,
        SentenceOutlineEntry entry, string original)
    {
        const string example = "(?<=[。！？])";
        var pattern = new TextBox { PlaceholderText = example, FontFamily = new("monospace, $Default"), Classes = { "outlineInput" } };
        AutomationProperties.SetName(pattern, Ui.Text("正则表达式"));
        var keepSeparator = new CheckBox { Content = Ui.Text("保留分隔符"), IsChecked = true };
        var status = new TextBlock { Text = Ui.Text("请输入正则表达式。"), TextWrapping = TextWrapping.Wrap, Foreground = MutedText };
        var preview = new ListBox
        {
            Height = 180,
            ItemTemplate = new FuncDataTemplate<string>((part, _) => new TextBlock
            {
                Text = part, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 3)
            })
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(preview, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(preview, Ui.Text("分割预览"));
        var cancel = new Button { Content = Ui.Text("取消") };
        var apply = new Button { Content = Ui.Text("应用分割"), Classes = { "primary" }, IsEnabled = false };
        Window dialog = MakeDialog(Ui.Text("正则分割"), new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = Ui.Text("正则表达式"), FontWeight = FontWeight.SemiBold },
                pattern,
                keepSeparator,
                new TextBlock
                {
                    Text = Ui.Text("保留时，匹配内容放在上一段末尾。零宽匹配直接标记切分位置。"),
                    TextWrapping = TextWrapping.Wrap, Foreground = MutedText
                },
                status,
                preview
            }
        }, cancel, apply);
        dialog.Width = 510;

        SentenceRegexSplit? prepared = null;
        CancellationTokenSource? activePreview = null;
        pattern.TextChanged += UpdatePreview;
        keepSeparator.IsCheckedChanged += UpdatePreview;
        dialog.Opened += (_, _) => pattern.Focus();
        dialog.Closed += (_, _) => activePreview?.Cancel();
        cancel.Click += (_, _) => dialog.Close();
        apply.Click += (_, _) =>
        {
            if (prepared is null)
                return;
            try { dialog.Close(owner.SplitSentenceByRegex(entry.Id, prepared)[0]); }
            catch (InvalidOperationException error) { ShowStatus(Ui.Text(error.Message), isError: true); }
        };
        return await dialog.ShowDialog<SentenceOutlineEntry?>(parent);

        async void UpdatePreview(object? sender, RoutedEventArgs args)
        {
            activePreview?.Cancel();
            prepared = null;
            apply.IsEnabled = false;
            preview.ItemsSource = null;
            if (pattern.Text is not { Length: > 0 } expression)
            {
                ShowStatus(Ui.Text("请输入正则表达式。"));
                return;
            }
            bool keep = keepSeparator.IsChecked == true;
            using var job = new CancellationTokenSource();
            activePreview = job;
            ShowStatus(Ui.Text("正在生成分割预览…"));
            try
            {
                await Task.Delay(180, job.Token);
                var result = await Task.Run(() => SentenceRegexSplit.Create(original, expression, keep), job.Token);
                if (job.IsCancellationRequested)
                    return;
                prepared = result;
                preview.ItemsSource = result.Parts;
                ShowStatus(Ui.Format($"分割预览 · {result.Parts.Count} 段"));
                apply.IsEnabled = true;
            }
            catch (OperationCanceledException) when (job.IsCancellationRequested) { }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            {
                if (!job.IsCancellationRequested)
                {
                    string detail = error.InnerException is System.Text.RegularExpressions.RegexParseException syntax
                        ? $" {syntax.Message}" : "";
                    ShowStatus(Ui.Text(error.Message) + detail, isError: true);
                }
            }
            finally
            {
                if (ReferenceEquals(activePreview, job))
                    activePreview = null;
            }
        }

        void ShowStatus(string message, bool isError = false)
        {
            status.Text = message;
            status.Foreground = isError ? OutlineDifference : MutedText;
        }
    }

    private async void UndoLayoutClicked(object? sender, RoutedEventArgs e)
    {
        if (!CanEditLayout || session is not { HasLayoutEdits: true } owner)
            return;
        var undo = new Button { Content = Ui.Text("撤销"), Classes = { "primary" } };
        var cancel = new Button { Content = Ui.Text("取消") };
        Window dialog = MakeDialog(Ui.Text("撤销最近一次重组"), new TextBlock
        {
            Text = Ui.Text("将恢复重组前的条目。对新条目作出的修改会一并撤销。"), TextWrapping = TextWrapping.Wrap
        }, cancel, undo);
        cancel.Click += (_, _) => dialog.Close(false);
        undo.Click += (_, _) => dialog.Close(true);
        if (await dialog.ShowDialog<bool>(this) && ReferenceEquals(session, owner) && owner.UndoSentenceLayout())
        {
            ClearSentenceSelection();
            PublishSentenceLayoutChange(Ui.Text("已撤销 OCR 重组"));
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
