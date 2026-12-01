// 付費分支本機驗收用：在 backend/Data.paid-local 種樹洞貼文、聊天室與通知，給截圖用。
//
// 用法（在 worktree 根目錄，本機後端 5100 要開著）：
//   node scripts/paid-local-seed-social.mjs
// 可以重複執行：每次都先清掉樹洞、聊天、通知與配對紀錄，再重新種一次。
//
// 做法是打本機 5100 的 API（發文、回應、互相按喜歡、傳訊息），不是手寫 JSON——
// 欄位格式一定跟後端一致，通知也是後端照真實流程產生的。只有兩件 API 做不到的事直接改檔：
//   ・一篇貼文放圖片：上傳要連 Supabase Storage，本機刻意不連，所以貼文建立後把圖片換成內嵌的 SVG
//   ・一間聊天室設成已關閉（到期唯讀）：正常要閒置 30 天
// 登入用 frontend/public/local-signin.html 裡的本機測試 token（只對本機後端有效、不進版控）。
// 只動 Data.paid-local，不碰 backend/Data、不連任何資料庫。

import { execFileSync } from 'node:child_process'
import { existsSync, readFileSync, writeFileSync } from 'node:fs'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..')
const dataDir = join(root, 'backend', 'Data.paid-local')
const API = process.env.PAID_LOCAL_API ?? 'http://localhost:5100'

const signin = readFileSync(join(root, 'frontend', 'public', 'local-signin.html'), 'utf8')
const accounts = JSON.parse(signin.match(/const accounts = (\[.*?\]);/s)[1])
const token = Object.fromEntries(accounts.map((a) => [a.userId, a.token]))
const U = (n) => `user_seed_00${n}`

const file = (name) => join(dataDir, `${name}.json`)
const read = (name) => (existsSync(file(name)) ? JSON.parse(readFileSync(file(name), 'utf8')) : [])
const write = (name, data) => writeFileSync(file(name), JSON.stringify(data, null, 2), 'utf8')

