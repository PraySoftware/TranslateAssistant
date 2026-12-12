using ProEdit.Editing;
using ProEdit.Layout;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Desktop.Typesetting;

internal sealed partial class WordEditor
{
    private AppSettings? preferences;

    public void ApplyPreferences(AppSettings settings, AppSettings? prior = null)
    {
        preferences = settings;
        if (view.TryGetService<IEditorViewOptionsService>(out var options))
        {
            if (prior?.WordRuler != settings.WordRuler) options.ShowRuler = settings.WordRuler;
            if (prior?.WordGrid != settings.WordGrid) options.ShowGridlines = settings.WordGrid;
            if (prior?.WordMarks != settings.WordMarks) options.ShowInvisibles = settings.WordMarks;
            if (prior?.WordNavigation != settings.WordNavigation) options.ShowNavigationPane = settings.WordNavigation;
            if (prior?.WordHorizontal != settings.WordHorizontal)
                options.PageMovement = settings.WordHorizontal ? PageFlowDirection.Horizontal : PageFlowDirection.Vertical;
        }
        if (view.TryGetService<IProofingToggleService>(out var proof) &&
            (prior?.WordSpell != settings.WordSpell || prior?.WordGrammar != settings.WordGrammar || prior?.WordStyle != settings.WordStyle))
        {
            proof.SetSpellingEnabled(settings.WordSpell);
            proof.SetGrammarEnabled(settings.WordGrammar);
            proof.SetStyleEnabled(settings.WordStyle);
            proof.SetEnabled(settings.WordSpell || settings.WordGrammar || settings.WordStyle);
        }
        if (prior?.WordFitWidth != settings.WordFitWidth) FitWidth(settings.WordFitWidth);
    }
}
