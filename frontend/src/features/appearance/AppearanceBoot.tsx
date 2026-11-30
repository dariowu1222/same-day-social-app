import { useEffect } from 'react'
import { getStoreItems } from './api'
import { applyPalette, clearPalette, paletteOf, rememberedPalette } from './palettes'

/**
 * 登入後把使用者套用的主題配色掛上去。不畫任何東西。
 * 先套這台裝置記住的（不必等 API），API 回來再以後端為準。登出（元件卸下）就拿掉。
 */
export default function AppearanceBoot() {
  useEffect(() => {
    const remembered = rememberedPalette()
    if (remembered) applyPalette(remembered)

    let alive = true
    getStoreItems('theme')
      .then((res) => {
        if (!alive) return
        applyPalette(paletteOf(res.data.find((x) => x.equipped)?.id))
      })
      .catch(() => {
        // 讀不到就維持記住的那組
      })
    return () => {
      alive = false
      clearPalette()
    }
  }, [])

  return null
}
