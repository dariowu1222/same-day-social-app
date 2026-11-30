import { useId } from 'react'

type Props = {
  /** overlap＝Plus（兩顆圓交疊、交疊處填漸層）；apart＝免費版（兩顆圓互看、不交疊） */
  variant?: 'overlap' | 'apart'
  size?: number
  /** 交疊過場用：加上 class 讓 CSS 控制三拍動畫 */
  animate?: boolean
}

/**
 * 交疊標誌（UI 規格 0.3）。珊瑚＝我（跟我的頭像同色）、綠＝對方（跟配對同色）。
 * 只用在方案頁、我的頁方案卡、購買流程、管理頁；別人看不到任何人的 Plus 標誌。
 */
export default function PlusMark({ variant = 'overlap', size = 48, animate = false }: Props) {
  const id = useId().replace(/:/g, '')
  const overlap = variant === 'overlap'
  const left = overlap ? 23 : 15
  const right = overlap ? 37 : 45
  return (
    <svg
      className={`plus-mark${animate ? ' is-animated' : ''}`}
      width={size * 1.5}
      height={size}
      viewBox="0 0 60 40"
      role="img"
      aria-label={overlap ? '同頻 Plus' : '同頻'}
    >
      <defs>
        <linearGradient id={`g${id}`} x1="0" y1="0" x2="1" y2="0">
          <stop offset="0%" stopColor="#c9502f" />
          <stop offset="100%" stopColor="#4caf7d" />
        </linearGradient>
        <clipPath id={`c${id}`}>
          <circle cx={left} cy="20" r="13" />
        </clipPath>
      </defs>
      <circle className="plus-mark-me" cx={left} cy="20" r="13" fill="#c9502f" fillOpacity={overlap ? 0.28 : 0.9} />
      <circle className="plus-mark-them" cx={right} cy="20" r="13" fill="#4caf7d" fillOpacity={overlap ? 0.28 : 0.9} />
      {overlap && (
        <circle
          className="plus-mark-overlap"
          cx={right}
          cy="20"
          r="13"
          fill={`url(#g${id})`}
          clipPath={`url(#c${id})`}
        />
      )}
    </svg>
  )
}
