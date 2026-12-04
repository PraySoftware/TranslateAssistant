export function createTools(Type, input, proposals) {
  const tool = (name, label, description, parameters, execute) => ({
    name, label, description, parameters,
    async execute(_id, args) {
      return { content: [{ type: "text", text: JSON.stringify(execute(args)) }], details: {} };
    }
  });
  const sentences = new Map(input.sentences.map(sentence => [sentence.id, sentence]));
  const preview = ({ id, page, raw, original, translation, tags, confirmed, disagreement }) =>
    ({ id, page, raw, original, translation, tags, confirmed, disagreement });
  const stage = (kind, { id, text }) => {
    if (!input.editProject) throw new Error("此任务的权限为只读。");
    if (!sentences.has(id)) throw new Error("请先从查询工具获取有效的句子 ID。");
    const normalized = text.trim();
    if (!normalized || normalized.length > (kind === "tag" ? 32 : 8000))
      throw new Error("拟修改内容为空或过长。");
    const key = kind === "tag" ? id + ":" + kind + ":" + normalized : id + ":" + kind;
    if (proposals.size >= 80 && !proposals.has(key)) throw new Error("本轮最多暂存 80 个操作。");
    proposals.set(key, { kind, id, text: normalized });
    return { staged: true, id, kind };
  };
  const id = Type.String({ minLength: 1 });
  const edit = Type.Object({ id, text: Type.String({ minLength: 1 }) });
  return [
    tool("list_sentences", "读页面大纲", "读取指定页面的原文、翻译、差异和标签。页码从 1 开始。",
      Type.Object({
        page: Type.Integer({ minimum: 1, maximum: input.pageCount }),
        offset: Type.Optional(Type.Integer({ minimum: 0 })),
        only: Type.Optional(Type.Union([Type.Literal("untranslated"), Type.Literal("unconfirmed"), Type.Literal("different")]))
      }), ({ page, offset = 0, only }) => {
        const matches = input.sentences.filter(sentence => sentence.page === page &&
          (only === "untranslated" ? !sentence.translation : only === "unconfirmed" ? !sentence.confirmed :
            only === "different" ? sentence.disagreement : true));
        return { total: matches.length, sentences: matches.slice(offset, offset + 16).map(preview) };
      }),
    tool("search_sentences", "搜索工程", "按原文、译文或标签搜索全书。每次返回最多 16 个结果。",
      Type.Object({ query: Type.String({ minLength: 1 }), offset: Type.Optional(Type.Integer({ minimum: 0 })) }),
      ({ query, offset = 0 }) => {
        const word = query.trim().toLocaleLowerCase();
        if (!word) return { total: 0, sentences: [] };
        const matches = input.sentences.filter(sentence => [sentence.original, sentence.translation, ...sentence.tags]
          .some(value => value?.toLocaleLowerCase().includes(word)));
        return { total: matches.length, sentences: matches.slice(offset, offset + 16).map(preview) };
      }),
    ...(input.editProject ? [tool("stage_original", "暂存校订", "提出一条原文校订。应用后会确认该条原文。", edit, args => stage("original", args)),
    tool("stage_translation", "暂存译文", "提出一条译文，须由用户审核应用。", edit, args => stage("translation", args)),
    tool("stage_tag", "暂存标签", "为条目提出标签，也可使用「待复查」。", edit, args => stage("tag", args))] : [])
  ];
}
