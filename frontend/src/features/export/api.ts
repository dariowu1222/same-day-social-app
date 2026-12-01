import { Capacitor } from '@capacitor/core'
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
 * App：寫進 App 的暫存資料夾，再叫出系統分享面板，讓使用者存到「檔案」或傳給自己（WebView 不支援直接下載）。
 * 網頁版：直接存成檔案。
 */
export async function downloadExport(exportId: string): Promise<void> {
  const base = import.meta.env.VITE_API_BASE_URL ?? ''
  const token = getAuthToken()
  const res = await fetch(`${base}/api/account/export/${encodeURIComponent(exportId)}/download`, {
    headers: token ? { Authorization: `Bearer ${token}` } : {},
  })
  if (!res.ok) throw new Error(res.status === 404 ? '這份匯出已經過期，請重新匯出' : '下載沒有成功，請再試一次')

  const text = await res.text()
  const name = `tongpin-export-${new Date().toISOString().slice(0, 10)}.json`

  if (Capacitor.isNativePlatform()) {
    const [{ Filesystem, Directory, Encoding }, { Share }] = await Promise.all([
      import('@capacitor/filesystem'),
      import('@capacitor/share'),
    ])
    const written = await Filesystem.writeFile({ path: name, data: text, directory: Directory.Cache, encoding: Encoding.UTF8 })
    try {
      await Share.share({ title: '我的同頻資料', files: [written.uri], dialogTitle: '存到哪裡' })
    } catch {
      // 使用者關掉分享面板：不算失敗
    }
    return
  }

  const url = URL.createObjectURL(new Blob([text], { type: 'application/json' }))
  const a = document.createElement('a')
  a.href = url
  a.download = name
  document.body.appendChild(a)
  a.click()
  a.remove()
  window.setTimeout(() => URL.revokeObjectURL(url), 1000)
}
