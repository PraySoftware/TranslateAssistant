using Avalonia.Input;

namespace TranslateAssistant.Desktop;

internal enum ShortcutAction
{
    Open, Save, SaveAs, Settings, Previous, Next, Browse, Select, Lookup, Text, Ink, Confirm, UndoRegion, Help,
    Pages, OcrBounds, HoverTranslation, Assistant, Sync, Split, Merge
}

internal readonly record struct ReaderChord(Key Key, KeyModifiers Modifiers = KeyModifiers.None)
{
    public bool Matches(KeyEventArgs args) => args.Key == Key && args.KeyModifiers == Modifiers;
    public string Encode() => $"{(int)Modifiers}:{Key}";

    public static bool TryDecode(string value, out ReaderChord chord)
    {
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
        (Modifiers != KeyModifiers.None || Key is >= Key.A and <= Key.Z or >= Key.F1 and <= Key.F24 or Key.PageUp or Key.PageDown) &&
        ((Modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0 || Key is not (Key.A or Key.C or Key.X or Key.V));

    public string Label =>
        ((Modifiers & KeyModifiers.Control) != 0 ? "Ctrl+" : "") +
        ((Modifiers & KeyModifiers.Meta) != 0 ? (OperatingSystem.IsMacOS() ? "⌘" : "Win+") : "") +
        ((Modifiers & KeyModifiers.Alt) != 0 ? "Alt+" : "") +
        ((Modifiers & KeyModifiers.Shift) != 0 ? "Shift+" : "") +
        (Key switch { Key.PageUp => "PgUp", Key.PageDown => "PgDn", Key.OemComma => ",", _ => Key.ToString() });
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
        (ShortcutAction.Split, "拆分句子", new(Key.K)),
        (ShortcutAction.Merge, "合并句子", new(Key.M))
    ];

    public static ReaderChord Get(ShortcutAction action, IReadOnlyDictionary<string, string> settings) =>
        settings.TryGetValue(action.ToString(), out string? value) && ReaderChord.TryDecode(value, out ReaderChord chord)
            ? chord : Actions.First(item => item.Id == action).Default;
}
