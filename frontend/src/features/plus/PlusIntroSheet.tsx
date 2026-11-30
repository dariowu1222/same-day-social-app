import { createPortal } from 'react-dom'
import { useNavigate } from 'react-router-dom'
import PlusMark from './PlusMark'
import { COPY } from './format'
import './plus.css'

type Props = {
  title: string
  description: string
  onClose: () => void
}

/**
 * 單項功能介紹卡（UI 規格 S2）。免費使用者點到 Plus 功能時，只介紹被點到的那一項，
 * 不丟整張方案表。主按鈕「看方案」、次按鈕「先不用」。
 */
export default function PlusIntroSheet({ title, description, onClose }: Props) {
  const navigate = useNavigate()
  return createPortal(
    <div className="report-mask" onClick={onClose}>
      <div className="report-sheet" onClick={(e) => e.stopPropagation()} role="dialog" aria-label={title}>
        <div className="report-body plus-intro">
          <PlusMark size={40} />
          <p className="plus-fail-title">{title}</p>
          <p className="plus-feature-desc">{description}</p>
        </div>
        <div className="report-actions">
          <button type="button" className="report-cancel" onClick={onClose}>{COPY.skip}</button>
          <button type="button" className="report-submit" onClick={() => navigate('/plus')}>看方案</button>
        </div>
      </div>
    </div>,
    document.body,
  )
}
