import { useEffect, useState } from 'react'
import { request } from '../../shared/api/httpClient'
import './writing-prompts.css'

/**
 * 樹洞寫作引導（UI 規格 S15，Plus）。只有付費分支會載入。
 *
 * 免費帳號後端回空陣列，這裡就什麼都不畫——發文頁跟現在完全一樣，沒有上鎖題組、沒有升級按鈕。
 * 點一個主題片只換輸入框的提示文字（placeholder），不寫進內容：不幫使用者把話講完。
 * 「收起引導」記在這台裝置上。
 */

type Prompt = { id: string; group: string; text: string }

const HIDDEN_KEY = 'same-day-writing-prompts-hidden'

function readHidden() {
  try { return localStorage.getItem(HIDDEN_KEY) === '1' } catch { return false }
}

export default function WritingPrompts({ selected, onPick }: { selected: string | null; onPick: (prompt: Prompt | null) => void }) {
  const [prompts, setPrompts] = useState<Prompt[]>([])
  const [hidden, setHidden] = useState(readHidden)

  useEffect(() => {
    request<Prompt[]>('/api/rant/prompts').then((res) => setPrompts(res.data ?? [])).catch(() => {})
  }, [])

  if (!prompts.length) return null

  function toggle() {
    const next = !hidden
    setHidden(next)
    if (next) onPick(null)
    try { localStorage.setItem(HIDDEN_KEY, next ? '1' : '0') } catch { /* 記不住無妨 */ }
  }

  return (
    <div className="wp">
      <div className="wp-head">
        {/* 跟同一頁的「想被怎麼回應」「標籤」同一個小標樣式 */}
        <h2 className="new-post-label wp-title">寫作引導</h2>
        <button type="button" className="wp-toggle" onClick={toggle} aria-pressed={!hidden}>
          {hidden ? '打開引導' : '收起引導'}
        </button>
      </div>
      {!hidden && (
        <div className="wp-row" role="list">
          {prompts.map((p, i) => (
            <span key={p.id} className="wp-item" role="listitem">
              {/* 每組前面放分組名稱的小標籤，不另外做分頁 */}
              {(i === 0 || prompts[i - 1].group !== p.group) && <span className="wp-group">{p.group}</span>}
              <button type="button" className={`wp-chip${selected === p.id ? ' is-on' : ''}`}
                onClick={() => onPick(selected === p.id ? null : p)}>
                {p.text}
              </button>
            </span>
          ))}
        </div>
      )}
    </div>
  )
}
