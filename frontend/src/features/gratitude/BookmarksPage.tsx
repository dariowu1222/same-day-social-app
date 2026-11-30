import { useEffect, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { ChevronLeft } from 'lucide-react'
import { getBookmarks, unbookmarkReply, type BookmarkItem } from './api'
import './gratitude.css'
import '../plus/paid-topbar.css'

function dateText(iso: string | null) {
  if (!iso) return ''
  const at = new Date(iso)
  return `${at.getMonth() + 1}月${at.getDate()}日`
}

/**
 * 收藏讓你被接住的回應（UI 規格 S22）。只存參照：原回應被收回或下架時，
 * 這裡顯示「這則回應已經不在了」，可以從清單移除。
 */
export default function BookmarksPage() {
  const navigate = useNavigate()
  const [items, setItems] = useState<BookmarkItem[] | null>(null)
  const [failed, setFailed] = useState(false)

  useEffect(() => {
    getBookmarks().then((res) => setItems(res.data)).catch(() => setFailed(true))
  }, [])

  async function remove(item: BookmarkItem) {
    const before = items
    setItems((list) => list?.filter((x) => x.rantReplyId !== item.rantReplyId) ?? null)
    try {
      await unbookmarkReply(item.rantPostId, item.rantReplyId)
    } catch {
      setItems(before) // 沒移除成功就放回去
    }
  }

  return (
    <div className="page gratitude-page">
      <div className="detail-topbar">
        <button className="detail-back-btn" type="button" onClick={() => navigate(-1)} aria-label="返回">
          <ChevronLeft size={22} />
        </button>
        <span className="detail-topbar-title">收藏的回應</span>
      </div>

      {failed && <p className="gratitude-empty">暫時讀不到，請稍後再試</p>}
      {items?.length === 0 && <p className="gratitude-empty">讓你好過一點的回應，可以收在這裡</p>}

      {items && items.length > 0 && (
        <div className="gratitude-list">
          {items.map((item) => (
            <div key={item.rantReplyId} className="gratitude-item">
              {item.gone ? (
                <div className="gratitude-item-row">
                  <p className="gratitude-item-gone">這則回應已經不在了</p>
                  <button type="button" className="caught-card-dismiss" onClick={() => remove(item)}>移除</button>
                </div>
              ) : (
                <>
                  <button
                    type="button"
                    className="gratitude-item"
                    style={{ padding: 0, background: 'none' }}
                    onClick={() => navigate(`/rant/${item.rantPostId}`)}
                  >
                    <p className="gratitude-item-body">{item.replyContent}</p>
                    {item.postExcerpt && <p className="gratitude-item-meta">出自〈{item.postExcerpt}〉</p>}
                  </button>
                  <div className="gratitude-item-row">
                    <p className="gratitude-item-meta">{dateText(item.repliedAt)}</p>
                    <button type="button" className="caught-card-dismiss" onClick={() => remove(item)}>取消收藏</button>
                  </div>
                </>
              )}
            </div>
          ))}
        </div>
      )}
    </div>
  )
}
