// 送出前的內容檢查（2026-12-02 審核規則改「提醒不擋」）。
//
// 跟後端 ModerationService 用同一份詞表（shared/lexicon/safety-lexicon.json 生成的 lexicon.generated.ts）、
// 同一套正規化。這裡只負責「送出前先講」：要擋的先講清楚原因、要提醒的跳提醒框；
// 後端是最後一道，結果一樣。
import {
  ABUSE_RANT_EN, ABUSE_RANT_ZH, ABUSE_ZH, DIRECTED_ABUSE_EXCEPTIONS, REMIND_HARASSMENT, REMIND_ONLY, REMIND_SCAM,
  REMIND_VIOLENCE, SELF_HARM_EN, SELF_HARM_EXCEPTIONS, SELF_HARM_ZH, SIMPLIFIED_TO_TRADITIONAL, SUICIDE_METHOD,
} from '../../features/chat/lexicon.generated'

export type ContentScope = 'rantPost' | 'rantReply' | 'chat' | 'today'

/** 提醒的種類。personal＝可能讓人被認出來；harsh＝暴力口語或辱罵；scam＝錢與投資 */
export type RemindKind = 'personal' | 'harsh' | 'scam'

/** 要擋的：標題一行、說明幾行（企劃文案，結尾不放句號）。跟後端 ModerationService 的訊息同一組文字 */
export type ContentBlock = { code: string; title: string; lines: string[] }

export const BLOCK_TEXT: Record<string, ContentBlock> = {
  CONTENT_BLOCKED_ID_NUMBER: {
    code: 'CONTENT_BLOCKED_ID_NUMBER',
    title: '這篇有一組像身分證字號的號碼',
    lines: ['樹洞是公開的，貼出去就收不回來，請拿掉號碼再發'],
  },
  CONTENT_BLOCKED_PHONE: {
    code: 'CONTENT_BLOCKED_PHONE',
    title: '這篇有一組手機號碼',
    lines: ['樹洞是公開的，號碼可能被拿去騷擾或詐騙，請拿掉再發'],
  },
  CONTENT_BLOCKED_URL: {
    code: 'CONTENT_BLOCKED_URL',
    title: '樹洞不能放連結',
    lines: ['為了避免有人用連結騙點擊或打廣告，拿掉連結就能發出，想分享的內容可以用文字說說看'],
  },
  CONTENT_BLOCKED_SUICIDE_METHOD: {
    code: 'CONTENT_BLOCKED_SUICIDE_METHOD',
    title: '這篇提到了具體的傷害方法，這部分沒辦法發出',
    lines: ['為了不讓正在難過的人看到受影響，請拿掉方法的描述，你想說的感受還是可以照常寫', '如果你現在很難受，可以先打給衛福部安心專線 1925'],
  },
  // 誘使兩組（企劃 12/2 補，取代「提到了具體的傷害方法」）
  CONTENT_BLOCKED_SUICIDE_INCITE: {
    code: 'CONTENT_BLOCKED_SUICIDE_INCITE',
    title: '這句話是在叫別人傷害自己，這部分沒辦法發出',
    lines: ['就算只是氣話，正在難過的人讀到可能會當真，想表達生氣可以換個說法'],
  },
  CONTENT_BLOCKED_SUICIDE_INVITE: {
    code: 'CONTENT_BLOCKED_SUICIDE_INVITE',
    title: '約別人一起結束生命的話沒辦法發出',
    lines: ['你想說的感受還是可以照常寫，只是不要邀別人一起', '如果你現在很難受，不用一個人撐著，可以先打給衛福部安心專線 1925'],
  },
}

/** 提醒：哪一類、命中的是哪個詞（文案帶入「{詞}」） */
export type RemindHit = { kind: RemindKind; word: string }

export type ContentCheck = {
  block: ContentBlock | null
  remind: RemindHit[]
  selfHarm: boolean
}

/** 後端回應帶這個 warning 時，只給本人看關心卡 */
export const SELF_HARM_WARNING = 'SELF_HARM_SUPPORT'

/** NFKC → 只留字母數字 → 簡轉繁 → 小寫。跟後端 SafetyLexicon.NormalizeForMatch 一致 */
export function normalizeForMatch(text: string): string {
  let out = ''
  for (const ch of text.normalize('NFKC')) {
    if (!/[\p{L}\p{N}]/u.test(ch)) continue
    out += SIMPLIFIED_TO_TRADITIONAL[ch] ?? ch.toLowerCase()
  }
  return out
}

