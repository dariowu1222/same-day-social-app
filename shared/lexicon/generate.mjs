// 敏感詞產生器：讀 safety-lexicon.json，生成前端 TS 與後端 C# 兩個詞庫檔。
// 用法： node shared/lexicon/generate.mjs
import { readFileSync, writeFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import { dirname, resolve } from 'node:path'

const here = dirname(fileURLToPath(import.meta.url))
const repo = resolve(here, '..', '..')
const lex = JSON.parse(readFileSync(resolve(here, 'safety-lexicon.json'), 'utf8'))

const banner = '// 自動生成，請勿手改。改詞請編輯 shared/lexicon/safety-lexicon.json 後執行 node shared/lexicon/generate.mjs'
const tsArr = (a) => '[' + a.map((w) => JSON.stringify(w)).join(', ') + ']'
const csArr = (a) => a.map((w) => JSON.stringify(w)).join(', ')

// ── 前端 TS ──
const m = lex.moderation
const ts = `${banner}
export const ABUSE_ZH: string[] = ${tsArr(lex.abuse.zh)}
export const ABUSE_EN: string[] = ${tsArr(lex.abuse.en)}
export const SELF_HARM_ZH: string[] = ${tsArr(lex.selfHarm.zh)}
export const SELF_HARM_EN: string[] = ${tsArr(lex.selfHarm.en)}
export const SELF_HARM_EXCEPTIONS: string[] = ${tsArr(lex.selfHarm.exceptions)}
export const SIMPLIFIED_TO_TRADITIONAL: Record<string, string> = ${JSON.stringify(lex.selfHarm.simplifiedMap)}
export const SUICIDE_METHOD = ${JSON.stringify(Object.fromEntries(Object.entries(m.suicideMethod).filter(([k]) => !k.startsWith('_'))))} as const
export const REMIND_VIOLENCE: string[] = ${tsArr(m.remindQueue.VIOLENCE)}
export const REMIND_HARASSMENT: string[] = ${tsArr(m.remindQueue.HARASSMENT)}
export const REMIND_SCAM: string[] = ${tsArr(m.remindQueue.SCAM)}
export const REMIND_ONLY: string[] = ${tsArr(m.remindOnly)}
export const ABUSE_RANT_ZH: string[] = ${tsArr(m.abuseRant.zh)}
export const ABUSE_RANT_EN: string[] = ${tsArr(m.abuseRant.en)}
export const DIRECTED_ABUSE_EXCEPTIONS: string[] = ${tsArr(m.directedAbuseExceptions)}
export const DIRECTED_LIGHT_INSULTS: string[] = ${tsArr(m.directedLightInsults)}
`
writeFileSync(resolve(repo, 'frontend/src/features/chat/lexicon.generated.ts'), ts)

// ── 後端 C# ──
const cs = `${banner}
namespace SameDaySocialApp.Application.Services;

public static class SafetyLexicon
{
    public static readonly string[] AbuseZh = { ${csArr(lex.abuse.zh)} };
    public static readonly string[] AbuseEn = { ${csArr(lex.abuse.en)} };

    // 自殺方法教學、誘使、販售致死工具（自殺防治法 16、17 條）。唯一會擋的詞表；比對方式見 ModerationService.IsSuicideMethod
    public static readonly string[] SuicideTeach = { ${csArr(m.suicideMethod.teach)} };
    public static readonly string[] SuicideSell = { ${csArr(m.suicideMethod.sell)} };
    public static readonly string[] SuicideInciteOthers = { ${csArr(m.suicideMethod.inciteOthers)} };
    public static readonly string[] SuicideInciteTogether = { ${csArr(m.suicideMethod.inciteTogether)} };
    public static readonly string[] SuicideTeachComboMethod = { ${csArr(m.suicideMethod.teachComboMethod)} };
    public static readonly string[] SuicideTeachComboWord = { ${csArr(m.suicideMethod.teachComboWord)} };
    public static readonly string[] SuicideSellComboItem = { ${csArr(m.suicideMethod.sellComboItem)} };
    public static readonly string[] SuicideSellComboWord = { ${csArr(m.suicideMethod.sellComboWord)} };
    public static readonly string[] SuicideExceptAsk = { ${csArr(m.suicideMethod.exceptAsk)} };
    public static readonly string[] SuicideExceptContext = { ${csArr(m.suicideMethod.exceptContext)} };

    /// <summary>送出前提醒、照常發出、進審核佇列（系統標記）。</summary>
    public static readonly string[] RemindViolence = { ${csArr(m.remindQueue.VIOLENCE)} };
    public static readonly string[] RemindHarassment = { ${csArr(m.remindQueue.HARASSMENT)} };
    public static readonly string[] RemindScam = { ${csArr(m.remindQueue.SCAM)} };

    /// <summary>樹洞用的辱罵窄表（企劃挑過）：只提醒，不進佇列。聊天用 AbuseZh 完整詞表</summary>
    public static readonly string[] AbuseRantZh = { ${csArr(m.abuseRant.zh)} };
    public static readonly string[] AbuseRantEn = { ${csArr(m.abuseRant.en)} };

    /// <summary>「你這個＋辱罵詞」比對前先拿掉的日常物品詞（垃圾桶…）</summary>
    public static readonly string[] DirectedAbuseExceptions = { ${csArr(m.directedAbuseExceptions)} };

    /// <summary>「你這個＋這幾個詞」只提醒、不進佇列（朋友間的口頭禪）</summary>
    public static readonly string[] DirectedLightInsults = { ${csArr(m.directedLightInsults)} };

    /// <summary>只提醒，不進佇列。</summary>
    public static readonly string[] RemindOnly = { ${csArr(m.remindOnly)} };

    /// <summary>可能跟自傷有關的字詞。只用來收斂提示（例如不顯示道謝卡），不是危機偵測。</summary>
    public static readonly string[] SelfHarm = { ${csArr(lex.selfHarm.zh)} };
    public static readonly string[] SelfHarmEn = { ${csArr(lex.selfHarm.en)} };

    /// <summary>簡體字逐字轉繁體的對照（企劃定稿，只涵蓋詞表裡會出現的字）。只用來比對，不寫回原文。</summary>
    internal static readonly Dictionary<char, char> SimplifiedToTraditional = new()
    {
        ${Object.entries(lex.selfHarm.simplifiedMap).map(([s, t]) => `['${s}'] = '${t}'`).join(', ')},
    };

    private static readonly string[] SelfHarmNormalized =
        SelfHarm.Concat(SelfHarmEn).Select(NormalizeForMatch).Distinct().ToArray();

    /// <summary>誇飾說法（跳樓大拍賣、笑到想死…）：比對前先從文字裡拿掉，不算自傷</summary>
    public static readonly string[] SelfHarmExceptions = { ${csArr(lex.selfHarm.exceptions)} };
    private static readonly string[] SelfHarmExceptionsNormalized =
        SelfHarmExceptions.Select(NormalizeForMatch).Where(x => x.Length > 0).Distinct().ToArray();

    /// <summary>
    /// 比對前先正規化（企劃定稿）：去掉空白與標點、簡體逐字轉繁體、英文轉小寫——
    /// 「想 死」「想.死」「自杀」「KMS」「kill myself」都抓得到。
    /// </summary>
    public static bool MentionsSelfHarm(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var normalized = NormalizeForMatch(text);
        foreach (var phrase in SelfHarmExceptionsNormalized) normalized = normalized.Replace(phrase, "|", StringComparison.Ordinal);
        return SelfHarmNormalized.Any(word => normalized.Contains(word, StringComparison.Ordinal));
    }

    /// <summary>
    /// 先做 NFKC（全形英數「ＫＭＳ」轉成半形），再只留字母、數字與中日韓文字，
    /// 其他（空白含全形空白、標點、表情、符號）全部拿掉；簡體字照對照表轉繁體，英文轉小寫。
    /// </summary>
    public static string NormalizeForMatch(string text)
    {
        var folded = text.Normalize(System.Text.NormalizationForm.FormKC);
        var builder = new System.Text.StringBuilder(folded.Length);
        foreach (var ch in folded)
        {
            if (!char.IsLetterOrDigit(ch)) continue;
            builder.Append(SimplifiedToTraditional.TryGetValue(ch, out var traditional) ? traditional : char.ToLowerInvariant(ch));
        }
        return builder.ToString();
    }
}
`
writeFileSync(resolve(repo, 'backend/Application/Services/SafetyLexicon.cs'), cs)

console.log('generated: frontend/src/features/chat/lexicon.generated.ts, backend/Application/Services/SafetyLexicon.cs')
