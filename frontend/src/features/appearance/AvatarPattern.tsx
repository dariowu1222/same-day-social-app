import type { ReactNode } from 'react'
import './avatar-pattern.css'

/**
 * 樹洞分身造型的紋樣（UI 規格 S18，座標照規格的「紋樣 SVG」逐字抄）。
 *
 * 疊在現有頭像的底色上、首字的下層：父層用 isolation 建一個堆疊層，紋樣 z-index -1，
 * 會畫在父層底色之上、首字之下。顏色是 currentColor＝那顆頭像的 --rc-tone-*-fg。
 * 線條透明度日 22%／夜 30%，填實區塊日 14%／夜 20%（在 avatar-pattern.css）。
 * 裁切靠父層的圓角加 overflow hidden。
 *
 * 不認得的代號（例如還沒上架、或素面）就什麼都不畫——維持現在的素面頭像。
 */

type Shape = { lines?: ReactNode; fill?: ReactNode }

const SHAPES: Record<string, Shape> = {
  avatar_dots: {
    fill: [8, 20, 32].flatMap((y) => [8, 20, 32].map((x) => <circle key={`${x}-${y}`} cx={x} cy={y} r={2.2} />)),
  },
  avatar_diagonal: {
    lines: <path d="M0 19 L19 0 M0 33 L33 0 M7 40 L40 7 M21 40 L40 21" />,
  },
  avatar_rings: {
    lines: <><circle cx={20} cy={20} r={10} /><circle cx={20} cy={20} r={16} /></>,
  },
  avatar_twin: {
    // 交疊處不填色：交疊填色是 Plus 標誌。UI 驗收後放大（原本 r=7 在小尺寸被首字擋住像素面）
    lines: <><circle cx={13} cy={20} r={9} /><circle cx={27} cy={20} r={9} /></>,
  },
  avatar_b1_free_vline: {
    lines: <path d="M10 0 L10 40 M20 0 L20 40 M30 0 L30 40" />,
  },
  avatar_b1_free_corner: {
    fill: <rect x={20} y={20} width={20} height={20} />,
  },
  avatar_b1_wave: {
    lines: (
      <path d="M0 10 Q5 5 10 10 T20 10 T30 10 T40 10 M0 20 Q5 15 10 20 T20 20 T30 20 T40 20 M0 30 Q5 25 10 30 T20 30 T30 30 T40 30" />
    ),
  },
  // UI 驗收後移到右下角：原本斜線劃過首字，像刪除線
  avatar_b1_leaf: {
    lines: <path d="M20 38 L38 20 M25 33 L25.5 27 M30 28 L30.5 22 M25 33 L31 32.5 M30 28 L36 27.5" />,
  },
  avatar_b1_grid: {
    lines: <path d="M13 0 L13 40 M27 0 L27 40 M0 13 L40 13 M0 27 L40 27" />,
  },
  avatar_b1_half: {
    fill: <rect x={0} y={0} width={20} height={40} />,
  },
}

export default function AvatarPattern({ styleId }: { styleId: string | null | undefined }) {
  const shape = styleId ? SHAPES[styleId] : undefined
  if (!shape) return null
  return (
    <svg className="avatar-pattern" viewBox="0 0 40 40" aria-hidden="true" focusable="false">
      {shape.fill && <g className="avatar-pattern-fill" fill="currentColor">{shape.fill}</g>}
      {shape.lines && (
        <g className="avatar-pattern-lines" fill="none" stroke="currentColor" strokeWidth={2.4} strokeLinecap="round" strokeLinejoin="round">
          {shape.lines}
        </g>
      )}
    </svg>
  )
}