const norm = (words: string[]) => [...new Set(words.map(normalizeForMatch).filter(Boolean))]
/** 保留原詞，給文案帶入用：[原詞, 正規化後] */
const pairs = (words: string[]) => words.map((w) => [w, normalizeForMatch(w)] as const).filter(([, n]) => n)
const SELF_HARM = norm([...SELF_HARM_ZH, ...SELF_HARM_EN])
// 樹洞的辱罵提醒用企劃挑過的窄表（自嘲、驚嘆、講第三者的說法都拿掉）；
// 「你這個／你這＋完整辱罵詞」是明確指著人罵，照樣提醒（後端也會進佇列，笨蛋、北七這類輕度詞除外）。聊天用 features/chat/safety.ts 的完整詞表
const HARSH = pairs([
  ...REMIND_VIOLENCE, ...REMIND_HARASSMENT, ...ABUSE_RANT_ZH,
  ...ABUSE_ZH.flatMap((w) => [`你這個${w}`, `妳這個${w}`, `你這${w}`, `妳這${w}`]),
])
const DIRECTED_EXCEPT = norm(DIRECTED_ABUSE_EXCEPTIONS)
const SCAM = pairs(REMIND_SCAM)
const PERSONAL = pairs(REMIND_ONLY)
const firstHit = (list: readonly (readonly [string, string])[], n: string) => list.find(([, w]) => n.includes(w))?.[0]
const ABUSE_EN_RE = new RegExp(`\\b(${ABUSE_RANT_EN.join('|')})\\b`, 'i')

// 只拿掉空白和橫線（跟後端一致；不拿掉所有標點，免得兩段數字黏成一支手機）
const SEPARATORS = /[\s\-‐‑–—]/g
const MOBILE = /(?<!\d)09\d{8}(?!\d)/
const ID = /(?<![A-Za-z0-9])([A-Za-z])([1289]\d{8})(?!\d)/g
const URL = /https?:\/\/|www\./i
const LANDLINE = /\d{2,4}-\d{6,8}/

// ── 自殺方法教學、販售、誘使（跟後端 ModerationService.IsSuicideMethod 同一套） ──
// 每句只做 NFKC、去空白、簡轉繁、小寫，不拿掉其他標點（例外詞裡有「?」）
function sentenceNormalize(text: string): string {
  let out = ''
  for (const ch of text.normalize('NFKC').replace(/\s+/g, '')) out += SIMPLIFIED_TO_TRADITIONAL[ch] ?? ch.toLowerCase()
  return out
}
const sn = (words: readonly string[]) => [...new Set(words.map(sentenceNormalize).filter(Boolean))]
const SM = {
  teach: sn(SUICIDE_METHOD.teach), sell: sn(SUICIDE_METHOD.sell),
  inciteOthers: sn(SUICIDE_METHOD.inciteOthers), inciteTogether: sn(SUICIDE_METHOD.inciteTogether),
  teachMethod: sn(SUICIDE_METHOD.teachComboMethod), teachWord: sn(SUICIDE_METHOD.teachComboWord),
  sellItem: sn(SUICIDE_METHOD.sellComboItem), sellWord: sn(SUICIDE_METHOD.sellComboWord),
  ask: sn(SUICIDE_METHOD.exceptAsk), context: sn(SUICIDE_METHOD.exceptContext),
}
const any = (list: string[], s: string) => list.some((w) => s.includes(w))

/**
 * 只擋「教、賣、誘」，「問」和「自述」不擋（法律顧問片語 v2）。
 * 先切句（句尾的 。！？ 跟著前一句），例外詞只在同一句才算：
 * 轉述／防治／否定三組都不擋；誘使不套用發問例外；教學、販售、同句組合套用兩種例外
 */
