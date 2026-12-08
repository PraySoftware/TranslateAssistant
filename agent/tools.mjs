export function createTools(Type, input, proposals) {
  const tool = (name, label, description, parameters, execute) => ({
    name,
    label,
    description,
    parameters,
    async execute(_id, args) {
      const data = execute(args ?? {});
      return { content: [{ type: "text", text: JSON.stringify(data) }], details: data };
    }
  });

  const sentences = new Map(input.sentences.map(sentence => [sentence.id, sentence]));
  const maxPage = Math.max(1, input.pageCount || 1);
  const availablePages = [...new Set(input.sentences.map(sentence => sentence.page))].sort((a, b) => a - b);

  const preview = ({ id, page, raw, original, translation, tags, confirmed, disagreement }) => ({
    id,
    page,
    raw,
    original,
    translation: translation ?? null,
    tags: tags ?? [],
    confirmed: Boolean(confirmed),
    disagreement: Boolean(disagreement)
  });

  const stageOne = (kind, id, text) => {
    if (!input.editProject) throw new Error("此任务的权限为只读。");
    if (!sentences.has(id)) throw new Error(`找不到句子 ID：${id}。请先从 list_sentences、search_sentences 或 get_sentence 获取有效 ID。`);
    const normalized = String(text ?? "").trim();
    if (!normalized || normalized.length > (kind === "tag" ? 32 : 8000)) {
      throw new Error("拟修改内容为空或过长。");
    }
    const key = kind === "tag" ? `${id}:${kind}:${normalized}` : `${id}:${kind}`;
    if (proposals.size >= 80 && !proposals.has(key)) {
      throw new Error("本轮最多暂存 80 个操作。");
    }
    proposals.set(key, { kind, id, text: normalized });
    return { staged: true, id, kind, text: normalized, totalStaged: proposals.size };
  };

  // Note: DeepSeek uses OpenAI strict tool schemas where optional properties become nullable and required.
  // Wrap optional fields with Optional(Nullable(...)) so both omitted and null values pass pi-schema validation.
  const optNullable = schema => Type.Optional(Type.Nullable(schema));
  const idSchema = Type.String({ minLength: 1 });
  const editKindSchema = Type.OneOf(["original", "translation", "tag"], { type: "string" });
  const filterSchema = Type.OneOf(["all", "untranslated", "unconfirmed", "different", "tagged"], { type: "string" });
  const singleEditSchema = Type.Object({
    id: idSchema,
    text: Type.String({ minLength: 1 })
  });

  const readTools = [
    tool(
      "get_project_overview",
      "查看工程概览",
      "查看当前可访问范围内的页码分布与未译、未确认、存在 OCR 差异的条目统计。",
      Type.Object({}),
      () => {
        const byPage = new Map();
        for (const sentence of input.sentences) {
          let stats = byPage.get(sentence.page);
          if (!stats) {
            stats = { page: sentence.page, total: 0, untranslated: 0, unconfirmed: 0, different: 0, tagged: 0 };
            byPage.set(sentence.page, stats);
          }
          stats.total++;
          if (!sentence.translation) stats.untranslated++;
          if (!sentence.confirmed) stats.unconfirmed++;
          if (sentence.disagreement) stats.different++;
          if (sentence.tags?.length) stats.tagged++;
        }
        return {
          pageCount: input.pageCount,
          currentPage: input.currentPage,
          editProject: Boolean(input.editProject),
          totalSentencesInScope: input.sentences.length,
          availablePages,
          pages: [...byPage.values()].sort((a, b) => a.page - b.page).slice(0, 60)
        };
      }
    ),
    tool(
      "list_sentences",
      "读页面大纲",
      "读取指定页面的原文、译文、OCR 差异和标签。页码从 1 开始；不传 page 时默认读取当前页。",
      Type.Object({
        page: optNullable(Type.Integer({ minimum: 1, maximum: maxPage })),
        offset: optNullable(Type.Integer({ minimum: 0 })),
        limit: optNullable(Type.Integer({ minimum: 1, maximum: 40 })),
        only: optNullable(filterSchema)
      }),
      ({ page, offset, limit, only }) => {
        const targetPage = page ?? input.currentPage;
        const start = offset ?? 0;
        const count = Math.min(40, Math.max(1, limit ?? 20));
        const mode = only && only !== "all" ? only : null;
        const matches = input.sentences.filter(sentence => {
          if (sentence.page !== targetPage) return false;
          if (mode === "untranslated") return !sentence.translation;
          if (mode === "unconfirmed") return !sentence.confirmed;
          if (mode === "different") return Boolean(sentence.disagreement);
          if (mode === "tagged") return Boolean(sentence.tags?.length);
          return true;
        });
        const items = matches.slice(start, start + count).map(preview);
        return {
          page: targetPage,
          only: mode ?? "all",
          offset: start,
          total: matches.length,
          hasMore: start + items.length < matches.length,
          ...(matches.length === 0 && !availablePages.includes(targetPage)
            ? { scopeNote: `当前任务范围仅包含页码：${availablePages.join(", ") || "无"}。` }
            : {}),
          sentences: items
        };
      }
    ),
    tool(
      "get_sentence",
      "读取句子详情",
      "按句子 ID 读取完整条目及前后上下文（最多 10 个 ID）。",
      Type.Object({
        ids: Type.Array(idSchema, { minItems: 1, maxItems: 10 })
      }),
      ({ ids }) => {
        const items = [];
        for (const id of ids) {
          const index = input.sentences.findIndex(sentence => sentence.id === id);
          if (index < 0) {
            items.push({ id, found: false });
            continue;
          }
          const sentence = input.sentences[index];
          items.push({
            found: true,
            sentence: preview(sentence),
            contextBefore: input.sentences.slice(Math.max(0, index - 2), index).map(item => ({
              id: item.id, page: item.page, original: item.original, translation: item.translation ?? null
            })),
            contextAfter: input.sentences.slice(index + 1, Math.min(input.sentences.length, index + 3)).map(item => ({
              id: item.id, page: item.page, original: item.original, translation: item.translation ?? null
            }))
          });
        }
        return { count: items.length, items };
      }
    ),
    tool(
      "search_sentences",
      "搜索工程",
      "按原文、OCR 原始识别、译文或标签搜索当前范围内的句子。每次返回最多 20 个结果。",
      Type.Object({
        query: Type.String({ minLength: 1 }),
        offset: optNullable(Type.Integer({ minimum: 0 })),
        limit: optNullable(Type.Integer({ minimum: 1, maximum: 40 }))
      }),
      ({ query, offset, limit }) => {
        const word = String(query ?? "").trim().toLocaleLowerCase();
        const start = offset ?? 0;
        const count = Math.min(40, Math.max(1, limit ?? 20));
        if (!word) return { query: "", total: 0, hasMore: false, sentences: [] };
        const matches = input.sentences.filter(sentence =>
          [sentence.original, sentence.raw, sentence.translation, ...(sentence.tags ?? [])]
            .some(value => value?.toLocaleLowerCase().includes(word))
        );
        const items = matches.slice(start, start + count).map(preview);
        return {
          query: query.trim(),
          offset: start,
          total: matches.length,
          hasMore: start + items.length < matches.length,
          sentences: items
        };
      }
    ),
    tool(
      "list_glossary",
      "查询项目术语表",
      "查询已确认/锁定的项目术语表（人名、地名、世界观、固定译名等），翻译或校对时保持术语统一。",
      Type.Object({
        query: optNullable(Type.String({ minLength: 1, maxLength: 100 })),
        onlyLocked: optNullable(Type.OneOf(["true", "false"]))
      }),
      ({ query, onlyLocked }) => {
        const all = Array.isArray(input.glossary) ? input.glossary : [];
        const needle = query ? query.trim().toLowerCase() : "";
        const lockedOnly = onlyLocked === "true";
        const matched = all.filter(term => {
          if (lockedOnly && !term.locked) return false;
          if (!needle) return true;
          const aliases = Array.isArray(term.aliases) ? term.aliases.join(" ") : "";
          return `${term.source ?? ""} ${term.translation ?? ""} ${term.kind ?? ""} ${term.note ?? ""} ${aliases}`
            .toLowerCase()
            .includes(needle);
        });
        return { total: matched.length, terms: matched.slice(0, 60) };
      }
    )
  ];

  const editTools = input.editProject
    ? [
        tool(
          "stage_original",
          "暂存校订",
          "提出一条原文校订。用户审核应用后会确认该条原文。",
          singleEditSchema,
          ({ id, text }) => stageOne("original", id, text)
        ),
        tool(
          "stage_translation",
          "暂存译文",
          "提出一条译文，须由用户审核应用。",
          singleEditSchema,
          ({ id, text }) => stageOne("translation", id, text)
        ),
        tool(
          "stage_tag",
          "暂存标签",
          "为条目提出标签，例如「待复查」。",
          singleEditSchema,
          ({ id, text }) => stageOne("tag", id, text)
        ),
        tool(
          "stage_batch",
          "批量暂存修改",
          "一次暂存多条原文校订、译文或标签修改（每次最多 40 条），减少重复工具调用。",
          Type.Object({
            edits: Type.Array(
              Type.Object({
                kind: editKindSchema,
                id: idSchema,
                text: Type.String({ minLength: 1 })
              }),
              { minItems: 1, maxItems: 40 }
            )
          }),
          ({ edits }) => {
            const staged = [];
            const errors = [];
            for (const item of edits) {
              try {
                staged.push(stageOne(item.kind, item.id, item.text));
              } catch (error) {
                errors.push({ id: item.id, kind: item.kind, error: String(error?.message || error) });
              }
            }
            return { stagedCount: staged.length, errorCount: errors.length, totalStaged: proposals.size, errors };
          }
        ),
        tool(
          "list_staged_edits",
          "查看已暂存修改",
          "列出本轮已经暂存的全部拟议修改，便于核对或撤回。",
          Type.Object({}),
          () => ({ totalStaged: proposals.size, edits: [...proposals.values()] })
        ),
        tool(
          "unstage_edit",
          "撤回暂存修改",
          "撤回某条已暂存的修改。撤回标签时可传入 text 指定要撤回的标签，否则撤回该句全部暂存标签。",
          Type.Object({
            id: idSchema,
            kind: editKindSchema,
            text: optNullable(Type.String({ minLength: 1 }))
          }),
          ({ id, kind, text }) => {
            let removed = 0;
            if (kind === "tag" && !text) {
              const prefix = `${id}:tag:`;
              for (const key of [...proposals.keys()]) {
                if (key.startsWith(prefix)) {
                  proposals.delete(key);
                  removed++;
                }
              }
            } else {
              const key = kind === "tag" ? `${id}:${kind}:${text.trim()}` : `${id}:${kind}`;
              if (proposals.delete(key)) removed = 1;
            }
            return { removed, totalStaged: proposals.size };
          }
        )
      ]
    : [];

  return [...readTools, ...editTools];
}
