// 送出前的提醒框與擋下說明、送出後只給本人看的關心卡（2026-12-02 審核規則改「提醒不擋」）。
//
// 用法（各頁送出時）：
//   if (!(await preflight(text, 'rantPost'))) return   // 要擋的：跳說明框、throw ContentCancelled；提醒框按「修改一下」回 false
//   const res = await createRant(...)
//   afterSend(res, 'rantPost')                          // 樹洞：後端回 SELF_HARM_SUPPORT 時跳關心卡
//   showCareIfSelfHarm(text, 'chat')                    // 聊天、今日：前端自己判斷，伺服器不看
//
// <ContentGuardHost /> 掛在 App 一次。文字全部是企劃定稿（2026-12-02），結尾不放句號：
//   - 提醒不寫「違規」「不當」，第二行一定讓人知道還是可以發（很多人寫這些字其實是受害者）
//   - 擋下的說明講原因和怎麼改；自殺方法那句不指責、附求助專線
//   - 關心卡不出現「自殺」「危險」「偵測到」；專線不寫服務時間與費用（沒逐一確認過）
import { useEffect, useState } from 'react'
import { AlertTriangle, Heart } from 'lucide-react'
import {
  checkContent, mentionsSelfHarm, SELF_HARM_WARNING,
  type ContentBlock, type ContentScope, type RemindHit, type RemindKind,
} from '../lib/contentCheck'
import { SUPPORT_LINES } from '../../features/report/types'
import { rememberGet, STORAGE_KEYS } from '../lib/storageKeys'

const REMIND_MUTED_KEY = 'same-day-content-remind-muted'
const CARE_SHOWN_KEY = 'same-day-care-card-shown'

type RemindRequest = { hits: RemindHit[]; resolve: (proceed: boolean) => void }
type CareRequest = { scope: ContentScope }

let showRemind: ((r: RemindRequest) => void) | null = null
let showBlock: ((b: ContentBlock) => void) | null = null
let showCare: ((r: CareRequest) => void) | null = null

const REMIND_TEXT: Record<RemindKind, { title: string; body: (word: string) => string; ok: string }> = {
  personal: {
    title: '這篇可能會讓人認出是誰',
    body: (w) => `你寫到了「${w}」，地址、證件、車牌這類資訊可能讓你或別人被認出來`,
    ok: '如果只是在說自己的事，可以直接發出',
  },
  scam: {
    title: '提到錢的時候，多留意一下',
    body: (w) => `「${w}」是詐騙最常出現的話題之一，如果有人私下找你談錢，先停一下再決定`,
    ok: '如果是在說自己的經歷，照常發出就好',
  },
  harsh: {
    title: '這幾個字有點重',
    body: (w) => `你寫到了「${w}」，如果是針對某個人，對方讀到可能會受傷`,
    ok: '如果只是在抒發情緒，可以直接發出',
  },
}

const SENT_TEXT: Record<ContentScope, string> = {
  rantPost: '這張卡只有你看得到，你的貼文已經照常發出了',
  rantReply: '這張卡只有你看得到，你的回應已經照常發出了',
  chat: '這張卡只有你看得到，你的訊息已經照常送出了',
  today: '這張卡只有你看得到，你的紀錄已經照常存好了',
}

/** 使用者在提醒框按了「修改一下」，或被擋下看過說明。呼叫端接到就安靜地回到編輯，不要再顯示成錯誤 */
export class ContentCancelled extends Error {
  constructor() { super('cancelled'); this.name = 'ContentCancelled' }
}

function remindMuted(): boolean {
  try { return localStorage.getItem(REMIND_MUTED_KEY) === '1' } catch { return false }
}

function today(): string {
  const d = new Date()
  return `${d.getFullYear()}-${d.getMonth() + 1}-${d.getDate()}`
}

/**
 * 送出前檢查。
 * 要擋的：跳說明框（回去修改），然後 throw ContentCancelled——呼叫端不必另外顯示錯誤。
 * 要提醒的：跳提醒框，「仍要發出」回 true、「修改一下」回 false。
 */
export async function preflight(text: string, scope: ContentScope): Promise<boolean> {
  const check = checkContent(text, scope)
  if (check.block) {
    showBlock?.(check.block)
    throw new ContentCancelled()
  }
  if (check.remind.length === 0 || remindMuted() || !showRemind) return true
  return new Promise<boolean>((resolve) => showRemind?.({ hits: check.remind, resolve }))
}

/** 送出成功後（樹洞）：後端說這則是自傷自述，就給本人看關心卡（同一天最多一次） */
export function afterSend(response: { warning?: string } | null | undefined, scope: ContentScope) {
  if (response?.warning !== SELF_HARM_WARNING) return
  openCareCard(scope)
}

/**
 * 送出成功後（聊天、今日）：在前端自己判斷，伺服器不看、不記。
 * 聊天是私人通訊、今日只有本人看得到——法律顧問：私訊不能被主動檢視，關心卡只在發送者這一端。
 */
export function showCareIfSelfHarm(text: string, scope: ContentScope) {
  if (mentionsSelfHarm(text)) openCareCard(scope)
}

/** 同一個人同一天最多一次（經理定案）：鍵綁使用者，同一台裝置換人登入各算各的 */
function careShownKey(): string {
  try {
    const raw = rememberGet(STORAGE_KEYS.user)
    const userId = raw ? (JSON.parse(raw) as { userId?: string }).userId : ''
    return userId ? `${CARE_SHOWN_KEY}-${userId}` : CARE_SHOWN_KEY
  } catch {
    return CARE_SHOWN_KEY
  }
}

