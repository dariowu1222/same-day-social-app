import { useEffect, useState } from 'react'
import { createPortal } from 'react-dom'
import { ChevronRight, X } from 'lucide-react'
import { ApiError } from '../../shared/api/httpClient'
import { twDate } from '../plus/format'
import { downloadExport, latestExport, requestExport, type ExportStatus } from './api'
import './export.css'

const COPY = {
  row: '匯出我的資料',
  rowReady: '下載我的資料',
  rowHint: '整理成檔案，準備好會通知你',
  until: (date: string) => `${date}前可以下載`,
  title: '匯出我的資料',
  includes: ['今日紀錄', '我發的樹洞貼文和回應', '收到的感謝', '收藏的回應', '回顧成品（每月心情卡、年度回顧冊、AI 月回顧）', '個人資料'],
  excludes: '別人寫的內容只會附上你回應或收藏的那一則，不會匯出其他人的完整資料',
  format: '格式是一個 JSON 檔，可以用文字編輯器打開，在 App 裡會打開分享面板，選一個地方存下來',
  start: '開始準備',
  preparing: '正在整理你的資料，可以先離開，好了會在通知中心告訴你',
  ready: '你的資料已經整理好了',
  failed: '這次沒有整理成功，請再試一次',
  retry: '再試一次',
  today: '今天已經匯出過了，明天可以再試',
}

type Sheet = { kind: 'closed' } | { kind: 'intro' } | { kind: 'preparing' } | { kind: 'failed'; reason: string }

/**
 * 隱私頁「資料使用」區塊下的一列（UI 規格 S24）。任何訂閱狀態都能用。
 * 有一份還能下載的：這一列變成「下載我的資料」加期限；過期或沒有：「匯出我的資料」。
 */
export default function ExportDataRow() {
  const [latest, setLatest] = useState<ExportStatus | null>(null)
  const [sheet, setSheet] = useState<Sheet>({ kind: 'closed' })
  const [toast, setToast] = useState('')

  useEffect(() => {
    latestExport().then((res) => setLatest(res.data)).catch(() => {})
  }, [])

  function flash(text: string) {
    setToast(text)
    window.setTimeout(() => setToast(''), 2400)
  }

  const downloadable = latest?.status === 'ready'

  async function start() {
    setSheet({ kind: 'preparing' })
    try {
      const res = await requestExport()
      setLatest(res.data)
      if (res.data.status === 'ready') {
        setSheet({ kind: 'closed' })
        flash(COPY.ready)
      } else {
        setSheet({ kind: 'failed', reason: COPY.failed })
      }
    } catch (e) {
      const reason = e instanceof ApiError && e.code === 'EXPORT_ALREADY_TODAY' ? COPY.today : COPY.failed
      setSheet({ kind: 'failed', reason })
    }
  }

  async function download() {
    if (!latest) return
    try {
      await downloadExport(latest.exportId)
    } catch (e) {
      flash(e instanceof Error ? e.message : COPY.failed)
      latestExport().then((res) => setLatest(res.data)).catch(() => {})
    }
  }

  return (
    <>
      {/* 跟同頁的開關列同款 .settings-row（UI 手機驗收）：標題＋一行說明＋箭頭，沒有底色；狀態寫在說明那一行 */}
      <button type="button" className="settings-row export-row" onClick={() => (downloadable ? void download() : setSheet({ kind: 'intro' }))}>
        <span className="settings-row-text">
          <span className="settings-row-label">{downloadable ? COPY.rowReady : COPY.row}</span>
          <span className="settings-row-hint">{downloadable ? COPY.until(twDate(latest.expiresAt)) : COPY.rowHint}</span>
        </span>
        <ChevronRight size={16} className="export-row-chevron" aria-hidden="true" />
      </button>

      {sheet.kind !== 'closed' && createPortal(
        <div className="report-mask" onClick={() => setSheet({ kind: 'closed' })}>
          <div className="report-sheet" onClick={(e) => e.stopPropagation()} role="dialog" aria-label={COPY.title}>
            <div className="report-head">
              <span className="report-title">{COPY.title}</span>
              <button type="button" className="report-close" onClick={() => setSheet({ kind: 'closed' })} aria-label="關閉"><X size={18} /></button>
            </div>
            <div className="report-body">
              {sheet.kind === 'intro' && (
                <>
                  <ul className="export-list">{COPY.includes.map((x) => <li key={x}>{x}</li>)}</ul>
                  <p className="export-note">{COPY.excludes}</p>
                  <p className="export-note">{COPY.format}</p>
                </>
              )}
              {sheet.kind === 'preparing' && <p className="export-status" aria-live="polite">{COPY.preparing}</p>}
              {sheet.kind === 'failed' && <p className="export-status" role="alert">{sheet.reason}</p>}
            </div>
            <div className="report-actions">
              {sheet.kind === 'intro' && <button type="button" className="report-submit" onClick={() => void start()}>{COPY.start}</button>}
              {sheet.kind === 'failed' && sheet.reason !== COPY.today && (
                <button type="button" className="report-submit" onClick={() => void start()}>{COPY.retry}</button>
              )}
            </div>
          </div>
        </div>,
        document.body,
      )}

      {toast && <div className="center-toast">{toast}</div>}
    </>
  )
}
