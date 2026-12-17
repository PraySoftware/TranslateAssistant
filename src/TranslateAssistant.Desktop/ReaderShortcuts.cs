using Avalonia.Input;

namespace TranslateAssistant.Desktop;

internal enum ShortcutAction
{
    Open, Save, SaveAs, Settings, Previous, Next, Browse, Select, Lookup, Text, Ink, Confirm, ConfirmAndNext, UndoProject, Help,
    Pages, OcrBounds, HoverTranslation, Assistant, Sync, Split, Merge,
    QuickConfirm, AssistReview, AssistTranslation, SelectContext, DeleteSentence, ReviewTag, CopyOriginal,
    ExportTranslation, ZoomIn, ZoomOut, FitPage, ToggleInspector, RecognizeDocument, ComparePage,
    FindReplace, UndoLayout, PiAgent, Manual, LanguageAnalysis, Terminology, QualityCheck, SwitchWorkspace,
    WordText, WordPicture, WordOutline, WordSource, WordPrevious, WordNext, WordExpand, WordNew,
    WordPdf, WordEpub, WordPrint, WordRedo, WordBold, WordItalic, WordUnderline, WordStrike, WordLeft, WordCenter,
    WordRight, WordJustify, WordZoomIn, WordZoomOut, WordZoomReset, WordWidth, WordFields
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

