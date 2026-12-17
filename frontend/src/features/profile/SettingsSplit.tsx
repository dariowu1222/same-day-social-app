import { Navigate, Outlet } from 'react-router-dom'
import type { ComponentType } from 'react'
import { useIsDesktop } from '../../shared/hooks/useIsDesktop'

/**
 * 設定的電腦版雙欄（UI 電腦版規格 4.7）：左欄是設定頁全部內容，右欄是選中的子頁。
 *
 * 掛在路由的版面層：/settings、/account、/security、/settings/privacy、
 * /settings/notifications、/settings/feedback 都包在這裡。左欄在子頁之間切換時不會重掛。
 * 手機版直接透傳子路由（<Outlet />），路由、返回鍵、畫面都跟以前一樣。
 */
export default function SettingsSplit({ SettingsPage }: { SettingsPage: ComponentType }) {
  const isDesktop = useIsDesktop()
  if (!isDesktop) return <Outlet />
  return (
    <div className="page settings-split-page">
      <SettingsPage />
      <section className="settings-split-pane">
        <Outlet />
      </section>
    </div>
  )
}

/**
 * /settings 本身：手機是設定頁；電腦版左欄已經是設定頁了，右欄直接開第一項（通知）。
 * 以前右欄是一整片空白加一句「選左邊一個項目」，進設定要多點一次才看得到東西。
 * 用 replace：按瀏覽器的上一頁會回到進設定之前那一頁，不會卡在 /settings 又被導回來。
 */
export function SettingsIndex({ SettingsPage }: { SettingsPage: ComponentType }) {
  const isDesktop = useIsDesktop()
  if (!isDesktop) return <SettingsPage />
  return <Navigate to="/settings/notifications" replace />
}
