import { useEffect, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { getAwaitingRants } from './api'
import type { RantPost } from './types'
import { MODE_LABELS } from './rantModes'
import { timeAgo } from '../../shared/lib/timeAgo'

const PER_VIEW = 3

/**
 * 樹洞的電腦版右欄（UI 電腦版規格 12.6）：「等一個回應」。
 * 挑幾篇還沒人回應的貼文，讓想接住別人的人有地方開始。
 * 不做熱門、標籤統計、寫作提示；「說說看」已經常駐在左側欄，搜尋移到標題列。
 * 只在電腦版渲染（呼叫端用 useIsDesktop 判斷），手機版連 DOM 都沒有。
 */
export default function RantSide() {
  const navigate = useNavigate()
  const [posts, setPosts] = useState<RantPost[] | null>(null)
  const [start, setStart] = useState(0)

  useEffect(() => {
    let alive = true
    getAwaitingRants()
      .then((res) => { if (alive) setPosts(res.success && Array.isArray(res.data) ? res.data : []) })
      .catch(() => { if (alive) setPosts([]) })
    return () => { alive = false }
  }, [])

  const list = posts ?? []
  const shown = list.length <= PER_VIEW
    ? list
    : Array.from({ length: PER_VIEW }, (_, i) => list[(start + i) % list.length])

  return (
    <aside className="rant-side">
      <section className="rant-side-card" aria-labelledby="rant-awaiting-title">
        <h2 id="rant-awaiting-title" className="rant-side-title">等一個回應</h2>
        {posts === null ? null : list.length === 0 ? (
          <p className="rant-awaiting-empty">大家的心事都有人接住了</p>
        ) : (
          <>
            <ul className="rant-awaiting-list">
              {shown.map((post) => (
                <li key={post.id}>
                  <button type="button" className="rant-awaiting-item" onClick={() => navigate(`/rant/${post.id}`)}>
                    <span className="rant-awaiting-meta">
                      <span className="tag rc-mode" data-mode={post.mode}>{MODE_LABELS[post.mode] ?? post.mode}</span>
                      <span className="rant-awaiting-time">{timeAgo(post.createdAt)}</span>
                    </span>
                    <span className="rant-awaiting-text">{post.content}</span>
                  </button>
                </li>
              ))}
            </ul>
            {list.length > PER_VIEW && (
              <button type="button" className="rant-awaiting-more" onClick={() => setStart((s) => (s + PER_VIEW) % list.length)}>
                換幾篇 ›
              </button>
            )}
          </>
        )}
      </section>
    </aside>
  )
}
