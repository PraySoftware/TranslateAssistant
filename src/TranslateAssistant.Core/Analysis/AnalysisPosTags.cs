namespace TranslateAssistant.Core.Analysis;

public enum PosDisplayMode { Bilingual, Chinese, Abbreviation }

public sealed record PosTagInfo(
    string Tag,
    string EnglishName,
    string NativeName,
    string ChineseName,
    string Category,
    string Description,
    string Examples,
    string? Caution = null);

/// <summary>Bilingual reference for Kiwi/Sejong Korean POS tags and Universal Dependencies UPOS tags.</summary>
public static class AnalysisPosTags
{
    private static readonly Dictionary<string, PosTagInfo> KiwiTags = new(StringComparer.OrdinalIgnoreCase)
    {
        // 体言 N
        ["NNG"] = new("NNG", "General Noun", "일반 명사", "普通名词", "体言",
            "一般概念或事物名词。普通名词标签不排除该词在作品中成为世界观/领域术语。", "말、빛、진정、혼잣말",
            "NNG 不排除作品术语：如「빛」可能是普通词，也可能在作品中具有专门设定含义。"),
        ["NNP"] = new("NNP", "Proper Noun", "고유 명사", "专有名词", "体言",
            "人名、地名、组织等专有名称的形态词性标签。", "에린、서울",
            "NNP 仅表示形态词性，不等于人物实体识别，也不自动确认作品术语。"),
        ["NNB"] = new("NNB", "Bound Noun", "의존 명사", "依存名词", "体言",
            "不能单独使用、须依附冠形修饰成分的名词。", "것、수、때、줄"),
        ["NR"] = new("NR", "Numeral", "수사", "数词", "体言",
            "表示数量或顺序的体言。", "하나、둘、첫째"),
        ["NP"] = new("NP", "Pronoun", "대명사", "代词", "体言",
            "指代人物、事物或场所的代词。", "나、너、우리、그것"),

        // 谓词 V
        ["VV"] = new("VV", "Verb", "동사", "动词", "谓词",
            "表示动作或过程的动词词干/分析形；查词典时通常还原为「词干 + 다」。", "말하다、중얼거리다、들리다"),
        ["VA"] = new("VA", "Adjective", "형용사", "形容词性谓词", "谓词",
            "表示性质或状态的韩语形容词词干；查词典时还原为「词干 + 다」。", "예쁘다、크다、맑다"),
        ["VX"] = new("VX", "Auxiliary Predicate", "보조 용언", "辅助谓词", "谓词",
            "接在主要谓词后补充否定、完成、尝试等语法意义的辅助动词/形容词。", "않다(-지 않다)、주다、버리다"),
        ["VCP"] = new("VCP", "Positive Copula", "긍정 지시사", "肯定系词", "谓词",
            "接在体言后构成判断谓语「이다（是）」。", "이다"),
        ["VCN"] = new("VCN", "Negative Copula", "부정 지시사", "否定系词", "谓词",
            "表示否定判断的系词「아니다（不是）」。", "아니다"),

        // 冠形词、副词、感叹词
        ["MM"] = new("MM", "Adnominal Determiner", "관형사", "冠形词", "修饰词",
            "置于名词前直接修饰名词、不发生词尾变化的限定词。", "어느、이、그、저、새"),
        ["MAG"] = new("MAG", "General Adverb", "일반 부사", "一般副词", "修饰词",
            "修饰谓词、其他副词或整句的副词。", "겨우、잘、매우、다시"),
        ["MAJ"] = new("MAJ", "Conjunctive Adverb", "접속 부사", "接续副词", "修饰词",
            "连接前后句子或分句的副词。", "그리고、그러나、하지만"),
        ["IC"] = new("IC", "Interjection", "감탄사", "感叹词", "独立词",
            "表示感叹、呼应或停顿的独立词。", "아、어머、응"),

        // 助词 J
        ["JKS"] = new("JKS", "Subject Case Particle", "주격 조사", "主格助词", "助词",
            "标记语法主语的格助词，与话题助词 JX 不同。", "이、가、께서"),
        ["JKC"] = new("JKC", "Complement Case Particle", "보격 조사", "补格助词", "助词",
            "与「되다 / 아니다」搭配标记补语的助词。", "이、가"),
        ["JKG"] = new("JKG", "Genitive Particle", "관형격 조사", "属格助词", "助词",
            "连接定语与中心名词，表示所属或修饰。", "의"),
        ["JKO"] = new("JKO", "Object Case Particle", "목적격 조사", "宾格助词", "助词",
            "标记动词直接宾语的格助词。", "을、를"),
        ["JKB"] = new("JKB", "Adverbial Case Particle", "부사격 조사", "副词格助词", "助词",
            "标记时间、地点、方式、工具、对象等状语成分。", "에、에서、로、으로、에게"),
        ["JKV"] = new("JKV", "Vocative Particle", "호격 조사", "呼格助词", "助词",
            "接在称呼后表示呼唤。", "아、야、이시여"),
        ["JKQ"] = new("JKQ", "Quotative Particle", "인용격 조사", "引用格助词", "助词",
            "引导直接或间接引语的助词。", "고、라고、이라고"),
        ["JX"] = new("JX", "Auxiliary Particle", "보조사", "辅助助词", "助词",
            "附加话题、对比、限定、包含等语用含义的助词，不等同于主格 JKS。", "은、는、도、만、까지"),
        ["JC"] = new("JC", "Conjunctive Particle", "접속 조사", "接续助词", "助词",
            "并列连接两个体言成分。", "와、과、하고、랑"),

        // 语尾 E
        ["EP"] = new("EP", "Pre-final Ending", "선어말 어미", "先语末语尾", "语尾",
            "位于词干与终结/连接语尾之间，表达过去时、敬语或推测等。", "았、었、였、시、겠"),
        ["EF"] = new("EF", "Final Ending", "종결 어미", "终结语尾", "语尾",
            "结束句子并决定陈述、疑问、命令、感叹及敬语阶。", "다、요、습니까、네"),
        ["EC"] = new("EC", "Connective Ending", "연결 어미", "连接语尾", "语尾",
            "连接分句或连接本谓词与辅助谓词，表达顺承、原因、条件、转折等。", "고、어서、지、지만、면"),
        ["ETN"] = new("ETN", "Nominalizing Ending", "명사형 전성 어미", "名词化语尾", "语尾",
            "使谓词具备名词功能，可接助词。", "기、음、ㅁ"),
        ["ETM"] = new("ETM", "Adnominalizing Ending", "관형형 전성 어미", "冠形词形语尾", "语尾",
            "使谓词充当定语修饰后续名词，同时携带时态/体貌信息。", "는、ㄴ、은、ㄹ、을、던"),

        // 词缀与词根 X
        ["XPN"] = new("XPN", "Nominal Prefix", "체언 접두사", "体言前缀", "词缀",
            "加在名词前派生新词的前缀。", "풋-、덧-、맨-"),
        ["XSN"] = new("XSN", "Noun Derivational Suffix", "명사 파생 접미사", "名词派生后缀", "词缀",
            "附着在词根或名词后构成新名词的后缀。", "님、적、화、들"),
        ["XSV"] = new("XSV", "Verb Derivational Suffix", "동사 파생 접미사", "动词派生后缀", "词缀",
            "附着在名词/词根后派生动词的后缀（如 진정 + 하 → 진정하다）。", "하、되、시키",
            "XSV 是派生后缀，不是独立词典词条；词汇层应与前词组合还原为完整动词原形。"),
        ["XSA"] = new("XSA", "Adjective Derivational Suffix", "형용사 파생 접미사", "形容词派生后缀", "词缀",
            "附着在名词/词根后派生形容词的后缀。", "하、스럽、롭、답"),
        ["XR"] = new("XR", "Root", "어근", "词根", "词缀",
            "不能单独充当词类、需结合派生词缀构词的语素词根。", "깨끗、조용、따뜻"),

        // 标点、外语、数字与其他
        ["SF"] = new("SF", "Sentence-final Punctuation", "마침표·물음표·느낌표", "句末标点", "标点",
            "标记句子结束的标点符号。", ". ? !"),
        ["SP"] = new("SP", "Separator Punctuation", "쉼표·가운뎃점·콜론", "分隔标点", "标点",
            "句内停顿或并列分隔标点。", ", · : ; /"),
        ["SS"] = new("SS", "Paired Punctuation", "따옴표·괄호·줄표", "成对符号", "标点",
            "引号、括号等成对出现的符号。", "“ ” ‘ ’ ( ) [ ]"),
        ["SE"] = new("SE", "Ellipsis", "줄임표", "省略号", "标点",
            "表示语意未尽或停顿的省略号。", "… ..."),
        ["SO"] = new("SO", "Connector Symbol", "붙임표", "连接符号", "标点",
            "连字符、波浪线等连接或范围符号。", "- ~"),
        ["SW"] = new("SW", "Special Symbol", "기타 기호", "其他符号", "符号",
            "数学、货币或其他特殊符号。", "★ ♥ %"),
        ["SL"] = new("SL", "Foreign / Latin Script", "알파벳", "外语字母", "其他",
            "拉丁字母或外语片段。", "AI、PDF"),
        ["SH"] = new("SH", "Hanja", "한자", "汉字", "其他",
            "韩文文本中夹杂的汉字。", "世界、人間"),
        ["SN"] = new("SN", "Number", "숫자", "数字", "其他",
            "阿拉伯数字。", "2026、100"),
        ["UN"] = new("UN", "Unanalyzable / Unknown", "분석 불능", "无法分析", "其他",
            "Kiwi 无法按词典切分的生僻词、新造词或潜在 OCR 错字。", "生僻词或 OCR 粘连"),
        ["W_URL"] = new("W_URL", "URL", "웹 주소", "网址", "特殊", "网址链接。", "https://..."),
        ["W_EMAIL"] = new("W_EMAIL", "Email", "이메일", "电子邮件", "特殊", "电子邮箱地址。", "user@example.com"),
        ["W_HASHTAG"] = new("W_HASHTAG", "Hashtag", "해시태그", "话题标签", "特殊", "社交媒体标签。", "#tag"),
        ["W_MENTION"] = new("W_MENTION", "Mention", "멘션", "@提及", "特殊", "用户提及。", "@user"),
    };

