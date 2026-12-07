using Avalonia.Input;

namespace TranslateAssistant.Desktop;

internal enum ShortcutAction
{
    Open, Save, SaveAs, Settings, Previous, Next, Browse, Select, Lookup, Text, Ink, Confirm, UndoRegion, Help,
    Pages, OcrBounds, HoverTranslation, Assistant, Sync, Split, Merge,
    QuickConfirm, AssistReview, AssistTranslation, SelectContext, DeleteSentence, ReviewTag, CopyOriginal,
    ExportTranslation, ZoomIn, ZoomOut, FitPage, ToggleInspector, RecognizeDocument, ComparePage,
    UndoLayout, PiAgent, Manual, LanguageAnalysis
}

internal readonly record struct ReaderChord(Key Key, KeyModifiers Modifiers = KeyModifiers.None)
{
    public static ReaderChord None => new(Key.None);

    public bool IsBound => Key != Key.None;

    public bool Matches(KeyEventArgs args) => IsBound && args.Key == Key && args.KeyModifiers == Modifiers;
    public string Encode() => IsBound ? $"{(int)Modifiers}:{Key}" : "none";

    public static bool TryDecode(string value, out ReaderChord chord)
    {
        if (string.Equals(value, "none", StringComparison.OrdinalIgnoreCase))
        {
            chord = None;
            return true;
        }
        chord = default;
        string[] fields = value.Split(':', 2);
        if (fields.Length != 2 || !int.TryParse(fields[0], out int modifiers) ||
            !Enum.TryParse(fields[1], out Key key) || !Enum.IsDefined(key) ||
            (modifiers & ~(int)(KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift | KeyModifiers.Alt)) != 0)
            return false;
        chord = new(key, (KeyModifiers)modifiers);
        return chord.CanAssign();
    }

    public bool CanAssign() => Key is not (Key.None or Key.Tab or Key.Escape or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or
        Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) &&
        (Modifiers != KeyModifiers.None || Key is >= Key.A and <= Key.Z or >= Key.F1 and <= Key.F24 or Key.PageUp or Key.PageDown
            or Key.Delete or Key.Back) &&
        ((Modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0 || Key is not (Key.A or Key.C or Key.X or Key.V));

    public string Label => !IsBound ? "未设置" :
        ((Modifiers & KeyModifiers.Control) != 0 ? "Ctrl+" : "") +
        ((Modifiers & KeyModifiers.Meta) != 0 ? (OperatingSystem.IsMacOS() ? "⌘" : "Win+") : "") +
        ((Modifiers & KeyModifiers.Alt) != 0 ? "Alt+" : "") +
        ((Modifiers & KeyModifiers.Shift) != 0 ? "Shift+" : "") +
        (Key switch
        {
            Key.PageUp => "PgUp", Key.PageDown => "PgDn", Key.OemComma => ",", Key.OemPlus => "=", Key.OemMinus => "-",
            Key.Delete => "Del", Key.Back => "Backspace", >= Key.D0 and <= Key.D9 => Key.ToString()[1..], _ => Key.ToString()
        });
}

internal static class ReaderShortcuts
{
    private static readonly KeyModifiers Command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    public static readonly (ShortcutAction Id, string Label, ReaderChord Default)[] Actions =
    [
        (ShortcutAction.Open, "打开文件", new(Key.O, Command)),
        (ShortcutAction.Save, "保存工程", new(Key.S, Command)),
        (ShortcutAction.SaveAs, "另存为", new(Key.S, Command | KeyModifiers.Shift)),
        (ShortcutAction.Settings, "设置", new(Key.OemComma, Command)),
        (ShortcutAction.Previous, "上一页", new(Key.PageUp)),
        (ShortcutAction.Next, "下一页", new(Key.PageDown)),
        (ShortcutAction.Browse, "浏览", new(Key.V)),
        (ShortcutAction.Select, "框选 OCR", new(Key.R)),
        (ShortcutAction.Lookup, "框选查词", new(Key.D)),
        (ShortcutAction.Text, "文本批注", new(Key.T)),
        (ShortcutAction.Ink, "画笔", new(Key.P)),
        (ShortcutAction.Confirm, "确认当前原文或译文", new(Key.Enter, Command)),
        (ShortcutAction.UndoRegion, "撤销框选 OCR", new(Key.Z, Command)),
        (ShortcutAction.Help, "快捷键", new(Key.F1)),
        (ShortcutAction.Pages, "页面导航", new(Key.G)),
        (ShortcutAction.OcrBounds, "OCR 边界框", new(Key.B)),
        (ShortcutAction.HoverTranslation, "悬停译文", new(Key.H)),
        (ShortcutAction.Assistant, "AI 对话与历史", new(Key.J)),
        (ShortcutAction.Sync, "Git 同步", new(Key.Y)),
        (ShortcutAction.Split, "拆分句子", new(Key.S)),
        (ShortcutAction.Merge, "合并句子", new(Key.S, KeyModifiers.Shift)),
        (ShortcutAction.QuickConfirm, "快速确认原文和译文", new(Key.E)),
        (ShortcutAction.AssistReview, "辅助判断", new(Key.F2)),
        (ShortcutAction.AssistTranslation, "辅助翻译", new(Key.F3)),
        (ShortcutAction.SelectContext, "选择 AI 上下文", new(Key.C)),
        (ShortcutAction.DeleteSentence, "删除条目", new(Key.X)),
        (ShortcutAction.ReviewTag, "标为待复查", new(Key.W)),
        (ShortcutAction.CopyOriginal, "复制原文", new(Key.C, KeyModifiers.Shift)),
        (ShortcutAction.ExportTranslation, "导出译文", new(Key.E, Command)),
        (ShortcutAction.ZoomIn, "放大", ReaderChord.None),
        (ShortcutAction.ZoomOut, "缩小", ReaderChord.None),
        (ShortcutAction.FitPage, "适合窗口", ReaderChord.None),
        (ShortcutAction.ToggleInspector, "显示或隐藏侧栏", ReaderChord.None),
        (ShortcutAction.RecognizeDocument, "识别整份 PDF", new(Key.R, Command)),
        (ShortcutAction.ComparePage, "比对本页", new(Key.R, KeyModifiers.Shift)),
        (ShortcutAction.UndoLayout, "撤销拆分或合并", new(Key.Z, KeyModifiers.Shift)),
        (ShortcutAction.PiAgent, "Pi Agent", new(Key.A)),
        (ShortcutAction.Manual, "功能手册", new(Key.F4)),
        (ShortcutAction.LanguageAnalysis, "语言分析", new(Key.F6))
    ];

    public static ReaderChord Get(ShortcutAction action, IReadOnlyDictionary<string, string> settings) =>
        settings.TryGetValue(action.ToString(), out string? value) && ReaderChord.TryDecode(value, out ReaderChord chord)
            ? chord : Actions.First(item => item.Id == action).Default;

    public static readonly string[] GroupOrder =
        ["文件与设置", "阅读与视图", "阅读工具", "识别与显示", "句子与 AI", "导出、对话与同步", "其他"];

    public static string Group(ShortcutAction action) => action switch
    {
        ShortcutAction.Open or ShortcutAction.Save or ShortcutAction.SaveAs or ShortcutAction.Settings or
            ShortcutAction.Help or ShortcutAction.Manual => "文件与设置",
        ShortcutAction.Previous or ShortcutAction.Next or ShortcutAction.Pages or ShortcutAction.ZoomIn or
            ShortcutAction.ZoomOut or ShortcutAction.FitPage or ShortcutAction.ToggleInspector => "阅读与视图",
        ShortcutAction.Browse or ShortcutAction.Select or ShortcutAction.Lookup or ShortcutAction.Text or ShortcutAction.Ink =>
            "阅读工具",
        ShortcutAction.OcrBounds or ShortcutAction.HoverTranslation or ShortcutAction.RecognizeDocument or
            ShortcutAction.ComparePage or ShortcutAction.UndoRegion => "识别与显示",
        ShortcutAction.Confirm or ShortcutAction.QuickConfirm or ShortcutAction.Split or ShortcutAction.Merge or
            ShortcutAction.SelectContext or ShortcutAction.AssistReview or ShortcutAction.AssistTranslation or
            ShortcutAction.DeleteSentence or ShortcutAction.ReviewTag or ShortcutAction.CopyOriginal or
            ShortcutAction.UndoLayout or ShortcutAction.LanguageAnalysis => "句子与 AI",
        ShortcutAction.PiAgent or ShortcutAction.Assistant or ShortcutAction.Sync or ShortcutAction.ExportTranslation =>
            "导出、对话与同步",
        _ => "其他"
    };
}
