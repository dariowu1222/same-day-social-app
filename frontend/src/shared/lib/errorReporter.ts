import { Capacitor } from '@capacitor/core'
import { APP_VERSION, APP_BUILD } from './appVersion'

/**
 * 前端錯誤回報。
 *
 * 為什麼需要：App 在使用者手機上壞掉（整頁白掉、按了沒反應）時，後端完全不會知道——
 * 請求根本沒送出來。這裡攔住「沒有任何程式接住」的錯誤，送一筆很小的回報給自己的後端，
 * 後端只把它寫成一行紀錄（規則見後端的 ClientErrorIntake）。
 *
 * 送什麼：錯誤的種類與訊息、發生在程式的哪一行、當時在哪一個頁面、App 版本與平台。
 * 不送什麼：登入憑證、使用者是誰、畫面上的任何內容、網址裡的參數與代碼。
 * 訊息在送出前就先遮過一次（信箱、憑證、長數字、被引用的資料片段），後端收到會再遮一次。
 *
 * 絕對不能做的事：因為回報本身出錯而再丟出錯誤（會變成無限迴圈），
 * 或是影響 App 本來的行為。所以每一步都包著，失敗就算了。
 */

export type ErrorKind = 'error' | 'unhandledrejection'

export type ErrorReport = {
  kind: ErrorKind
  name: string
  message: string
  stack: string
  route: string
  appVersion: string
  build: string
  platform: string
}

/** 開一次 App 最多送幾筆。壞掉的畫面常常每次重繪都丟同一個錯，沒有上限會一直送 */
export const MAX_REPORTS_PER_LOAD = 5

// 這幾個上限加起來，最壞情況（全部是中文字）送出去的內容也在 8 KB 以內——
// 後端單筆只收 8 KB，超過會整筆退回。
const MAX_MESSAGE = 300
const MAX_STACK = 2000
const MAX_FRAMES = 12
// 遮蔽用的比對在很長的字串上會變成平方級的運算，在出錯的當下卡住畫面只會更糟。
// 所以先截短再比對——反正最後只留幾百個字。
const MAX_MESSAGE_SCAN = 600
const MAX_FRAME_SCAN = 400
const MAX_LINES_SCANNED = 200

// 不是我們的程式出錯：
// · ResizeObserver 那兩句是 Chrome 排版時的提醒，畫面一切正常
// · 「Script error.」是瀏覽器不肯透露細節的外站腳本錯誤，收了也無從查起
const NOISE = [/^ResizeObserver loop/i, /^Script error\.?$/i]

/**
 * 目前在哪一頁。只留頁面本身：問號後面的參數丟掉（聊天室代碼在那裡），
 * 看起來像代碼的段落換成 :id。固定路徑只有英文字母與連字號，其餘一律當成代碼。
 */
