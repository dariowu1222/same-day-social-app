// 沒放照片時的那張臉：品牌裡代表「對方」的那顆綠色的圓。
// 頭像（Avatar.tsx）和配對卡共用同一套顏色與挑色規則，同一個人在聊天列表和
// 配對卡上才會是同一個底色。

// 底色有三種，依使用者 ID 固定挑一種——連續幾個人都沒照片時，
// 至少不是一整排一模一樣的圖。
const TINTS = ['#dcebe3', '#e6ecd8', '#d8e8e6']

export function tintFor(seed: string): string {
  let hash = 0
  for (let i = 0; i < seed.length; i++) {
    hash = (hash * 31 + seed.charCodeAt(i)) | 0
  }
  return TINTS[Math.abs(hash) % TINTS.length]
}

const PORTRAIT_PREFIX = 'data:image/svg+xml,'

/**
 * 配對卡用的直式版本（4:5），做成 data: 網址。
 *
 * 卡片上那個位置是一個 <img>，給它網址最省事，不必為了「沒照片」另寫一套版面。
 * 以前這裡是向外部圖庫要一張隨機風景照，網址裡帶著對方的使用者 ID：
 * 那張照片看起來像對方自己放的，其實不是；而且每發一張牌就把一個 ID 送給外站。
 *
 * 臉刻意畫得比頭像裡小、而且放在正中間：看對方資料時照片區會壓到只剩卡片的四分之一高，
 * 圖是置中裁切的（object-fit: cover），臉太大或偏上偏下都會被切掉。
 * 以手機（卡片寬約 390）和電腦版（寬約 480）最扁的情況算過，半徑 60 都還在可見範圍內。
 */
export function fallbackPortrait(seed: string): string {
  const svg =
    '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 400 500">' +
    `<rect width="400" height="500" fill="${tintFor(seed)}"/>` +
    '<circle cx="200" cy="250" r="60" fill="#3f7d5e"/>' +
    '<ellipse cx="183.4" cy="240.8" rx="7.4" ry="10.2" fill="#33241b"/>' +
    '<ellipse cx="212" cy="240.8" rx="7.4" ry="10.2" fill="#33241b"/>' +
    '</svg>'
  return PORTRAIT_PREFIX + encodeURIComponent(svg)
}

/** 這個網址是不是上面那張佔位圖（而不是對方真的放的照片）。 */
export function isFallbackPortrait(url: string | undefined): boolean {
  return !!url && url.startsWith(PORTRAIT_PREFIX)
}