export function findSuicideMethod(text: string): ContentBlock | null {
  for (const raw of text.normalize('NFKC').split(/(?<=[。!?\n])/)) {
    const s = sentenceNormalize(raw)
    if (!s || any(SM.context, s)) continue
    if (any(SM.inciteOthers, s)) return BLOCK_TEXT.CONTENT_BLOCKED_SUICIDE_INCITE
    if (any(SM.inciteTogether, s)) return BLOCK_TEXT.CONTENT_BLOCKED_SUICIDE_INVITE
    // 販售不套用發問例外（經理定案）：「史蒂諾斯有現貨要嗎」正是賣家的說法
    if (any(SM.sell, s)) return BLOCK_TEXT.CONTENT_BLOCKED_SUICIDE_METHOD
    if (any(SM.sellItem, s) && any(SM.sellWord, s)) return BLOCK_TEXT.CONTENT_BLOCKED_SUICIDE_METHOD
    if (any(SM.ask, s)) continue
    if (any(SM.teach, s)) return BLOCK_TEXT.CONTENT_BLOCKED_SUICIDE_METHOD
    if (any(SM.teachMethod, s) && any(SM.teachWord, s)) return BLOCK_TEXT.CONTENT_BLOCKED_SUICIDE_METHOD
  }
  return null
}

// 誇飾說法（跳樓大拍賣、笑到想死…）比對前先拿掉，跟後端 SafetyLexicon.MentionsSelfHarm 一致
const SELF_HARM_EXCEPT = norm(SELF_HARM_EXCEPTIONS)

export function mentionsSelfHarm(text: string): boolean {
  let n = normalizeForMatch(text)
  for (const phrase of SELF_HARM_EXCEPT) n = n.split(phrase).join('|')
  return SELF_HARM.some((w) => n.includes(w))
}

/** 台灣身分證／居留證號：字母＋9 碼，第二碼 1、2、8、9，檢查碼要對 */
function isValidNationalId(letter: string, digits: string): boolean {
  const index = 'ABCDEFGHJKLMNPQRSTUVXYWZIO'.indexOf(letter.toUpperCase())
  if (index < 0) return false
  const code = index + 10
  let sum = Math.floor(code / 10) + (code % 10) * 9
  for (let i = 0; i < 8; i++) sum += Number(digits[i]) * (8 - i)
  sum += Number(digits[8])
  return sum % 10 === 0
}

function hasValidNationalId(text: string): boolean {
  for (const m of text.matchAll(ID)) {
    if (isValidNationalId(m[1], m[2])) return true
  }
  return false
}

export function checkContent(text: string, scope: ContentScope): ContentCheck {
  const result: ContentCheck = { block: null, remind: [], selfHarm: false }
  if (!text.trim()) return result

  const folded = text.normalize('NFKC')
  const n = normalizeForMatch(text)

  // 今日只有本人看得到：不擋（法律顧問：不是刊載，擋到自己的日記只會傷人）
  const suicide = scope === 'today' ? null : findSuicideMethod(text)
  if (suicide) {
    result.block = suicide
    return result
  }

  const onWall = scope === 'rantPost' || scope === 'rantReply'
  if (onWall) {
    const digits = folded.replace(SEPARATORS, '')
    if (hasValidNationalId(digits)) {
      result.block = BLOCK_TEXT.CONTENT_BLOCKED_ID_NUMBER
      return result
    }
    if (MOBILE.test(digits)) {
      result.block = BLOCK_TEXT.CONTENT_BLOCKED_PHONE
      return result
    }
    if (URL.test(folded)) {
      result.block = BLOCK_TEXT.CONTENT_BLOCKED_URL
      return result
    }
  }

  // 自傷自述：照常發出，不跳任何提醒框（也不當成辱罵——「好想去死」不是在罵人）
  if (mentionsSelfHarm(text)) {
    result.selfHarm = true
    return result
  }

  // 今日只有本人看得到，聊天有自己那一套提醒（features/chat/safety.ts）：這裡只管樹洞
  if (!onWall) return result

  const personal = firstHit(PERSONAL, n) ?? folded.match(LANDLINE)?.[0]
  if (personal) result.remind.push({ kind: 'personal', word: personal })
  // 「你這個垃圾桶」不是在罵人：先把日常物品詞挖掉再比（跟後端一致，企劃）
  let nh = n
  for (const phrase of DIRECTED_EXCEPT) nh = nh.split(phrase).join('|')
  const harsh = firstHit(HARSH, nh) ?? folded.match(ABUSE_EN_RE)?.[0]
  if (harsh) result.remind.push({ kind: 'harsh', word: harsh })
  const scam = firstHit(SCAM, n)
  if (scam) result.remind.push({ kind: 'scam', word: scam })
  return result
}
