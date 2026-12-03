namespace TranslateAssistant.Core.Dictionary;

internal static class DictionaryInflections
{
    private static readonly Dictionary<string, string> EnglishIrregular = new(StringComparer.Ordinal)
    {
        ["ate"] = "eat", ["been"] = "be", ["bought"] = "buy", ["brought"] = "bring", ["came"] = "come",
        ["children"] = "child", ["did"] = "do", ["done"] = "do", ["eaten"] = "eat", ["feet"] = "foot",
        ["felt"] = "feel", ["found"] = "find", ["gave"] = "give", ["gone"] = "go", ["got"] = "get",
        ["had"] = "have", ["has"] = "have", ["held"] = "hold", ["kept"] = "keep", ["knew"] = "know",
        ["known"] = "know", ["left"] = "leave", ["made"] = "make", ["men"] = "man", ["met"] = "meet",
        ["mice"] = "mouse", ["ran"] = "run", ["said"] = "say", ["saw"] = "see", ["seen"] = "see",
        ["sent"] = "send", ["teeth"] = "tooth", ["thought"] = "think", ["told"] = "tell", ["took"] = "take",
        ["was"] = "be", ["went"] = "go", ["were"] = "be", ["women"] = "woman", ["written"] = "write", ["wrote"] = "write"
    };

    private static readonly string[] JapanesePolite = ["ませんでした", "ましょう", "ました", "ません", "ます"];
    private static readonly (string Suffix, string Endings)[] JapanesePastAndTe =
    [
        ("った", "うつる"), ("って", "うつる"), ("んだ", "ぬぶむ"), ("んで", "ぬぶむ"), ("いた", "く"),
        ("いて", "く"), ("いだ", "ぐ"), ("いで", "ぐ"), ("した", "す"), ("して", "す")
    ];

    private static readonly string[] KoreanSuffixes =
        ["으셨습니다", "으셨어요", "었습니다", "았습니다", "었어요", "았어요", "었어", "았어", "습니다", "어요", "아요", "니다", "세요", "요", "고", "다"];

    internal static IEnumerable<string> For(DictionaryLanguage language, string term) => language switch
    {
        DictionaryLanguage.English => English(term),
        DictionaryLanguage.Japanese => Japanese(term),
        DictionaryLanguage.Korean => Korean(term),
        _ => []
    };

    private static IEnumerable<string> English(string word)
    {
        if (EnglishIrregular.TryGetValue(word, out string? root))
            yield return root;
        if (word.Length < 4 || !word.All(character => character is >= 'a' and <= 'z'))
            yield break;

        if (word.EndsWith("ies", StringComparison.Ordinal) || word.EndsWith("ied", StringComparison.Ordinal))
            yield return word[..^3] + "y";
        if (word.EndsWith("ves", StringComparison.Ordinal))
        {
            yield return word[..^3] + "f";
            yield return word[..^3] + "fe";
        }
        if (word.EndsWith("es", StringComparison.Ordinal) && word.Length > 4)
            yield return word[..^2];
        if (word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal))
            yield return word[..^1];

        int suffix = word.EndsWith("ing", StringComparison.Ordinal) ? 3 : word.EndsWith("ed", StringComparison.Ordinal) ? 2 : 0;
        if (suffix != 0 && word.Length - suffix >= 2)
        {
            string stem = word[..^suffix];
            if (stem.Length >= 3 && stem[^1] == stem[^2] && !"aeioulsz".Contains(stem[^1]))
                yield return stem[..^1];
            yield return stem;
            yield return stem + "e";
        }
    }

    private static IEnumerable<string> Japanese(string word)
    {
        foreach (string ending in JapanesePolite)
        {
            if (!HasStem(word, ending))
                continue;
            string stem = word[..^ending.Length];
            yield return stem + "る";
            if (stem.EndsWith('し'))
                yield return stem[..^1] + "する";
            if (stem == "き")
                yield return "くる";
            int consonant = "いきぎしちにびみり".IndexOf(stem[^1]);
            if (consonant >= 0)
                yield return stem[..^1] + "うくぐすつぬぶむる"[consonant];
            yield break;
        }

        if (word is "行った" or "行って" or "いった" or "いって")
            yield return word[..^2] + "く";
        foreach ((string suffix, string endings) in JapanesePastAndTe)
        {
            if (!HasStem(word, suffix))
                continue;
            string stem = word[..^suffix.Length];
            foreach (char ending in endings)
                yield return stem + ending;
            if (suffix[0] == 'し')
                yield return stem + "する";
        }

        if (HasStem(word, "かった"))
            yield return word[..^3] + "い";
        if (word is "した" or "して")
            yield return "する";
        if (word.Length > 1 && word[^1] is 'た' or 'て')
            yield return word[..^1] + "る";

        string? negative = HasStem(word, "なかった") ? "なかった" : HasStem(word, "ない") ? "ない" : null;
        if (negative is not null)
        {
            string stem = word[..^negative.Length];
            yield return stem + "る";
            int consonant = "わかがさたなばまら".IndexOf(stem[^1]);
            if (consonant >= 0)
                yield return stem[..^1] + "うくぐすつぬぶむる"[consonant];
        }
    }

    private static IEnumerable<string> Korean(string word)
    {
        foreach (string suffix in KoreanSuffixes)
        {
            if (!HasStem(word, suffix))
                continue;
            string stem = word[..^suffix.Length];
            char last = stem[^1];
            if (last is < '가' or > '힣')
                yield break;

            int syllable = last - '가';
            int final = syllable % 28;
            if (final == 20 || (final == 17 && suffix == "니다"))
                syllable -= final;
            char uncontracted = (char)('가' + syllable);
            if (uncontracted == '해')
                yield return stem[..^1] + "하다";
            else if (syllable % 28 == 0)
            {
                int vowel = syllable / 28 % 21;
                int root = vowel switch { 6 => 20, 9 => 8, 14 => 13, 16 => 20, _ => vowel };
                if (root != vowel)
                    yield return stem[..^1] + (char)('가' + syllable + 28 * (root - vowel)) + '다';
            }
            yield return stem[..^1] + uncontracted + '다';
            yield break;
        }
    }

    private static bool HasStem(string word, string suffix) => word.Length > suffix.Length && word.EndsWith(suffix, StringComparison.Ordinal);
}