function openCareCard(scope: ContentScope) {
  const key = careShownKey()
  try {
    if (localStorage.getItem(key) === today()) return
    localStorage.setItem(key, today())
  } catch { /* 存不起來就照樣顯示 */ }
  showCare?.({ scope })
}

export default function ContentGuardHost() {
  const [remind, setRemind] = useState<RemindRequest | null>(null)
  const [block, setBlock] = useState<ContentBlock | null>(null)
  const [care, setCare] = useState<CareRequest | null>(null)
  const [muteNext, setMuteNext] = useState(false)

  useEffect(() => {
    showRemind = (r) => { setMuteNext(false); setRemind(r) }
    showBlock = setBlock
    showCare = setCare
    return () => { showRemind = null; showBlock = null; showCare = null }
  }, [])

  useEffect(() => {
    if (!remind && !block && !care) return
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== 'Escape') return
      if (remind) { remind.resolve(false); setRemind(null) } else if (block) setBlock(null); else setCare(null)
    }
    document.addEventListener('keydown', onKey)
    return () => document.removeEventListener('keydown', onKey)
  }, [remind, block, care])

  function answer(proceed: boolean) {
    if (!remind) return
    if (proceed && muteNext) {
      try { localStorage.setItem(REMIND_MUTED_KEY, '1') } catch { /* 下次再問 */ }
    }
    remind.resolve(proceed)
    setRemind(null)
  }

  // 同時命中好幾類（企劃）：順序固定為 個資 → 口語暴力 → 詐騙（contentCheck 就是照這個順序排的），
  // 標題用排最前面的那一類；每類一段說明，「可以直接發出」那句只在最後出現一次（用標題那一類的）
  const first = remind ? REMIND_TEXT[remind.hits[0].kind] : null

  return (
    <>
      {remind && first && (
        <div className="cr-safety-mask" onClick={() => answer(false)}>
          <div className="cr-safety-modal" role="alertdialog" aria-label={first.title} onClick={(e) => e.stopPropagation()}>
            <div className="cr-safety-head warn">
              <AlertTriangle size={20} strokeWidth={2} aria-hidden="true" /><span>{first.title}</span>
            </div>
            {remind.hits.map(({ kind, word }) => (
              <p className="cr-safety-desc" key={kind}>{REMIND_TEXT[kind].body(word)}</p>
            ))}
            <p className="guard-ok">{first.ok}</p>
            <label className="cr-safety-check">
              <input type="checkbox" checked={muteNext} onChange={(e) => setMuteNext(e.target.checked)} />
              <span>之後不用再提醒我</span>
            </label>
            <div className="cr-safety-actions">
              <button className="cr-safety-secondary" type="button" onClick={() => answer(false)}>修改一下</button>
              <button className="cr-safety-primary" type="button" onClick={() => answer(true)}>仍要發出</button>
            </div>
          </div>
        </div>
      )}

      {block && (
        <div className="cr-safety-mask" onClick={() => setBlock(null)}>
          <div className="cr-safety-modal" role="alertdialog" aria-label={block.title} onClick={(e) => e.stopPropagation()}>
            {/* 教學／販售、約人一起：被擋的人可能自己就在危機裡，不用警告三角形，跟關心卡一樣用愛心（企劃；UI 定案中）。
                叫別人傷害自己的那一類是對著別人說的，維持警告 */}
            {block.code === 'CONTENT_BLOCKED_SUICIDE_METHOD' || block.code === 'CONTENT_BLOCKED_SUICIDE_INVITE' ? (
              <div className="cr-safety-head">
                <Heart size={20} strokeWidth={2} aria-hidden="true" /><span>{block.title}</span>
              </div>
            ) : (
              <div className="cr-safety-head warn">
                <AlertTriangle size={20} strokeWidth={2} aria-hidden="true" /><span>{block.title}</span>
              </div>
            )}
            {block.lines.map((line) => <p className="cr-safety-desc" key={line}>{line}</p>)}
            <div className="cr-safety-actions">
              <button className="cr-safety-primary" type="button" onClick={() => setBlock(null)}>回去修改</button>
            </div>
          </div>
        </div>
      )}

      {care && (
        <div className="cr-safety-mask" onClick={() => setCare(null)}>
          <div className="cr-safety-modal" role="dialog" aria-label="謝謝你願意說出來" onClick={(e) => e.stopPropagation()}>
            <div className="cr-safety-head">
              <Heart size={20} strokeWidth={2} aria-hidden="true" /><span>謝謝你願意說出來</span>
            </div>
            <p className="cr-safety-desc">如果現在很難受，不用一個人撐著，這些地方有人可以聽你說</p>
            <ul className="care-lines">
              {SUPPORT_LINES.map((line) => (
                <li key={line.phone}>
                  <a href={`tel:${line.phone}`}>{line.name}<strong>{line.phone}</strong></a>
                </li>
              ))}
            </ul>
            <p className="care-note">{SENT_TEXT[care.scope]}</p>
            <div className="cr-safety-actions">
              <button className="cr-safety-primary" type="button" onClick={() => setCare(null)}>收起</button>
            </div>
          </div>
        </div>
      )}
    </>
  )
}
