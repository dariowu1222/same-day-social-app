import type { ReactNode } from 'react'

/**
 * 配對卡上「兩個人今天都寫到的詞」的顯示。
 *
 * 詞是後端比對兩則原文算出來的（MatchResult.sharedWords），這裡只負責標出來。
 * 同一組詞會在三個地方標：理由那一句、對方今天想說的話、破冰問題，
 * 讓人一眼對得上「理由說的那個詞」就是「他寫的那個詞」。
 */

type Words = readonly string[] | null | undefined

function clean(words: Words): string[] {
  // 長的先比：「咖啡廳」不會被「咖啡」先切走一半。
  return (words ?? []).filter(Boolean).sort((a, b) => b.length - a.length)
}

/** 把 text 裡出現的詞包成標記；沒有詞就原樣回傳。 */
export function markWords(text: string, words: Words): ReactNode {
  const list = clean(words)
  if (list.length === 0 || !text) return text

  const out: ReactNode[] = []
  let plain = ''
  let i = 0
  while (i < text.length) {
    const hit = list.find(w => text.startsWith(w, i))
    if (!hit) {
      plain += text[i]
      i += 1
      continue
    }
    if (plain) {
      out.push(plain)
      plain = ''
    }
    out.push(<mark key={i} className="shared-word">{hit}</mark>)
    i += hit.length
  }
  if (plain) out.push(plain)
  return out
}

/**
 * 理由那一句。後端寫的是「你們今天都提到「加班」」——括號是給還沒更新的 App 看的，
 * 這裡把括號換成標記。沒有 sharedWords（舊後端、或沒有共同的詞）就照原句顯示。
 */
export function reasonWithMarks(reason: string, words: Words): ReactNode {
  const list = clean(words)
  if (list.length === 0) return reason

  const out: ReactNode[] = []
  let plain = ''
  let i = 0
  while (i < reason.length) {
    const hit = list.find(w => reason.startsWith(`「${w}」`, i))
    if (!hit) {
      plain += reason[i]
      i += 1
      continue
    }
    if (plain) {
      out.push(plain)
      plain = ''
    }
    out.push(<mark key={i} className="shared-word">{hit}</mark>)
    i += hit.length + 2
  }
  if (plain) out.push(plain)
  return out
}

const CLAUSE_BREAKS = '，。！？；、…\n\r ,.!?;'

/**
 * 收合的卡片上，對方那段話只放得下一兩行。共同的詞落在後面的話，
 * 從它所在的那個分句開始顯示，不然理由說「都提到加班」，卡片上卻看不到加班。
 * 展開後顯示完整的那一段，不走這裡。
 */
export function summaryForCollapsed(text: string, words: Words): string {
  const list = clean(words)
  if (list.length === 0) return text

  let first = -1
  for (const w of list) {
    const at = text.indexOf(w)
    if (at >= 0 && (first < 0 || at < first)) first = at
  }
  // 一行大約十七個字；詞在前十個字內開始的話，原樣顯示就看得到。
  if (first < 10) return text

  let start = Math.max(0, first - 4)
  for (let i = first - 1; i >= 0 && first - i <= 12; i--) {
    if (CLAUSE_BREAKS.includes(text[i])) {
      start = i + 1
      break
    }
  }
  return start === 0 ? text : `…${text.slice(start)}`
}
