import { useState } from 'react'
import PlusIntroSheet from '../plus/PlusIntroSheet'
import './shared-points.css'

/**
 * 你們今天的共同點（UI 規格 S16）。只有付費分支會載入。
 *
 * 後端決定誰看得到：Plus 的回應帶 sharedPoints 陣列；免費的回應根本沒有這個欄位。
 *  - 有幾句 → 一點一行，不顯示分數
 *  - 空陣列 → 這張卡沒有可展開的，不畫任何東西
 *  - 沒有欄位（免費）→ 展開後最下面一行小字連結，點了打開單項介紹卡（S2）
 * 句子只來自卡片上已經顯示的資料（見後端 SharedPointsService），這裡不推論任何東西。
 */

export type SharedPoint = { kind: string; text: string }

export function SharedPointsList({ points }: { points: SharedPoint[] | undefined }) {
  if (!points?.length) return null
  return (
    <div className="shared-points">
      <p className="swipe-today-label">你們今天的共同點</p>
      {/* 每點一條，沿用卡片上方配對理由那條的樣式（UI 校對） */}
      {points.map((p) => (
        <div key={p.kind + p.text} className="swipe-resonance-strip shared-points-strip">
          <span className="swipe-resonance-dot" />
          <span>{p.text}</span>
        </div>
      ))}
    </div>
  )
}

export function SharedPointsTeaser({ points }: { points: SharedPoint[] | undefined }) {
  const [open, setOpen] = useState(false)
  if (points !== undefined) return null
  return (
    <>
      <button type="button" className="shared-points-link" onClick={(e) => { e.stopPropagation(); setOpen(true) }}>
        看看你們還有哪些共同點
      </button>
      {open && (
        <PlusIntroSheet
          title="你們今天的共同點"
          description="配對時多看一點，你們在哪些地方剛好同頻"
          onClose={() => setOpen(false)}
        />
      )}
    </>
  )
}