    public string Label => !IsBound ? Ui.Text("未设置") :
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
        (ShortcutAction.FindReplace, Ui.Text("查找与替换"), new(Key.F, Command)),
        (ShortcutAction.Open, Ui.Text("打开文件"), new(Key.O, Command)),
        (ShortcutAction.Save, Ui.Text("保存工程或文档"), new(Key.S, Command)),
        (ShortcutAction.SaveAs, Ui.Text("另存为"), new(Key.S, Command | KeyModifiers.Shift)),
        (ShortcutAction.Settings, Ui.Text("设置"), new(Key.OemComma, Command)),
        (ShortcutAction.Previous, Ui.Text("上一页"), new(Key.PageUp)),
        (ShortcutAction.Next, Ui.Text("下一页"), new(Key.PageDown)),
        (ShortcutAction.Browse, Ui.Text("浏览"), new(Key.V)),
        (ShortcutAction.Select, Ui.Text("框选 OCR"), new(Key.R)),
        (ShortcutAction.Lookup, Ui.Text("框选查词"), new(Key.D)),
        (ShortcutAction.Text, Ui.Text("文本批注"), new(Key.T)),
        (ShortcutAction.Ink, Ui.Text("画笔"), new(Key.P)),
        (ShortcutAction.Confirm, Ui.Text("确认当前原文或译文"), new(Key.Enter, Command)),
        (ShortcutAction.ConfirmAndNext, Ui.Text("确认译文并跳至下一待译句"), new(Key.Enter, Command | KeyModifiers.Shift)),
        (ShortcutAction.UndoProject, Ui.Text("撤销"), new(Key.Z, Command)),
        (ShortcutAction.Help, Ui.Text("快捷键"), new(Key.F1)),
        (ShortcutAction.Pages, Ui.Text("页面导航"), new(Key.G)),
        (ShortcutAction.OcrBounds, Ui.Text("OCR 边界框"), new(Key.B)),
        (ShortcutAction.HoverTranslation, Ui.Text("悬停译文"), new(Key.H)),
        (ShortcutAction.Assistant, Ui.Text("AI 对话与历史"), new(Key.J)),
        (ShortcutAction.Sync, Ui.Text("Git 同步"), new(Key.Y)),
        (ShortcutAction.Split, Ui.Text("拆分句子"), new(Key.S)),
        (ShortcutAction.Merge, Ui.Text("合并句子"), new(Key.S, KeyModifiers.Shift)),
        (ShortcutAction.QuickConfirm, Ui.Text("快速确认原文和译文"), new(Key.E)),
        (ShortcutAction.AssistReview, Ui.Text("辅助判断"), new(Key.F2)),
        (ShortcutAction.AssistTranslation, Ui.Text("辅助翻译"), new(Key.F3)),
        (ShortcutAction.SelectContext, Ui.Text("选择 AI 上下文"), new(Key.C)),
        (ShortcutAction.DeleteSentence, Ui.Text("删除条目"), new(Key.X)),
        (ShortcutAction.ReviewTag, Ui.Text("标为待复查"), new(Key.W)),
        (ShortcutAction.CopyOriginal, Ui.Text("复制原文"), new(Key.C, KeyModifiers.Shift)),
        (ShortcutAction.ExportTranslation, Ui.Text("导出译文"), new(Key.E, Command)),
        (ShortcutAction.ZoomIn, Ui.Text("放大"), new(Key.OemPlus, Command)),
        (ShortcutAction.ZoomOut, Ui.Text("缩小"), new(Key.OemMinus, Command)),
        (ShortcutAction.FitPage, Ui.Text("适合窗口"), new(Key.D0, Command)),
        (ShortcutAction.ToggleInspector, Ui.Text("显示或隐藏侧栏"), ReaderChord.None),
        (ShortcutAction.RecognizeDocument, Ui.Text("识别整份 PDF"), new(Key.R, Command)),
        (ShortcutAction.ComparePage, Ui.Text("比对本页"), new(Key.R, KeyModifiers.Shift)),
        (ShortcutAction.UndoLayout, Ui.Text("撤销拆分或合并"), new(Key.Z, KeyModifiers.Shift)),
        (ShortcutAction.PiAgent, "Pi Agent", new(Key.A)),
        (ShortcutAction.Manual, Ui.Text("功能手册"), new(Key.F4)),
        (ShortcutAction.LanguageAnalysis, Ui.Text("语言分析"), new(Key.F6)),
        (ShortcutAction.Terminology, Ui.Text("术语工作台"), new(Key.F5)),
        (ShortcutAction.QualityCheck, Ui.Text("译文体检（QA）"), new(Key.Q)),
        (ShortcutAction.SwitchWorkspace, Ui.Text("切换翻译与排版工作区"), new(Key.F7)),
        (ShortcutAction.WordText, Ui.Text("文字工具"), new(Key.F2)),
        (ShortcutAction.WordPicture, Ui.Text("图片工具"), new(Key.F3)),
        (ShortcutAction.WordOutline, Ui.Text("句子大纲"), new(Key.F6)),
        (ShortcutAction.WordSource, Ui.Text("打开 PDF 或工程"), new(Key.O, Command | KeyModifiers.Shift)),
        (ShortcutAction.WordPrevious, Ui.Text("PDF 上一页"), new(Key.PageUp, Command)),
        (ShortcutAction.WordNext, Ui.Text("PDF 下一页"), new(Key.PageDown, Command)),
        (ShortcutAction.WordExpand, Ui.Text("切换全窗排版"), new(Key.F8)),
        (ShortcutAction.WordNew, Ui.Text("新建文档"), new(Key.N, Command)),
        (ShortcutAction.WordPdf, Ui.Text("导出 PDF"), ReaderChord.None),
        (ShortcutAction.WordEpub, Ui.Text("导出 EPUB"), ReaderChord.None),
        (ShortcutAction.WordPrint, Ui.Text("打印"), new(Key.P, Command)),
        (ShortcutAction.WordRedo, Ui.Text("重做"), new(Key.Y, Command)),
        (ShortcutAction.WordBold, Ui.Text("加粗"), new(Key.B, Command)),
        (ShortcutAction.WordItalic, Ui.Text("斜体"), new(Key.I, Command)),
        (ShortcutAction.WordUnderline, Ui.Text("下划线"), new(Key.U, Command)),
        (ShortcutAction.WordStrike, Ui.Text("删除线"), ReaderChord.None),
        (ShortcutAction.WordLeft, Ui.Text("左对齐"), new(Key.L, Command)),
        (ShortcutAction.WordCenter, Ui.Text("居中"), new(Key.E, Command)),
        (ShortcutAction.WordRight, Ui.Text("右对齐"), new(Key.R, Command)),
        (ShortcutAction.WordJustify, Ui.Text("两端对齐"), new(Key.J, Command)),
        (ShortcutAction.WordZoomIn, Ui.Text("放大文档"), new(Key.OemPlus, Command)),
        (ShortcutAction.WordZoomOut, Ui.Text("缩小文档"), new(Key.OemMinus, Command)),
        (ShortcutAction.WordZoomReset, Ui.Text("恢复文档缩放"), new(Key.D0, Command)),
        (ShortcutAction.WordWidth, Ui.Text("适合页宽"), ReaderChord.None),
        (ShortcutAction.WordFields, Ui.Text("更新域"), new(Key.F9))
    ];

    public static ReaderChord Get(ShortcutAction action, IReadOnlyDictionary<string, string> settings) =>
        (settings.TryGetValue(action.ToString(), out string? value) ||
            action == ShortcutAction.UndoProject && settings.TryGetValue("UndoRegion", out value)) &&
            ReaderChord.TryDecode(value, out ReaderChord chord)
            ? chord : Actions.First(item => item.Id == action).Default;

    public static bool InWorkspace(ShortcutAction action, bool typesetting) => action switch
    {
        ShortcutAction.Open or ShortcutAction.Save or ShortcutAction.SaveAs or ShortcutAction.Settings or
            ShortcutAction.Help or ShortcutAction.Manual or ShortcutAction.UndoProject or
            ShortcutAction.Terminology or ShortcutAction.SwitchWorkspace => true,
        >= ShortcutAction.WordText => typesetting,
        _ => !typesetting
    };

    public static IGrouping<ReaderChord, string>? Conflict(IReadOnlyDictionary<string, string> values)
    {
        foreach (bool word in new[] { false, true })
        {
            var conflict = Actions.Where(a => InWorkspace(a.Id, word))
                .GroupBy(a => Get(a.Id, values), a => a.Label)
                .FirstOrDefault(group => group.Key.IsBound && group.Count() > 1);
            if (conflict is not null) return conflict;
        }
        return null;
    }

    // Never steal letters, punctuation or editing keys from the text cursor.
    public static bool SafeForEditor(ReaderChord chord) => !chord.IsBound ||
        chord.Key is >= Key.F1 and <= Key.F24 ||
        (chord.Modifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Alt)) != 0;

    public static readonly string[] GroupOrder =
        [Ui.Text("文件与设置"), Ui.Text("排版 · PDF"), Ui.Text("排版 · 文档"), Ui.Text("阅读与视图"), Ui.Text("阅读工具"), Ui.Text("识别与显示"), Ui.Text("句子与 AI"), Ui.Text("导出、对话与同步"), Ui.Text("其他")];

    public static string Group(ShortcutAction action) => action switch
    {
        ShortcutAction.Open or ShortcutAction.Save or ShortcutAction.SaveAs or ShortcutAction.Settings or
            ShortcutAction.Help or ShortcutAction.Manual or ShortcutAction.UndoProject or ShortcutAction.SwitchWorkspace => Ui.Text("文件与设置"),
        ShortcutAction.Previous or ShortcutAction.Next or ShortcutAction.Pages or ShortcutAction.ZoomIn or
            ShortcutAction.ZoomOut or ShortcutAction.FitPage or ShortcutAction.ToggleInspector or ShortcutAction.FindReplace => Ui.Text("阅读与视图"),
        ShortcutAction.Browse or ShortcutAction.Select or ShortcutAction.Lookup or ShortcutAction.Text or ShortcutAction.Ink =>
            Ui.Text("阅读工具"),
        ShortcutAction.OcrBounds or ShortcutAction.HoverTranslation or ShortcutAction.RecognizeDocument or
            ShortcutAction.ComparePage => Ui.Text("识别与显示"),
        ShortcutAction.Confirm or ShortcutAction.ConfirmAndNext or ShortcutAction.QuickConfirm or ShortcutAction.Split or ShortcutAction.Merge or
            ShortcutAction.SelectContext or ShortcutAction.AssistReview or ShortcutAction.AssistTranslation or
            ShortcutAction.DeleteSentence or ShortcutAction.ReviewTag or ShortcutAction.CopyOriginal or
            ShortcutAction.UndoLayout or ShortcutAction.LanguageAnalysis => Ui.Text("句子与 AI"),
        ShortcutAction.PiAgent or ShortcutAction.Assistant or ShortcutAction.Sync or ShortcutAction.ExportTranslation =>
            Ui.Text("导出、对话与同步"),
        >= ShortcutAction.WordNew => Ui.Text("排版 · 文档"),
        >= ShortcutAction.WordText => Ui.Text("排版 · PDF"),
        _ => Ui.Text("其他")
    };
}
