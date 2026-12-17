using Avalonia.Controls;
using Avalonia.Interactivity;
using TranslateAssistant.Core.Analysis;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Dictionary;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Platform;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private AnalysisWindow? analysisWindow;
    private TerminologyWindow? terminologyWindow;
    private LexiconPackProvider? analysisDictionaries;

    private void TerminologyClicked(object? sender, RoutedEventArgs e) => OpenTerminologyWorkbench();

    internal void OpenTerminologyWorkbench(AnalysisLanguage? preferredSource = null, string? preferredTarget = null, string? prefillSource = null)
    {
        if (session is not { } owner || busyWithFile || closing)
            return;
        AnalysisLanguage sourceLang = preferredSource ?? (settings.KoreanOcr ? AnalysisLanguage.Korean : AnalysisLanguage.Chinese);
        string targetCode = preferredTarget ?? TargetAnalysisLanguage().Code();
        if (terminologyWindow is { IsVisible: true } existing)
        {
            existing.Activate();
            if (!string.IsNullOrWhiteSpace(prefillSource))
                existing.PrefillQuickTerm(prefillSource);
            return;
        }
        var window = new TerminologyWindow(owner, sourceLang, targetCode, CreateCjkNlpSegmenter, ActiveProviders,
            () => settings.TerminologyThinkingEffort,
            (page, sentenceId) => _ = NavigateToTermOccurrence(page, sentenceId),
            SetControls);
        terminologyWindow = window;
        ConnectProjectUndo(window);
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(terminologyWindow, window))
                terminologyWindow = null;
        };
        window.Show(this);
        window.Activate();
        if (!string.IsNullOrWhiteSpace(prefillSource))
            window.PrefillQuickTerm(prefillSource);
    }

    private async Task NavigateToTermOccurrence(int page, string? sentenceId)
    {
        if (session is not { } owner || busyWithFile || closing)
            return;
        if (!string.IsNullOrWhiteSpace(sentenceId))
        {
            var entry = owner.CreateSentenceOutline().GetPage(page)
                .FirstOrDefault(item => string.Equals(item.Id, sentenceId, StringComparison.Ordinal));
            if (entry is not null)
            {
                await NavigateSentence(entry, page, expand: true);
                Activate();
                return;
            }
        }
        await GoTo(page);
        Activate();
    }

    private AnalysisLanguage TargetAnalysisLanguage() =>
        AnalysisLanguages.FromCode(DocumentSession.ResolveTargetLanguageCode(settings.AssistantTargetLanguage));

    private void OpenLanguageAnalysis(SentenceOutlineEntry? entry = null)
    {
        if (session is not { } owner || busyWithFile || closing)
            return;
        entry ??= SelectedEntry();
        if (entry is null)
        {
            StatusText.Text = Ui.Text("请先选中要分析的句子。");
            return;
        }

        AgentProjectSnapshot snapshot;
        try
        {
            snapshot = owner.CreateAgentSnapshot();
        }
        catch (Exception error)
        {
            StatusText.Text = Ui.Text("无法读取当前工程：") + error.Message;
            return;
        }
        AgentSentence? sentence = snapshot.Sentences.FirstOrDefault(item => item.Id == entry.Id);
        if (sentence is null)
        {
            StatusText.Text = Ui.Text("这句话已经变化或被删除，请重新选择。");
            return;
        }

        AnalysisLanguage language = AnalysisLanguages.Detect(sentence.Original, settings.KoreanOcr);
        AnalysisLanguage targetLanguage = TargetAnalysisLanguage();
        analysisDictionaries ??= new LexiconPackProvider(InstalledFiles.ResourceDirectory("dictionaries"));
        if (analysisWindow is { IsVisible: true } prior)
            prior.Close();
        var window = new AnalysisWindow(owner, entry.Id, language, targetLanguage, ActiveProviders,
            analysisDictionaries, query => _ = ShowDictionaryQuery(query), CreateCjkNlpSegmenter(),
            (src, tgt) => OpenTerminologyWorkbench(src, tgt), settings.UseGlossaryInAnalysis);
        analysisWindow = window;
        ConnectProjectUndo(window);
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(analysisWindow, window))
                analysisWindow = null;
        };
        window.Show(this);
        window.Activate();
    }

    private CjkNlpSegmenter CreateCjkNlpSegmenter()
    {
        string script = Path.Combine(InstalledFiles.ResourceDirectory("ocr"), "cjk_nlp_worker.py");
        return new CjkNlpSegmenter(token =>
            Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => EnsureRuntimeInstaller(token)),
            script, ocrDiagnostics);
    }
}
