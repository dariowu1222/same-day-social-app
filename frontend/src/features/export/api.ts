import { getAuthToken, request } from '../../shared/api/httpClient'

/** 匯出我的原始資料（UI 規格 S24）。只在付費分支用得到。 */

export type ExportStatus = {
  exportId: string
  /** ready／failed／expired（後端整理是同步的，所以沒有「準備中」） */
  status: 'ready' | 'failed' | 'expired' | 'preparing'
  createdAt: string
  expiresAt: string
}

export const latestExport = () => request<ExportStatus | null>('/api/account/export/latest')
export const requestExport = () => request<ExportStatus>('/api/account/export', { method: 'POST' })

/**
 * 下載是一個檔案，不是 ApiResponse，所以這裡是唯一自己呼叫 fetch 的地方（request() 會把內容當成回應格式解析）。
 * 網頁版：存成檔案。App 內的 WebView 不支援這種下載，先試系統分享；兩個都不行就回 false。
 */
export async function downloadExport(exportId: string): Promise<boolean> {
  const base = import.meta.env.VITE_API_BASE_URL ?? ''
  const token = getAuthToken()
  const res = await fetch(`${base}/api/account/export/${encodeURIComponent(exportId)}/download`, {
    headers: token ? { Authorization: `Bearer ${token}` } : {},
  })
  if (!res.ok) throw new Error(res.status === 404 ? '這份匯出已經過期，請重新匯出' : '下載沒有成功，請再試一次')

  const blob = await res.blob()
  const name = `tongpin-export-${new Date().toISOString().slice(0, 10)}.json`
  const file = new File([blob], name, { type: 'application/json' })
  if (typeof navigator.canShare === 'function' && navigator.canShare({ files: [file] })) {
    try {
      await navigator.share({ files: [file], title: '我的同頻資料' })
      return true
    } catch {
      // 使用者關掉分享面板：退回下載
    }
  }

  const url = URL.createObjectURL(blob)
  const a = document.createElement('a')
  a.href = url
  a.download = name
  document.body.appendChild(a)
  a.click()
  a.remove()
  window.setTimeout(() => URL.revokeObjectURL(url), 1000)
  return true
}