export function routeOf(hash: string): string {
  const path = hash.replace(/^#/, '').split(/[?#]/)[0]
  const segments = path.split('/').filter(Boolean)
    .map(segment => (/^[A-Za-z-]{1,24}$/.test(segment) ? segment : ':id'))
  return ('/' + segments.join('/')).slice(0, 80)
}

/** 把可能是個人資料或憑證的片段蓋掉。單引號裡的是屬性名稱（程式碼），留著。 */
export function scrub(text: string, maskNumbers: boolean): string {
  let out = text
    // 換行以外的控制字元換成空白（它們在 JSON 裡一個字會變成六個位元組）
    // eslint-disable-next-line no-control-regex
    .replace(/[\u0000-\u0009\u000b-\u001f\u007f]/g, ' ')
    // 網址的參數與井號後面的東西
    .replace(/([a-z][a-z0-9+.-]*:\/\/[^\s)?#]*)[?#][^\s):]*/gi, '$1')
    .replace(/eyJ[A-Za-z0-9_-]{8,}(?:\.[A-Za-z0-9_-]+){0,2}/g, '[token]')
    .replace(/[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}/g, '[email]')
    // 解析 JSON 失敗時瀏覽器會引用一小段內容，用雙引號包著
    .replace(/"[^"]*"/g, '"[…]"')
  if (maskNumbers) out = out.replace(/\d{7,}/g, '[number]')
  return out
}

function describe(value: unknown): { name: string; message: string; stack: string } {
  if (value instanceof Error) {
    return { name: value.name || 'Error', message: value.message ?? '', stack: value.stack ?? '' }
  }
  if (typeof value === 'string') {
    return { name: 'NonError', message: value, stack: '' }
  }
  // 什麼都沒帶（例如 Promise.reject() 不給理由）。沒有訊息也沒有位置的話，送了也查不出東西
  if (value == null) {
    return { name: 'NonError', message: '', stack: '' }
  }
  // 被丟出來的不是 Error（例如直接丟一個物件）。不把物件內容送出去——
  // 那可能是一包 API 回應；只說它是什麼型別。
  return { name: 'NonError', message: Object.prototype.toString.call(value), stack: '' }
}

// 一行「位置」長什麼樣子。結尾一定是「:行:列」，或是瀏覽器內建函式的幾種固定寫法
const CHROME_FRAME = /^at \S.*?(?::\d+:\d+\)?|\(<anonymous>\)|\(native\)|\(index \d+\))$/
const SAFARI_FRAME = /^[^@]*@(?:\S+:\d+(?::\d+)?|\[native code\])$/

/**
 * 堆疊只留「在哪裡」的行，而且只留最靠近出錯點的幾行。
 *
 * Chrome 的堆疊開頭是把訊息再寫一次。訊息已經另外送了（而且遮過），這裡不能再留一份：
 * 位置的數字是不遮的（那就是行列），混進來的訊息行裡有電話號碼的話會原樣送出去。
 * 所以不是「看起來像」就收，而是要長得完全是一行位置才收。
 */
export function framesOf(stack: string): string[] {
  const lines = stack.split('\n', MAX_LINES_SCANNED)
    .map(line => line.trim().slice(0, MAX_FRAME_SCAN))
    .filter(Boolean)
  // 有任何一行是 Chrome 的格式，就只收那個格式——這時帶 @ 的行一定是訊息，不是位置
  const chrome = lines.filter(line => CHROME_FRAME.test(line))
  const frames = chrome.length > 0 ? chrome : lines.filter(line => SAFARI_FRAME.test(line))
  return frames.slice(0, MAX_FRAMES)
}

export type ReporterEnvironment = {
  route: () => string
  appVersion: string
  build: string
  platform: string
}

/**
 * 回報的規則（哪些要送、同一個錯只送一次、一次開啟的上限），跟「怎麼送」分開，
 * 這樣不用瀏覽器也能驗規則。
 */
export function createReporter(send: (report: ErrorReport) => void, env: ReporterEnvironment) {
  const seen = new Set<string>()
  let sent = 0

  return function handle(kind: ErrorKind, value: unknown, fallbackFrame = ''): boolean {
    try {
      if (sent >= MAX_REPORTS_PER_LOAD) return false

      const { name, message, stack } = describe(value)
      if (!message && !stack && !fallbackFrame) return false
      if (NOISE.some(pattern => pattern.test(message))) return false

      const frames = framesOf(stack)
      if (frames.length === 0 && fallbackFrame) frames.push(fallbackFrame)
      // 同一個訊息、同一個出錯位置就當成同一個錯
      const key = `${name}|${message}|${frames[0] ?? ''}`
      if (seen.has(key)) return false
      seen.add(key)
      sent += 1

      send({
        kind,
        name: name.slice(0, 60),
        message: scrub(message.slice(0, MAX_MESSAGE_SCAN), true).slice(0, MAX_MESSAGE),
        stack: scrub(frames.join('\n'), false).slice(0, MAX_STACK),
        route: env.route(),
        appVersion: env.appVersion,
        build: env.build,
        platform: env.platform,
      })
      return true
    } catch {
      return false
    }
  }
}

function post(report: ErrorReport) {
  try {
    const base = (import.meta.env.VITE_API_BASE_URL ?? '').replace(/\/$/, '')
    // 不走 httpClient：那裡會帶登入憑證、401 時會重新整理頁面，兩件事這裡都不要。
    // keepalive 讓頁面正要關掉或重新整理時這一筆還是送得出去。
    void fetch(`${base}/api/client-errors`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(report),
      keepalive: true,
      credentials: 'omit',
    }).catch(() => { /* 沒網路或後端沒醒：算了，不重送 */ })
  } catch {
    /* 回報本身不能再丟錯 */
  }
}

let installed = false

/** 掛上去。只在正式建置作用——開發時錯誤直接看主控台就好，也不該送進正式的紀錄。 */
export function installErrorReporter() {
  if (installed || import.meta.env.DEV || typeof window === 'undefined') return
  installed = true

  const handle = createReporter(post, {
    route: () => routeOf(window.location.hash),
    appVersion: APP_VERSION,
    build: APP_BUILD,
    platform: Capacitor.getPlatform(),
  })

  window.addEventListener('error', (event) => {
    try {
      // 沒有 error 物件時（舊 WebView、外站腳本）退而求其次，用事件自己帶的訊息與位置
      const where = event.filename ? `at ${event.filename}:${event.lineno}:${event.colno}` : ''
      handle('error', event.error ?? event.message, where)
    } catch { /* 見檔頭 */ }
  })

  window.addEventListener('unhandledrejection', (event) => {
    try {
      handle('unhandledrejection', event.reason)
    } catch { /* 見檔頭 */ }
  })
}
