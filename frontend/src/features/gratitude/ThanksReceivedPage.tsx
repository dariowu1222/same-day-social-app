import { useEffect, useRef, useState } from 'react'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { ChevronLeft } from 'lucide-react'
import { getThanksReceived, type ThanksReceivedItem } from './api'
import './gratitude.css'
import '../plus/paid-topbar.css'

function dateText(iso: string) {
  const at = new Date(iso)
  return `${at.getMonth() + 1}月${at.getDate()}日`
}

/**
 * 收到的感謝（UI 規格 S20）。只有本人看得到；不顯示總數、不排行。
 * 從通知點進來會帶 ?focus={thanksId}，把那一則捲到眼前並標出來。
 * 樹洞是匿名的，署名一律「原PO」。
 */
export default function ThanksReceivedPage() {
  const navigate = useNavigate()
  const [params] = useSearchParams()
  const focus = params.get('focus')
  const [items, setItems] = useState<ThanksReceivedItem[] | null>(null)
  const [failed, setFailed] = useState(false)
  const focusedRef = useRef<HTMLButtonElement | null>(null)

  useEffect(() => {
    getThanksReceived().then((res) => setItems(res.data)).catch(() => setFailed(true))
  }, [])

  useEffect(() => {
    focusedRef.current?.scrollIntoView({ block: 'center' })
  }, [items])

  return (
    <div className="page gratitude-page">
      <div className="detail-topbar">
        <button className="detail-back-btn" type="button" onClick={() => navigate(-1)} aria-label="返回">
          <ChevronLeft size={22} />
        </button>
        <span className="detail-topbar-title">收到的感謝</span>
      </div>

      {failed && <p className="gratitude-empty">暫時讀不到，請稍後再試</p>}
      {items?.length === 0 && <p className="gratitude-empty">收到感謝的時候，會出現在這裡</p>}

      {items && items.length > 0 && (
        <div className="gratitude-list">
          {items.map((item) => (
            <button
              key={item.thanksId}
              ref={item.thanksId === focus ? focusedRef : undefined}
              type="button"
              className={`gratitude-item${item.thanksId === focus ? ' is-focused' : ''}`}
              onClick={() => navigate(`/rant/${item.rantPostId}`)}
            >
              <p className="gratitude-item-quote">「{item.presetText}」</p>
              <p className="gratitude-item-meta">
                原PO・{item.postDeleted ? '這則貼文已被作者刪除' : `〈${item.postExcerpt}〉`}
              </p>
              <p className="gratitude-item-body">你的回應：{item.replyExcerpt}</p>
              <p className="gratitude-item-meta">{dateText(item.createdAt)}</p>
            </button>
          ))}
        </div>
      )}
    </div>
  )
}
