using Avalonia.Media;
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
        var config = settings.Word;
        if (prior?.Word.HarfBuzz != config.HarfBuzz) view.UseHarfBuzz = config.HarfBuzz;
        if (prior?.Word.PageCache != config.PageCache) view.UsePictureCache = config.PageCache;
        TextOptions.SetTextRenderingMode(Control, config.TextRendering switch
        {
            1 => TextRenderingMode.Antialias, 2 => TextRenderingMode.SubpixelAntialias, _ => TextRenderingMode.Unspecified
        });
        if (view.TryGetService<IEditorViewOptionsService>(out var options))
        {
            if (prior?.Word.View != config.View) options.ViewMode = (EditorViewMode)config.View;
            if (prior?.WordRuler != settings.WordRuler) options.ShowRuler = settings.WordRuler;
            if (prior?.WordGrid != settings.WordGrid) options.ShowGridlines = settings.WordGrid;
            if (prior?.WordMarks != settings.WordMarks) options.ShowInvisibles = settings.WordMarks;
            if (prior?.WordNavigation != settings.WordNavigation) options.ShowNavigationPane = settings.WordNavigation;
            if (config.View != (int)EditorViewMode.ReadMode &&
                (prior?.WordHorizontal != settings.WordHorizontal || prior?.Word.View != config.View))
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
        if (config.View != (int)EditorViewMode.ReadMode &&
            (prior?.WordFitWidth != settings.WordFitWidth || prior?.Word.Zoom != config.Zoom || prior?.Word.View != config.View))
        {
            if (settings.WordFitWidth) FitWidth(true);
            else view.ZoomToPercent(config.Zoom);
        }
    }
}
