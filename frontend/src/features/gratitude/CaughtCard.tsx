import './gratitude.css'

type Props = {
  count: number
  /** 「逐一道謝」：捲到下一則還沒謝過的回應並打開道謝面板。沒有可以謝的就不給這顆。 */
  onThankNext?: () => void
  onDismiss: () => void
}

/**
 * 這篇有 N 個人回應了你（UI 規格 S23）。要不要顯示由後端判斷（showCaughtCard），這裡只負責畫。
 *
 * 用「回應」不用「接住」：接住是發文者自己的感受，單純有人回應，系統不能替他說是被接住了。
 */
export default function CaughtCard({ count, onThankNext, onDismiss }: Props) {
  return (
    <section className="caught-card" aria-label="回應你的人">
      <div className="caught-card-dots" aria-hidden="true">
        <span className="caught-dot me" />
        <span className="caught-dot glow" />
        <span className="caught-dot them" />
      </div>
      <p className="caught-card-text">這篇有 {count} 個人回應了你</p>
      <div className="caught-card-actions">
        {onThankNext && (
          <button type="button" className="keycap-btn" onClick={onThankNext}>逐一道謝</button>
        )}
        <button type="button" className="caught-card-dismiss" onClick={onDismiss}>收起</button>
      </div>
    </section>
  )
}
