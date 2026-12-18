using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private CancellationTokenSource? runningBatchTranslation;
    private sealed record BatchPlan(BatchTranslationRequest Request, IReadOnlyList<BatchTranslationItem> Items);

    private async Task ShowBatchTranslation(DocumentSession owner)
    {
        if (await PickBatchPlan(owner) is not { } plan || !ReferenceEquals(session, owner) || closing)
            return;
        AiProvider[] providers = ActiveProviders();
        if (providers.Length == 0)
        {
            var back = new Button { Content = Ui.Text("取消"), IsCancel = true };
            var configure = new Button { Content = Ui.Text("配置 AI 服务"), Classes = { "primary" }, IsDefault = true };
            var prompt = MakeDialog(Ui.Text("AI 服务"), new TextBlock
            {
                Text = Ui.Text("请先在设置中配置 AI 服务。"), TextWrapping = TextWrapping.Wrap
            }, back, configure);
            back.Click += (_, _) => prompt.Close(false);
            configure.Click += (_, _) => prompt.Close(true);
            if (await prompt.ShowDialog<bool>(this))
                await ShowSettings(window => window.FocusProviderSettings());
            return;
        }
        await RunBatchTranslation(owner, providers, plan.Items, plan.Request, new BatchTranslationQueue());
    }

    private Task<BatchPlan?> PickBatchPlan(DocumentSession owner)
    {
        var range = new ComboBox
        {
            ItemsSource = new[] { Ui.Text("当前页"), Ui.Text("全部页面"), Ui.Text("自定义页码") },
            SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(range, Ui.Text("页码或页码范围"));
        var pages = new TextBox { PlaceholderText = Ui.Text("如 1-5, 8"), IsVisible = false };
        AutomationProperties.SetName(pages, Ui.Text("自定义页码"));
        var effortRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10 };
        var effortPicker = new ComboBox
        {
            ItemsSource = new[] { Ui.Text("关闭"), Ui.Text("低"), Ui.Text("高"), Ui.Text("最高") },
            SelectedIndex = (int)settings.ThinkingEffortFor(AssistantTask.Translation),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(effortPicker, Ui.Text("思考强度"));
        effortRow.Children.Add(new TextBlock { Text = Ui.Text("思考强度"), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        Grid.SetColumn(effortPicker, 1);
        effortRow.Children.Add(effortPicker);
        var unconfirmed = new CheckBox { Content = Ui.Text("包含未确认原文的句子"), IsChecked = false };
        var overwrite = new CheckBox { Content = Ui.Text("覆盖已有草稿"), IsChecked = false };
        var preview = new TextBlock { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var body = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = Ui.Format($"目标语言：{settings.AssistantTargetLanguage}"), TextWrapping = TextWrapping.Wrap },
                range, pages, effortRow, unconfirmed, overwrite, preview,
                new TextBlock
                {
                    Text = Ui.Text("将向 AI 服务发送原文、前文译文上下文和相关术语，只写入纯译文草稿，需逐句确认。"),
                    TextWrapping = TextWrapping.Wrap, Foreground = MutedText, FontSize = 12
                }
            }
        };
        var cancel = new Button { Content = Ui.Text("取消"), IsCancel = true };
        var start = new Button { Content = Ui.Text("开始生成"), Classes = { "primary" }, IsDefault = true };
        var dialog = MakeDialog(Ui.Text("批量预翻译（草稿）"), body, cancel, start);
        BatchPlan? prepared = null;
        CancellationTokenSource? counting = null;
        Task? collection = null;
        range.SelectionChanged += UpdatePreview;
        pages.TextChanging += UpdatePreview;
        effortPicker.SelectionChanged += UpdatePreview;
        unconfirmed.IsCheckedChanged += UpdatePreview;
        overwrite.IsCheckedChanged += UpdatePreview;
        cancel.Click += (_, _) => dialog.Close();
        start.Click += (_, _) => dialog.Close(prepared);
        dialog.Closed += (_, _) => counting?.Cancel();
        dialog.Opened += UpdatePreview;
        return dialog.ShowDialog<BatchPlan?>(this);

        async void UpdatePreview(object? sender, EventArgs args)
        {
            counting?.Cancel();
            prepared = null;
            start.IsEnabled = false;
            pages.IsVisible = range.SelectedIndex == 2;
            string? spec = range.SelectedIndex switch { 0 => (CurrentPage + 1).ToString(), 1 => null, _ => pages.Text };
            preview.Foreground = App.Brush("ReaderError");
            if (pages.IsVisible && string.IsNullOrWhiteSpace(spec))
            {
                preview.Text = Ui.Text("请输入自定义页码。");
                return;
            }
            if (!PageRangeParser.TryParse(spec, owner.Document.PageCount, out var selected, out _))
            {
                preview.Text = Ui.Format($"页码无效，请输入 1 到 {owner.Document.PageCount} 之间的页码或范围。");
                return;
            }

            var selectedEffort = (AssistantThinkingEffort)Math.Clamp(effortPicker.SelectedIndex, 0, 3);
            var request = new BatchTranslationRequest(settings.AssistantTargetLanguage, settings.AssistantTranslationInstructions,
                selectedEffort, settings.UseGlossaryInTranslation, selected,
                unconfirmed.IsChecked == true, overwrite.IsChecked == true);
            using var job = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime);
            counting = job;
            preview.Foreground = MutedText;
            preview.Text = Ui.Text("正在统计…");
            try
            {
                if (sender == pages)
                    await Task.Delay(150, job.Token);
                // CollectCandidates builds context and glossary entries for the whole selection.
                // Only the latest preview should start after an in-flight collection finishes.
                if (collection is not null)
                    await collection.WaitAsync(job.Token);
                job.Token.ThrowIfCancellationRequested();
                var pending = Task.Run(() =>
                {
                    var matched = BatchTranslationQueue.CollectCandidates(owner, request);
                    int skippedUnconfirmed = request.IncludeUnconfirmedOriginals
                        ? 0
                        : BatchTranslationQueue.CollectCandidates(owner, request with { IncludeUnconfirmedOriginals = true }).Count - matched.Count;
                    return (matched, Math.Max(0, skippedUnconfirmed));
                });
                collection = pending;
                var (items, skippedUnconfirmedCount) = await pending;
                if (job.IsCancellationRequested)
                    return;
                if (sentenceDrafts.Count != 0)
                    items = items.Where(item => !HasPendingOriginal(item.Entry)).ToArray();
                prepared = new BatchPlan(request, items);
                preview.Foreground = App.Brush("ReaderAccent");
                preview.Text = skippedUnconfirmedCount > 0
                    ? Ui.Format($"预计生成 {items.Count} 条译文草稿（另有 {skippedUnconfirmedCount} 句因原文未确认已跳过）")
                    : Ui.Format($"预计生成 {items.Count} 条译文草稿");
                start.IsEnabled = items.Count > 0;
            }
            catch (OperationCanceledException) when (job.IsCancellationRequested) { }
            finally
            {
                if (counting == job)
                    counting = null;
            }
        }
    }

    private void CancelBatchTranslationClicked(object? sender, RoutedEventArgs e)
    {
        CancelBatchTranslationButton.IsEnabled = false;
        runningBatchTranslation?.Cancel();
    }

    internal async Task RunBatchTranslation(DocumentSession owner, IReadOnlyList<AiProvider> providers,
        IReadOnlyList<BatchTranslationItem> items, BatchTranslationRequest request, BatchTranslationQueue queue)
    {
        using var job = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime, runtimeLifetime.Token);
        runningBatchTranslation = job;
        var batchUndoId = Guid.NewGuid();
        int skipped = 0;
        BatchTranslationProgressBar.Maximum = items.Count;
        CancelBatchTranslationButton.IsEnabled = true;
        SetControls();
        ShowProgress(0);
        var progress = new Progress<BatchTranslationProgress>(value => ShowProgress(value.Completed));
        try
        {
            var summary = await queue.RunAsync(providers, items, request, ApplyDraft, progress, job.Token);
            if (!ReferenceEquals(session, owner) || closing)
                return;
            int generated = summary.Succeeded - skipped;
            StatusText.Text = summary.Canceled || job.IsCancellationRequested
                ? Ui.Format($"批量预翻译已停止，已保留 {generated} 条草稿")
                : summary.Failed == 0 ? Ui.Format($"已生成 {generated} 条译文草稿")
                : Ui.Format($"已生成 {generated} 条译文草稿，失败 {summary.Failed} 条");
            if (skipped > 0)
                StatusText.Text += " " + Ui.Format($"另有 {skipped} 句因内容变更已跳过。");
            if (summary.FirstError is { } error)
                ReportProviderFailure(Ui.Format($"批量预翻译失败。{error}"));
        }
        finally
        {
            runningBatchTranslation = null;
            if (!closing)
                SetControls();
        }

        void ShowProgress(int completed)
        {
            if (runningBatchTranslation != job || job.IsCancellationRequested || !ReferenceEquals(session, owner) || closing)
                return;
            BatchTranslationProgressBar.Value = completed;
            StatusText.Text = Ui.Format($"正在生成译文草稿（{completed}/{items.Count}）");
        }

        void ApplyDraft(BatchTranslationItem item, string draft) => Dispatcher.UIThread.Invoke(() =>
        {
            job.Token.ThrowIfCancellationRequested();
            // The reader stays editable while the provider is processing the original snapshot.
            var page = CurrentOutline()!.GetPage(item.Page);
            var current = page.FirstOrDefault(entry => entry.Id == item.Entry.Id);
            var edit = current is null ? null : owner.GetSentenceEdit(current);
            if (current is null || HasPendingOriginal(current) || (edit?.OriginalText ?? current.Text).Trim() != item.SourceText ||
                (!request.IncludeUnconfirmedOriginals && edit?.OriginalConfirmed != true) ||
                !string.IsNullOrWhiteSpace(edit?.Translation) ||
                (!request.OverwriteExistingDrafts && !string.IsNullOrWhiteSpace(edit?.TranslationDraft)))
            {
                skipped++;
                return;
            }
            if (!owner.SetTranslationDraft(current, draft, batchUndoId))
                return;
            if (item.Page == CurrentPage || outlineFilter.Scope != OutlineScope.Page || page.Any(entry => entry.Id == selectedSentenceId))
                RefreshOutlineDuringRecognition();
            SetControls();
        });
    }
}
