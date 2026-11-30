/**
 * 主題配色（UI 規格 S17）。每款覆寫 01-tokens-base.css 的 --theme-* 變數，日夜各一組。
 * 不覆寫：樹洞頭像三種底色、Plus 漸層、心情顏色、檢舉色。
 *
 * 色票只寫在這裡：套用時產生一段 CSS 掛到 <head>，預覽卡也讀同一份，不會兩邊對不上。
 * 只有付費分支 import，主線建置不會進到包裡。
 */

export const PALETTE_KEYS = [
  'bg', 'title', 'secondary', 'card-bg', 'card-border', 'tag-bg',
  'btn', 'divider', 'text', 'muted', 'nav-bg', 'nav-border',
] as const

type Key = (typeof PALETTE_KEYS)[number]
type Set = Record<Key, string>
export type Palette = { day: Set; night: Set }

/** 預設＝現在的暖米底加綠（照抄 01-tokens-base.css，只給預覽卡用，不會輸出成 CSS） */
const DEFAULT: Palette = {
  day: {
    bg: '#faf7f2', title: '#4a7c59', secondary: '#7aaa88', 'card-bg': '#ffffff', 'card-border': '#e8e0d4',
    'tag-bg': '#f0ebe3', btn: '#5a9e6a', divider: '#e8e0d4', text: '#4a3f35', muted: '#b0a090',
    'nav-bg': 'rgba(255, 255, 255, 0.9)', 'nav-border': '#e8e0d4',
  },
  night: {
    bg: '#050208', title: 'rgba(200, 245, 180, 0.9)', secondary: 'rgba(150, 210, 130, 0.55)',
    'card-bg': 'rgba(20, 35, 18, 0.7)', 'card-border': 'rgba(100, 200, 80, 0.12)', 'tag-bg': 'rgba(60, 120, 40, 0.3)',
    btn: 'rgba(60, 140, 50, 0.6)', divider: 'rgba(80, 160, 60, 0.15)', text: 'rgba(200, 245, 180, 0.85)',
    muted: 'rgba(150, 210, 130, 0.55)', 'nav-bg': 'rgba(8, 12, 6, 0.85)', 'nav-border': 'rgba(80, 160, 60, 0.15)',
  },
}

export const PALETTES: Record<string, Palette> = {
  default: DEFAULT,
  // 黃昏：暖橘陶
  dusk: {
    day: {
      bg: '#fbf1ea', title: '#b5562f', secondary: '#d98b5f', 'card-bg': '#fffaf6', 'card-border': '#f0dccd',
      'tag-bg': '#f6e4d6', btn: '#c96a42', divider: '#f0dccd', text: '#4d3428', muted: '#b39686',
      'nav-bg': 'rgba(255, 250, 246, 0.9)', 'nav-border': '#f0dccd',
    },
    night: {
      bg: '#120a10', title: 'rgba(250, 190, 150, 0.9)', secondary: 'rgba(230, 150, 120, 0.55)',
      'card-bg': 'rgba(45, 22, 25, 0.7)', 'card-border': 'rgba(230, 130, 100, 0.14)', 'tag-bg': 'rgba(150, 70, 60, 0.3)',
      btn: 'rgba(200, 100, 70, 0.6)', divider: 'rgba(230, 130, 100, 0.14)', text: 'rgba(250, 215, 195, 0.85)',
      muted: 'rgba(230, 160, 130, 0.55)', 'nav-bg': 'rgba(18, 10, 14, 0.85)', 'nav-border': 'rgba(230, 130, 100, 0.15)',
    },
  },
  // 森林：深綠，比預設更沉、更冷
  forest: {
    day: {
      bg: '#f2f5ee', title: '#2f5d3a', secondary: '#6f9a72', 'card-bg': '#fbfdf9', 'card-border': '#dbe5d4',
      'tag-bg': '#e4ece0', btn: '#3f7a4c', divider: '#dbe5d4', text: '#2f3a2f', muted: '#93a58f',
      'nav-bg': 'rgba(251, 253, 249, 0.9)', 'nav-border': '#dbe5d4',
    },
    night: {
      bg: '#040a06', title: 'rgba(170, 225, 170, 0.9)', secondary: 'rgba(120, 190, 130, 0.55)',
      'card-bg': 'rgba(14, 32, 20, 0.72)', 'card-border': 'rgba(90, 170, 100, 0.14)', 'tag-bg': 'rgba(40, 100, 55, 0.3)',
      btn: 'rgba(50, 130, 70, 0.6)', divider: 'rgba(90, 170, 100, 0.14)', text: 'rgba(190, 235, 190, 0.85)',
      muted: 'rgba(130, 190, 140, 0.55)', 'nav-bg': 'rgba(4, 10, 6, 0.85)', 'nav-border': 'rgba(90, 170, 100, 0.15)',
    },
  },
  // 港口：灰藍
  harbor: {
    day: {
      bg: '#f1f5f8', title: '#2e5a78', secondary: '#6e93ad', 'card-bg': '#fbfdfe', 'card-border': '#d8e3ec',
      'tag-bg': '#e2ebf2', btn: '#3b6f92', divider: '#d8e3ec', text: '#2c3a45', muted: '#8fa3b3',
      'nav-bg': 'rgba(251, 253, 254, 0.9)', 'nav-border': '#d8e3ec',
    },
    night: {
      bg: '#03070c', title: 'rgba(170, 210, 240, 0.9)', secondary: 'rgba(120, 170, 210, 0.55)',
      'card-bg': 'rgba(14, 26, 40, 0.72)', 'card-border': 'rgba(90, 150, 200, 0.14)', 'tag-bg': 'rgba(40, 80, 120, 0.3)',
      btn: 'rgba(50, 110, 160, 0.6)', divider: 'rgba(90, 150, 200, 0.14)', text: 'rgba(195, 225, 245, 0.85)',
      muted: 'rgba(130, 175, 210, 0.55)', 'nav-bg': 'rgba(3, 7, 12, 0.85)', 'nav-border': 'rgba(90, 150, 200, 0.15)',
    },
  },
}

