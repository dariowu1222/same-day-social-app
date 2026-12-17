import { useEffect } from 'react'

/**
 * 對話框開著時，按 Esc 關閉（跟點遮罩一樣）。
 * 電腦版用鍵盤的人需要；手機沒有實體鍵盤，不受影響。
 */
export function useEscapeKey(active: boolean, onClose: () => void) {
  useEffect(() => {
    if (!active) return
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') onClose() }
    document.addEventListener('keydown', onKey)
    return () => document.removeEventListener('keydown', onKey)
  }, [active, onClose])
}