    private static readonly Dictionary<string, PosTagInfo> UposTags = new(StringComparer.OrdinalIgnoreCase)
    {
        ["NOUN"] = new("NOUN", "Noun", "Noun", "名词", "通用词性", "普通名词。", "光、book、말"),
        ["PROPN"] = new("PROPN", "Proper Noun", "Proper Noun", "专有名词", "通用词性", "专有名词词性标签（不等于已确认作品实体）。", "艾琳、에린"),
        ["VERB"] = new("VERB", "Verb", "Verb", "动词", "通用词性", "表示动作、过程或事件的动词。", "说、말하다"),
        ["ADJ"] = new("ADJ", "Adjective", "Adjective", "形容词", "通用词性", "修饰名词或表示性质状态的词。", "大、예쁘다"),
        ["ADV"] = new("ADV", "Adverb", "Adverb", "副词", "通用词性", "修饰动词、形容词或整句。", "好不容易、겨우"),
        ["AUX"] = new("AUX", "Auxiliary", "Auxiliary", "助动词 / 辅助谓词", "通用词性", "辅助主要动词表达否定、时体、情态。", "않다、ない"),
        ["ADP"] = new("ADP", "Adposition / Particle", "Adposition", "介词 / 格助词", "通用词性", "标示语法格、方向或语用关系。", "의、에서、在"),
        ["PART"] = new("PART", "Particle / Ending", "Particle", "助词 / 语尾", "通用词性", "功能助词、语尾或派生词缀。", "的、고、다"),
        ["PRON"] = new("PRON", "Pronoun", "Pronoun", "代词", "通用词性", "指代人、事物或地点。", "他、나、she"),
        ["DET"] = new("DET", "Determiner", "Determiner", "限定词 / 冠形词", "通用词性", "限定名词范围的词。", "某、어느、the"),
        ["CCONJ"] = new("CCONJ", "Coordinating Conjunction", "CCONJ", "并列连词", "通用词性", "连接并列成分。", "和、and、그리고"),
        ["SCONJ"] = new("SCONJ", "Subordinating Conjunction", "SCONJ", "从属连词", "通用词性", "引导从句的连词。", "因为、because"),
        ["NUM"] = new("NUM", "Numeral", "Numeral", "数词", "通用词性", "数字或数量词。", "一、하나"),
        ["INTJ"] = new("INTJ", "Interjection", "Interjection", "感叹词", "通用词性", "表达情感或呼应的叹词。", "啊、아"),
        ["PUNCT"] = new("PUNCT", "Punctuation", "Punctuation", "标点", "通用词性", "句读或成对标点符号。", "。，."),
        ["SYM"] = new("SYM", "Symbol", "Symbol", "符号", "通用词性", "非标点符号。", "%、★"),
        ["X"] = new("X", "Other / Unknown", "Other", "其他", "通用词性", "未归类或混合成分。", "—"),
    };