/** 商店的項目代號（theme_dusk）→ 配色代號（dusk）。預設回 null。 */
export function paletteOf(itemId: string | null | undefined): string | null {
  const id = itemId?.replace(/^theme_/, '')
  return id && id !== 'default' && PALETTES[id] ? id : null
}

/** 一組色票變成 inline style（預覽卡用）。 */
export function paletteStyle(set: Set): Record<string, string> {
  return Object.fromEntries(PALETTE_KEYS.map((key) => [`--theme-${key}`, set[key]]))
}

function block(selector: string, set: Set) {
  return `${selector}{${PALETTE_KEYS.map((key) => `--theme-${key}:${set[key]};`).join('')}}`
}

/**
 * :root[data-palette] 比 01-tokens-base.css 的 :root、[data-theme="dark"] 都更具體，
 * 不必管載入順序。夜間那組再多一個屬性，蓋得過日間那組。
 */
function css() {
  return Object.entries(PALETTES)
    .filter(([id]) => id !== 'default')
    .map(([id, p]) => block(`:root[data-palette="${id}"]`, p.day) + block(`:root[data-theme="dark"][data-palette="${id}"]`, p.night))
    .join('\n')
}

const STYLE_ID = 'same-day-palettes'
const STORAGE_KEY = 'same-day-palette'

/** 套用配色並記在這台裝置上（下次開 App 先套，不必等 API）。null＝回到預設。 */
export function applyPalette(id: string | null) {
  if (!document.getElementById(STYLE_ID)) {
    const style = document.createElement('style')
    style.id = STYLE_ID
    style.textContent = css()
    document.head.appendChild(style)
  }
  const root = document.documentElement
  if (id) root.setAttribute('data-palette', id)
  else root.removeAttribute('data-palette')
  try {
    if (id) localStorage.setItem(STORAGE_KEY, id)
    else localStorage.removeItem(STORAGE_KEY)
  } catch {
    // 記不住只是下次要等 API 才套上
  }
}

export function rememberedPalette(): string | null {
  try {
    const id = localStorage.getItem(STORAGE_KEY)
    return id && PALETTES[id] ? id : null
  } catch {
    return null
  }
}

/** 登出時拿掉，下一個登入的人不會看到上一個人的配色。 */
export function clearPalette() {
  document.documentElement.removeAttribute('data-palette')
  try { localStorage.removeItem(STORAGE_KEY) } catch { /* 無妨 */ }
}
