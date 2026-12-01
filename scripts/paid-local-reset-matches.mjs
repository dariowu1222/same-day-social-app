// 付費分支本機驗收用：重置 backend/Data.paid-local 的配對測試資料，讓種子使用者每次都有卡可滑。
//
// 用法（在 worktree 根目錄）：node scripts/paid-local-reset-matches.mjs
// 後端每次都直接讀檔，改完不用重啟 5100。可以重複執行：每跑一次就把今天的配對紀錄清掉、
// 候選人的今日重新蓋成「現在」。
//
// 為什麼需要：從 backend/Data 複製過來的 users.json 是舊格式（欄位大寫開頭：Id、Nickname…），
// 後端讀檔用 camelCase，讀出來每個人的 id 都是空字串——連登入的人都找不到，牌堆永遠是空的。
// 這支把使用者重寫成後端讀得懂的格式，並補上配對卡會顯示的欄位（城市、興趣、個性），
// 這樣「你們今天的共同點」才有東西可以整理。
//
// 只動 Data.paid-local（不進版控），不碰 backend/Data、不連任何資料庫。

import { existsSync, readFileSync, writeFileSync, copyFileSync } from 'node:fs'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..')
const dataDir = join(root, 'backend', 'Data.paid-local')
if (!existsSync(dataDir)) {
  console.error('找不到 backend/Data.paid-local，先用 scripts/paid-local.ps1 啟動一次後端')
  process.exit(1)
}

const file = (name) => join(dataDir, `${name}.json`)
const read = (name) => (existsSync(file(name)) ? JSON.parse(readFileSync(file(name), 'utf8')) : [])
const write = (name, data) => writeFileSync(file(name), JSON.stringify(data, null, 2), 'utf8')

// 第一次執行先留一份原檔
for (const name of ['users', 'todayEntries', 'matches']) {
  if (existsSync(file(name)) && !existsSync(file(`${name}.before-reset`))) copyFileSync(file(name), file(`${name}.before-reset`))
}

// ── 使用者：8 位種子，都在台北市；#1（免費）與 #8（Plus）跟幾位候選人有重疊的興趣與個性 ──
const base = { gender: null, bio: '', valueTags: [], photoDataUrls: [], appearanceTags: [], status: 'ACTIVE', languages: [] }
const users = [
  { id: 'user_seed_001', nickname: '晨光裡的貓', birthday: '2000-11-02', interestTags: ['咖啡', '寫作', '獨處', '爵士樂'], personalityTags: ['慢熟', '愛笑'], bio: '平常喜歡在咖啡廳發呆，偶爾寫寫日記' },
  { id: 'user_seed_002', nickname: '雨天的窗', birthday: '1998-04-18', interestTags: ['閱讀', '咖啡', '散步'], personalityTags: ['慢熟', '細心'], bio: '下雨天最適合待在窗邊' },
  { id: 'user_seed_003', nickname: '還好的一天', birthday: '1999-07-09', interestTags: ['散步', '爵士樂', '電影'], personalityTags: ['愛笑', '隨和'], bio: '每天都還好，就很好' },
  { id: 'user_seed_004', nickname: '溫柔的海浪', birthday: '1997-01-25', interestTags: ['電影', '料理', '寫作'], personalityTags: ['愛笑', '慢熟'], bio: '喜歡聽海，也喜歡被聽見' },
  { id: 'user_seed_005', nickname: '慢慢來的人', birthday: '1996-09-30', interestTags: ['攝影', '單車', '咖啡'], personalityTags: ['隨和'], bio: '不急，慢慢來' },
  { id: 'user_seed_006', nickname: '小小的光', birthday: '2001-03-14', interestTags: ['料理', '電影', '貓'], personalityTags: ['愛笑'], bio: '收集生活裡的小確幸' },
  { id: 'user_seed_007', nickname: '深夜的書頁', birthday: '1995-12-05', interestTags: ['閱讀', '寫作', '散步'], personalityTags: ['慢熟'], bio: '晚上比較清醒' },
  { id: 'user_seed_008', nickname: '剛剛好的溫度', birthday: '1998-06-21', interestTags: ['電影', '料理', '散步'], personalityTags: ['愛笑', '隨和'], bio: '不冷不熱，剛剛好' },
].map((u) => ({ ...base, locationArea: '台北市', relationship: '單身', ...u }))
write('users', users)

// ── 候選人的今日：時間蓋成現在，情緒與想被回應的方式錯開，讓 #1／#8 送出任何心情都配得到人 ──
const now = Date.now()
const keep = read('todayEntries').filter((e) => !['user_seed_002', 'user_seed_003', 'user_seed_004', 'user_seed_005', 'user_seed_006', 'user_seed_007'].includes(e.userId))
const plan = [
  ['user_seed_002', 'WORK_STRESS', ['TIRED'], 'COMFORT_ME', '開會開到好累，想早點回家'],
  ['user_seed_003', 'SMALL_HAPPINESS', ['CALM'], 'JUST_LISTEN', '今天散步的時候風很舒服'],
  ['user_seed_004', 'RANDOM', ['CALM', 'TIRED'], 'COMFORT_ME', '說不上來，就是想安靜一下'],
  ['user_seed_005', 'WORK', ['ANXIOUS'], 'GIVE_ADVICE', '報告還沒寫完，有點慌'],
  ['user_seed_006', 'FRIENDSHIP', ['HAPPY'], 'JUST_LISTEN', '跟朋友吃到很好吃的拉麵'],
  ['user_seed_007', 'FAMILY', ['SAD', 'LONELY'], 'COMFORT_ME', '想起以前的事，有點想家'],
]
const fresh = plan.map(([userId, eventType, emotionTags, responseMode, content], i) => ({
  id: `today_reset_${userId}`,
  userId,
  content,
  eventType,
  emotionTags,
  valueTags: [],
  interestTags: [],
  responseMode,
  visibility: 'MATCH_ONLY',
  createdAt: new Date(now - (i + 1) * 60_000).toISOString(),
}))
write('todayEntries', [...keep, ...fresh])

// ── 配對紀錄清空：已滑過、已按過的都不算，牌堆重新發 ──
write('matches', [])

console.log('已重置：使用者 8 位（台北市、補上興趣與個性）、候選人今日 6 則、配對紀錄清空')
console.log('接著用 local-signin 登入 #1 或 #8，在今日頁選心情送出，就會有卡')
