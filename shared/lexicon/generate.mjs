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
const ts = `${banner}
export const ABUSE_ZH: string[] = ${tsArr(lex.abuse.zh)}
export const ABUSE_EN: string[] = ${tsArr(lex.abuse.en)}
`
writeFileSync(resolve(repo, 'frontend/src/features/chat/lexicon.generated.ts'), ts)

// ── 後端 C# ──
const cs = `${banner}
namespace SameDaySocialApp.Application.Services;

public static class SafetyLexicon
{
    public static readonly string[] AbuseZh = { ${csArr(lex.abuse.zh)} };
    public static readonly string[] AbuseEn = { ${csArr(lex.abuse.en)} };
    public static readonly string[] BlockPii = { ${csArr(lex.moderation.blockPii)} };
    public static readonly string[] BlockViolence = { ${csArr(lex.moderation.blockViolence)} };
    public static readonly string[] WarnEmotion = { ${csArr(lex.moderation.warnEmotion)} };

    /// <summary>可能跟自傷有關的字詞。只用來收斂提示（例如不顯示道謝卡），不是危機偵測。</summary>
    public static readonly string[] SelfHarm = { ${csArr(lex.selfHarm.zh)} };
    public static readonly string[] SelfHarmEn = { ${csArr(lex.selfHarm.en)} };

    /// <summary>簡體字逐字轉繁體的對照（企劃定稿，只涵蓋詞表裡會出現的字）。只用來比對，不寫回原文。</summary>
    private static readonly Dictionary<char, char> SimplifiedToTraditional = new()
    {
        ${Object.entries(lex.selfHarm.simplifiedMap).map(([s, t]) => `['${s}'] = '${t}'`).join(', ')},
    };

    private static readonly string[] SelfHarmNormalized =
        SelfHarm.Concat(SelfHarmEn).Select(NormalizeForMatch).Distinct().ToArray();

    /// <summary>
    /// 比對前先正規化（企劃定稿）：去掉空白與標點、簡體逐字轉繁體、英文轉小寫——
    /// 「想 死」「想.死」「自杀」「KMS」「kill myself」都抓得到。
    /// </summary>
    public static bool MentionsSelfHarm(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var normalized = NormalizeForMatch(text);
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
