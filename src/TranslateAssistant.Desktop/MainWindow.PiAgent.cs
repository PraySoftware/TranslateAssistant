using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private void OpenPiAgent(DocumentSession owner, AssistantConversation? existing)
    {
        if (!ReferenceEquals(session, owner) || busyWithFile || closing)
            return;
        AssistantConversation conversation = existing ?? AssistantConversation.Start("", AssistantTask.Agent, "", "", "",
            settings.AssistantTargetLanguage, "Pi Agent", []);
        var window = new PiAgentWindow(owner, conversation, () => AssistantApiKey, () => ShowSettings(),
            OpenAssistantHub, SetControls, ApplyProposals);
        ShowAssistantWindow(window);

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