async function call(user, method, path, body) {
  const res = await fetch(API + path, {
    method,
    headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${token[user]}` },
    body: body === undefined ? undefined : JSON.stringify(body),
  })
  const json = await res.json().catch(() => ({}))
  if (!res.ok || json.success === false) throw new Error(`${method} ${path}（${user}）→ ${res.status} ${json.code ?? ''} ${json.message ?? ''}`)
  return json.data
}

// ── 0. 先跑配對重置（修正使用者格式、候選人今日、清空配對），再清掉樹洞／聊天／通知 ──
execFileSync(process.execPath, [join(root, 'scripts', 'paid-local-reset-matches.mjs')], { stdio: 'inherit' })
for (const name of ['rantPosts', 'chatRooms', 'chatMessages', 'chatMemberSettings', 'notifications']) write(name, [])

// ── 1. 樹洞貼文：6 種回應方式都有，作者分散 ──
const posts = [
  [2, 'GIVE_ADVICE', '主管今天又在會議上點名我，明明不是我的問題。大家遇到這種情況會怎麼回應？', ['職場']],
  [1, 'COMFORT_ME', '最近每天都很晚睡，早上起來還是很累，有點撐不太住', ['睡眠']],
  [3, 'DISTRACT_ME', '下雨天困在家裡，推薦我一部輕鬆的電影吧', ['電影']],
  [4, 'JUST_SAYING', '今天在路上看到很漂亮的晚霞，就想說一下', []],
  [5, 'RANT_TOGETHER', '捷運又誤點二十分鐘，整個早上的行程都被打亂', ['通勤']],
  [6, 'FIND_SIMILAR', '有人也是越長大越不知道怎麼交朋友嗎', ['朋友']],
  [7, 'COMFORT_ME', '想家了，一個人在外地工作第三年', ['家人']],
  [8, 'JUST_SAYING', '終於把拖了很久的房間整理完，空間變大心情也變好', []],
]
const created = []
for (const [n, mode, content, hashTags] of posts) {
  created.push(await call(U(n), 'POST', '/api/rants', { content, mode, hashTags }))
}
const [advice, mine, movie] = created

// 回應與回應的回應：直接寫進貼文。檔案模式的回應 API 找貼文時只認資料庫、也不支援回應的回應（main 既有行為，不在這次改）
const nick = { 1: '晨光裡的貓', 2: '雨天的窗', 3: '還好的一天', 4: '溫柔的海浪', 5: '慢慢來的人', 6: '小小的光', 7: '深夜的書頁', 8: '剛剛好的溫度' }
let seq = 0
const reply = (n, content, parentReplyId = null) => ({
  id: `reply_seed_${++seq}`, userId: U(n), nickname: nick[n], content, parentReplyId,
  imageUrl: null, thumbUrl: null, audioUrl: null, likeCount: 0,
  createdAt: new Date(Date.now() - (60 - seq) * 60_000).toISOString(),
})
const replies = {
  [advice.id]: [reply(3, '可以會後私下找主管說明事情經過，比在會議上辯解好')],
  [mine.id]: [reply(4, '辛苦了，今天早點休息，不用把自己逼太緊')],
  [movie.id]: [reply(5, '推薦《海鷗食堂》，很療癒')],
}
replies[advice.id].push(reply(2, '謝謝，我明天試試看', replies[advice.id][0].id), reply(6, '先把當時的訊息紀錄整理好，有證據比較安心'))
replies[mine.id].push(reply(1, '謝謝你，今天會早點睡', replies[mine.id][0].id), reply(8, '我最近也是，睡前放下手機有幫助'))
write('rantPosts', read('rantPosts').map((p) => (replies[p.id] ? { ...p, replies: replies[p.id], replyCount: replies[p.id].length } : p)))

// 一篇放圖片（內嵌 SVG，不連外）
const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="800" height="600"><defs><linearGradient id="g" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#f6b48f"/><stop offset="1" stop-color="#7a6fb0"/></linearGradient></defs><rect width="800" height="600" fill="url(#g)"/><circle cx="560" cy="380" r="70" fill="#ffd8a8" opacity="0.9"/></svg>`
const img = `data:image/svg+xml;base64,${Buffer.from(svg).toString('base64')}`
const sunset = created[3].id
write('rantPosts', read('rantPosts').map((p) => (p.id === sunset ? { ...p, imageUrls: [img], thumbUrls: [img], imageUrl: img } : p)))

// ── 2. 聊天室：#1 跟 #3、#4、#6 互相按喜歡 → 開三間聊天室，也會產生配對成立通知 ──
const deck1 = await call(U(1), 'GET', `/api/matches/today/${U(1)}`)
const rooms = {}
for (const n of [3, 4, 6]) {
  const mine1 = deck1.find((c) => c.matchedUserId === U(n))
  if (!mine1) throw new Error(`#1 的牌堆裡沒有 #${n}`)
  await call(U(1), 'POST', `/api/matches/${mine1.matchId}/like`)
  const theirs = (await call(U(n), 'GET', `/api/matches/today/${U(n)}`)).find((c) => c.matchedUserId === U(1))
  if (!theirs) throw new Error(`#${n} 的牌堆裡沒有 #1`)
  const result = await call(U(n), 'POST', `/api/matches/${theirs.matchId}/like`)
  if (!result.chatRoomId) throw new Error(`#1 和 #${n} 沒有開成聊天室`)
  rooms[n] = result.chatRoomId
}

// 跟 #3 的聊天：12 則來回，含一則引用
const talk = [
  [3, '嗨，看到你今天也很累，辛苦了'],
  [1, '哈哈對啊，最近睡不太好'],
  [3, '我也是，常常滑手機滑到很晚'],
  [1, '你都怎麼讓自己早點睡？'],
  [3, '最近試著睡前聽爵士樂，滿有用的'],
  [1, '我也喜歡爵士樂！你都聽誰的？'],
  [3, 'Bill Evans 跟 Chet Baker 比較多'],
  [1, '下次推薦我幾首'],
  [3, '好啊，我整理一個清單給你'],
  [1, '謝謝你，今天聊得很開心'],
  [3, '我也是，明天見'],
]
let quoteTarget = null
for (const [n, content] of talk) {
  const msg = await call(U(n), 'POST', `/api/chats/${rooms[3]}/messages`, { content })
  if (content.startsWith('最近試著睡前')) quoteTarget = msg.id
}
await call(U(1), 'POST', `/api/chats/${rooms[3]}/messages`, { content: '這個方法我今晚就試', quotedMessageId: quoteTarget })

// 跟 #4 的聊天：幾則
await call(U(4), 'POST', `/api/chats/${rooms[4]}/messages`, { content: '你好，謝謝你在樹洞回我' })
await call(U(1), 'POST', `/api/chats/${rooms[4]}/messages`, { content: '不會，希望你今天好一點' })

// 跟 #6 的聊天：一則後設成已關閉（到期唯讀）
await call(U(6), 'POST', `/api/chats/${rooms[6]}/messages`, { content: '嗨，好久沒聊了' })
write('chatRooms', read('chatRooms').map((r) => (r.id === rooms[6] ? { ...r, expiredAt: new Date(Date.now() - 86_400_000).toISOString() } : r)))

// #1 的貼文收到兩則回應：補上對應的通知（上面直接寫檔，沒有走會發通知的那條路）
write('notifications', [
  ...read('notifications'),
  ...[[4, '辛苦了，今天早點休息，不用把自己逼太緊'], [8, '我最近也是，睡前放下手機有幫助']].map(([n, body], i) => ({
    id: `notif_seed_reply_${i + 1}`, recipientId: U(1), type: 'RANT_REPLY', title: '你的樹洞有新回應 🌱', body,
    linkType: 'rant', linkId: mine.id, isRead: i === 1, createdAt: new Date(Date.now() - (i + 1) * 3_600_000).toISOString(),
  })),
])

const notices = read('notifications').filter((x) => x.recipientId === U(1) || x.userId === U(1)).length
console.log(`已種好：樹洞貼文 ${created.length} 篇（含回應與回應的回應、1 篇有圖）、#1 的聊天室 3 間（1 間已關閉）、#1 的通知 ${notices} 則`)
