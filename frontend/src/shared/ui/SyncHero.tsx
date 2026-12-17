import { useLayoutEffect, useRef, type CSSProperties } from 'react'

// 合成愛心那一下往外噴的小點
const SPARKS = [20, 80, 140, 200, 260, 320]

/**
 * 歡迎頁的主視覺：兩顆圓，靠在一起就是一顆愛心。
 *
 * 珊瑚那顆是我，綠的是對方；平常各自浮著、互相看著。merged 變成 true 的時候
 * 兩顆滑到一起、綠的那顆變成同一個顏色、底下長出一個菱形——兩個圓加一個
 * 轉 45 度的方塊，正好是一顆愛心的形狀，不必另外畫一張圖。
 *
 * near 是「靠近了但還沒碰到」，新手引導的第二頁用。
 *
 * seeking 是「正在找」：兩顆圓不再各自上下浮，改成左右往對方靠一下又退開，
 * 用在配對載入中；找到了再把 merged 設成 true，就接著合成愛心。
 *
 * peek 是電腦版登入頁的預告：滑鼠移進或 Tab 進登入卡，兩顆圓各往中間靠 14px、停下來不浮；
 * 離開就回原位，不會合成（UI 電腦版規格 12.11，樣式在 17-desktop.css）。
 *
 * 全部只動 transform 和 opacity（樣式在 15-welcome.css）。
 */
export default function SyncHero({ merged, seeking = false, near = false, peek = false }: { merged: boolean; seeking?: boolean; near?: boolean; peek?: boolean }) {
  const root = useRef<HTMLDivElement>(null)

  // 兩顆圓平常各自上下浮動，而且刻意錯開半拍。要合成愛心時必須先回到同一條線上，
  // 不然兩個半邊一高一低，愛心是歪的。
  //
  // 直接把浮動的動畫拿掉會「跳」一下回原位。所以這裡先讀出它此刻飄到哪裡、
  // 把那個位置寫死，再用 0.3 秒滑回正中——跟兩顆圓往中間靠是同時發生的，看不出接縫。
  // 用 useLayoutEffect：要趕在這一格畫出來之前把位置接住。
  // 預告（peek）也要停止浮動，同一套接法：先接住此刻的位置再滑回正中
  const settle = merged || peek
  useLayoutEffect(() => {
    const bobs = root.current?.querySelectorAll<HTMLElement>('.sync-bob') ?? []
    bobs.forEach((el) => {
      if (!settle) {
        el.style.cssText = ''
        return
      }
      const now = getComputedStyle(el).transform
      el.style.animation = 'none'
      el.style.transform = now
      void el.offsetWidth
      el.style.transition = 'transform 0.3s'
      el.style.transform = 'none'
    })
  }, [settle])

  const ball = (
    <span className="sync-bob">
      <span className="sync-ball"><i /><i /></span>
    </span>
  )

  return (
    <div ref={root} className={`sync-hero${seeking ? ' is-seeking' : ''}${near ? ' is-near' : ''}${merged ? ' is-merged' : peek ? ' is-peek' : ''}`} aria-hidden="true">
      <span className="sync-diamond" />
      <span className="sync-dot sync-dot-me">{ball}</span>
      <span className="sync-dot sync-dot-you">{ball}</span>
      {SPARKS.map((deg) => (
        <span key={deg} className="sync-spark" style={{ ['--deg' as string]: `${deg}deg` } as CSSProperties} />
      ))}
    </div>
  )
}