    public static PosTagInfo? Lookup(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return null;
        string trimmed = tag.Trim();
        if (KiwiTags.TryGetValue(trimmed, out PosTagInfo? exact))
            return exact;
        string baseTag = trimmed.Split('-', 2)[0];
        if (KiwiTags.TryGetValue(baseTag, out PosTagInfo? kiwi))
            return kiwi;
        if (UposTags.TryGetValue(baseTag, out PosTagInfo? upos))
            return upos;
        return null;
    }

    public static IReadOnlyList<PosTagInfo> LookupCompound(string? xpos)
    {
        if (string.IsNullOrWhiteSpace(xpos))
            return [];
        var list = new List<PosTagInfo>();
        foreach (string part in xpos.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Lookup(part) is { } info && list.All(existing => !existing.Tag.Equals(info.Tag, StringComparison.OrdinalIgnoreCase)))
                list.Add(info);
        }
        return list;
    }

    public static string FormatTag(string? tag, PosDisplayMode mode)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return "";
        string trimmed = tag.Trim();
        if (Lookup(trimmed) is not { } info)
            return trimmed;
        return mode switch
        {
            PosDisplayMode.Abbreviation => trimmed,
            PosDisplayMode.Chinese => info.ChineseName,
            _ => $"{trimmed} · {info.ChineseName}"
        };
    }

    public static string FormatTokenPos(AnalysisToken token, PosDisplayMode mode)
    {
        if (!string.IsNullOrWhiteSpace(token.Xpos))
        {
            string[] parts = token.Xpos.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 1 && Lookup(parts[0]) is { } single)
                return FormatTag(parts[0], mode);
            if (parts.Length > 1 && parts.All(part => Lookup(part) is not null))
            {
                return mode switch
                {
                    PosDisplayMode.Abbreviation => token.Xpos,
                    PosDisplayMode.Chinese => string.Join(" + ", parts.Select(part => Lookup(part)!.ChineseName)),
                    _ => $"{token.Xpos} · {string.Join("+", parts.Select(part => Lookup(part)!.ChineseName))}"
                };
            }
        }
        return FormatTag(token.Upos, mode);
    }

    public static string FormatAlignmentType(string type) => type switch
    {
        AnalysisAlignmentType.Equivalent => "直接对应",
        AnalysisAlignmentType.StructuralShift => "结构调整",
        AnalysisAlignmentType.Explicitation => "显化",
        AnalysisAlignmentType.Omission => "省略",
        AnalysisAlignmentType.Addition => "增译",
        AnalysisAlignmentType.PunctuationAdjustment => "标点调整",
        _ => "不确定"
    };
}
