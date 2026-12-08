using TranslateAssistant.Core;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private void OpenPiAgent(DocumentSession owner, AssistantConversation? existing, SentenceOutlineEntry? entry = null,
        int? page = null)
    {
        if (!ReferenceEquals(session, owner) || busyWithFile || closing)
            return;
        AssistantConversation conversation = existing ?? AssistantConversation.Start("", AssistantTask.Agent, "", "", "",
            settings.AssistantTargetLanguage, "Pi Agent", []);
        var window = new PiAgentWindow(owner, conversation, () => AssistantApiKey, () => ShowSettings(),
            OpenAssistantHub, SetControls, ApplyProposals, settings.UseGlossaryInTranslation);
        ShowAssistantWindow(window);
        if (entry is not null)
        {
            string references = string.Join("\n", ChosenAssistantContext(owner).Select(line => $"第 {line.Page} 页 · {line.Text}"));
            var comparison = ComparisonFor(entry);
            string source = owner.GetSentenceEdit(entry)?.OriginalText ?? entry.Text;
            window.AttachContextText($"第 {entry.Page + 1} 页 · 句子",
                $"原文：{source}\nPaddleOCR：{comparison.PaddleText}\nSurya：{comparison.SuryaText}" +
                (references.Length > 0 ? $"\n参考句：\n{references}" : ""));
            _ = window.AttachPageRegionsAsync("句子选区", EntryImageLocations(owner, entry));
        }
        else if (page is { } index)
            _ = window.AttachPageRegionsAsync($"第 {index + 1} 页", [new SentenceLocation(index, [PageQuad.FromRect(PageRect.FullPage)])]);

        void ApplyProposals(AgentProjectSnapshot baseline, IReadOnlyList<AgentProjectEdit> selected)
        {
            if (busyWithFile || closing || !ReferenceEquals(session, owner))
                throw new InvalidOperationException("工程正在处理，稍后可重新应用所选修改。");
            if (selected.Any(edit => HasPendingSentenceDraft(edit.Id)))
                throw new InvalidOperationException("请先确认这些条目中编辑过的原文或译文。");
            owner.ApplyAgentEdits(baseline, selected);
            PublishSentenceLayoutChange($"已应用 {selected.Count} 项 AI 修改");
        }
    }
}
