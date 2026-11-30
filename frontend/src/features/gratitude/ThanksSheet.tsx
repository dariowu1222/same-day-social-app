import { useEffect, useState } from 'react'
import { createPortal } from 'react-dom'
import { X } from 'lucide-react'
import { getThanksPresets, thankReply, type ThanksPreset } from './api'

type Props = {
  rantId: string
  replyId: string
  onClose: () => void
  /** 送出成功。呼叫端負責顯示「已經把謝謝送到了」並把這則標成已謝過。 */
  onThanked: (replyId: string) => void
}

/**
 * 謝謝這則回應（UI 規格 S19）。只能從預設文案選一句，不能自由輸入——
 * 自由輸入擋不住聯絡方式，也會變成騷擾管道。
 *
 * 樣式沿用檢舉面板（report-*）：同一種「從底部升起、選一個、送出」的互動，看起來就該一樣。
 */
export default function ThanksSheet({ rantId, replyId, onClose, onThanked }: Props) {
  const [presets, setPresets] = useState<ThanksPreset[] | null>(null)
  const [chosen, setChosen] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  useEffect(() => {
    let alive = true
    getThanksPresets(rantId)
      .then((res) => { if (alive) setPresets(res.data) })
      .catch(() => { if (alive) setError('讀不到句子，請稍後再試') })
    return () => { alive = false }
  }, [rantId])

  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => { if (event.key === 'Escape' && !busy) onClose() }
    document.addEventListener('keydown', onKeyDown)
    return () => document.removeEventListener('keydown', onKeyDown)
  }, [busy, onClose])

  async function send() {
    if (!chosen || busy) return
    setBusy(true)
    setError('')
    try {
      await thankReply(rantId, replyId, chosen)
      onThanked(replyId)
      onClose()
    } catch (e) {
      setError(e instanceof Error ? e.message : '沒有送出，請稍後再試')
      setBusy(false)
    }
  }

  return createPortal(
    <div className="report-mask" onClick={busy ? undefined : onClose}>
      <div className="report-sheet" onClick={(e) => e.stopPropagation()} role="dialog" aria-label="謝謝這則回應">
        <div className="report-head">
          <span className="report-title">謝謝這則回應</span>
          <button type="button" className="report-close" onClick={onClose} disabled={busy} aria-label="關閉">
            <X size={18} />
          </button>
        </div>
        <div className="report-body">
          {!presets && !error && <p className="report-lead">載入中</p>}
          {presets && (
            <div className="report-options" role="radiogroup" aria-label="選一句謝謝">
              {presets.map((preset) => (
                <button
                  key={preset.id}
                  type="button"
                  role="radio"
                  aria-checked={chosen === preset.id}
                  className={`report-option${chosen === preset.id ? ' selected' : ''}`}
                  onClick={() => setChosen(preset.id)}
                >
                  <span className="report-option-label">{preset.text}</span>
                </button>
              ))}
            </div>
          )}
          {error && <span className="report-error">{error}</span>}
        </div>
        <div className="report-actions">
          <button type="button" className="report-cancel" onClick={onClose} disabled={busy}>取消</button>
          <button type="button" className="report-submit" onClick={send} disabled={!chosen || busy}>
            {busy ? '送出中' : '送出'}
          </button>
        </div>
      </div>
    </div>,
    document.body,
  )
}
