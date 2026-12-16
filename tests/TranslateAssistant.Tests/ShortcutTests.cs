using Avalonia.Input;
using TranslateAssistant.Desktop;

namespace TranslateAssistant.Tests;

public sealed class ShortcutTests
{
    [Fact]
    public void ProjectUndoKeepsThePreviousOcrUndoBinding()
    {
        var custom = new ReaderChord(Key.F8);
        var overrides = new Dictionary<string, string> { ["UndoRegion"] = custom.Encode() };
        Assert.Equal(custom, ReaderShortcuts.Get(ShortcutAction.UndoProject, overrides));
        overrides[nameof(ShortcutAction.UndoProject)] = ReaderChord.None.Encode();
        Assert.False(ReaderShortcuts.Get(ShortcutAction.UndoProject, overrides).IsBound);
    }

    private static readonly Dictionary<string, string> NoOverrides = new(StringComparer.Ordinal);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryActionHasADistinctDefaultShortcutWithinItsWorkspace(bool typesetting)
    {
        (ShortcutAction Id, string Label, ReaderChord Default)[] actions = ReaderShortcuts.Actions;

        Assert.Equal(Enum.GetValues<ShortcutAction>().Order().ToArray(), actions.Select(item => item.Id).Order().ToArray());
        ReaderChord[] bound = [.. actions.Where(item => ReaderShortcuts.InWorkspace(item.Id, typesetting)).Select(item => item.Default).Where(chord => chord.IsBound)];
        Assert.Equal(bound.Length, bound.Distinct().Count());
        Assert.True(bound.Length >= (typesetting ? 20 : 30));
        Assert.All(actions, item => Assert.False(string.IsNullOrWhiteSpace(item.Label)));
    }

    [Fact]
    public void LayoutAndReaderCanShareAKeyButCannotOverrideCommonCommands()
    {
        var overrides = new Dictionary<string, string>
        {
            [nameof(ShortcutAction.WordPicture)] = new ReaderChord(Key.F6).Encode(),
            [nameof(ShortcutAction.WordOutline)] = ReaderChord.None.Encode()
        };
        Assert.Null(ReaderShortcuts.Conflict(overrides));
        overrides[nameof(ShortcutAction.Save)] = new ReaderChord(Key.F23).Encode();
        Assert.Null(ReaderShortcuts.Conflict(overrides));
        overrides[nameof(ShortcutAction.WordText)] = new ReaderChord(Key.F23).Encode();
        Assert.Equal(new ReaderChord(Key.F23), ReaderShortcuts.Conflict(overrides)?.Key);
        Assert.False(ReaderShortcuts.SafeForEditor(new ReaderChord(Key.B)));
        Assert.False(ReaderShortcuts.SafeForEditor(new ReaderChord(Key.B, KeyModifiers.Shift)));
        Assert.All(ReaderShortcuts.Actions.Where(item => ReaderShortcuts.InWorkspace(item.Id, true)),
            item => Assert.True(ReaderShortcuts.SafeForEditor(item.Default)));
    }

    [Fact]
    public void SentenceActionsStayOneHanded()
    {
        ShortcutAction[] oneHanded =
        [
            ShortcutAction.QuickConfirm, ShortcutAction.AssistReview, ShortcutAction.AssistTranslation,
            ShortcutAction.SelectContext, ShortcutAction.DeleteSentence, ShortcutAction.ReviewTag,
            ShortcutAction.CopyOriginal, ShortcutAction.Split, ShortcutAction.Merge, ShortcutAction.UndoLayout,
            ShortcutAction.LanguageAnalysis
        ];
        Assert.All(oneHanded, action =>
        {
            ReaderChord chord = ReaderShortcuts.Get(action, NoOverrides);
            Assert.True(chord.IsBound);
            Assert.Equal(KeyModifiers.None, chord.Modifiers & (KeyModifiers.Control | KeyModifiers.Meta));
        });
        Assert.All(ReaderShortcuts.Actions.Where(item => ReaderShortcuts.InWorkspace(item.Id, false)), item =>
        {
            ReaderChord chord = item.Default;
            bool multiModifier = (chord.Modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0 &&
                (chord.Modifiers & (KeyModifiers.Shift | KeyModifiers.Alt)) != 0;
            Assert.False(multiModifier && item.Id is not (ShortcutAction.SaveAs or ShortcutAction.ConfirmAndNext), item.Id.ToString());
        });
    }

    [Fact]
    public void UnboundShortcutRoundTripsThroughSettings()
    {
        Assert.False(ReaderChord.None.IsBound);
        Assert.Equal("未设置", ReaderChord.None.Label);
        Assert.Equal("none", ReaderChord.None.Encode());
        Assert.True(ReaderChord.TryDecode("none", out ReaderChord decoded));
        Assert.Equal(ReaderChord.None, decoded);
    }

    [Fact]
    public void EveryActionBelongsToADisplayedGroup()
    {
        Assert.All(Enum.GetValues<ShortcutAction>(), action =>
            Assert.Contains(ReaderShortcuts.Group(action), ReaderShortcuts.GroupOrder));
    }

    [Fact]
    public void DefaultShortcutsSurviveSettingsEncoding()
    {
        foreach (var (action, _, chord) in ReaderShortcuts.Actions)
        {
            Assert.True(ReaderChord.TryDecode(chord.Encode(), out ReaderChord decoded), action.ToString());
            Assert.Equal(chord, decoded);
        }
    }

    [Fact]
    public void SettingsOverrideReplacesTheDefault()
    {
        var overrides = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [nameof(ShortcutAction.AssistReview)] = new ReaderChord(Key.F4).Encode()
        };

        Assert.Equal(new ReaderChord(Key.F4), ReaderShortcuts.Get(ShortcutAction.AssistReview, overrides));
        Assert.Equal(ReaderShortcuts.Actions.First(item => item.Id == ShortcutAction.AssistTranslation).Default,
            ReaderShortcuts.Get(ShortcutAction.AssistTranslation, overrides));
        Assert.Equal(ReaderShortcuts.Actions.First(item => item.Id == ShortcutAction.AssistReview).Default,
            ReaderShortcuts.Get(ShortcutAction.AssistReview, NoOverrides));
    }

    [Fact]
    public void PlainDeleteCanBeAssignedForSentenceDeletion()
    {
        Assert.True(new ReaderChord(Key.Delete).CanAssign());
        Assert.False(new ReaderChord(Key.Escape).CanAssign());
        Assert.False(new ReaderChord(Key.A, KeyModifiers.Control).CanAssign());
    }
}
