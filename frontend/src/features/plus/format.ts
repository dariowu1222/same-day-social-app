/**
 * 方案相關畫面的文字。集中放在這裡：企劃會再審一次，到時候只改這個檔（UI 規格要求）。
 * 照全站規則，每行結尾不放句號。
 */

/**
 * 台灣時間的「12月8日」；不是今年的加上年份「2027年11月29日」——年繳的續訂日在明年，
 * 只寫月日會被看成今年。伺服器給的時間是 UTC，畫面一律換成台灣的日期。
 */
export function twDate(iso: string | null | undefined): string {
  if (!iso) return ''
  const pick = (at: Date) => {
    const parts = new Intl.DateTimeFormat('zh-TW', { timeZone: 'Asia/Taipei', year: 'numeric', month: 'numeric', day: 'numeric' })
      .formatToParts(at)
    const get = (type: string) => parts.find((p) => p.type === type)?.value ?? ''
    return { year: get('year'), month: get('month'), day: get('day') }
  }
  const date = pick(new Date(iso))
  const thisYear = pick(new Date()).year
  return `${date.year === thisYear ? '' : `${date.year}年`}${date.month}月${date.day}日`
}

/** 今天往後 n 天（只拿來在購買前預告日期；真正的日期以伺服器回來的為準）。 */
export function daysFromNow(days: number): string {
  return new Date(Date.now() + days * 86400000).toISOString()
}

export const price = (amount: number) => `NT$${amount.toLocaleString('en-US')}`
export const perPeriod = (period: 'month' | 'year') => (period === 'year' ? '年' : '月')
export const priceTag = (amount: number, period: 'month' | 'year') => `${price(amount)}／${perPeriod(period)}`

export const COPY = {
  title: '同頻 Plus',
  tagline: '把這段日子，慢慢看清楚',
  features: [
    { key: 'review', title: '長期回顧', desc: '看見好幾個月的起伏，還有一本「這一年的你」', to: '/review' },
    { key: 'prompts', title: '樹洞寫作引導', desc: '不知道從哪裡說起的時候，給你更多開頭', to: '/rant/new' },
    { key: 'shared', title: '你們今天的共同點', desc: '配對時多看一點，你們在哪些地方剛好同頻', to: '/' },
  ],
  oneTimeNote: '外觀主題與分身造型是單次購買，不需要訂閱',
  freeForever: '不訂閱也沒關係，寫今天、樹洞、配對、聊天、收藏和道謝，一直都是免費的',
  yearlyHint: (monthly: number) => `平均每月約 ${price(monthly)}`,
  termsTrial: (chargeDate: string, period: 'month' | 'year', amount: number) =>
    `前 7 天免費，${chargeDate}起每${perPeriod(period)} ${price(amount)}，自動續訂`,
  termsNoTrial: (period: 'month' | 'year', amount: number) =>
    `訂閱後立即收費，每${perPeriod(period)} ${price(amount)}，自動續訂`,
  termsReminder: '試用結束前 2 天會在 App 裡提醒你',
  /** 固定在主按鈕上方的條款摘要：不捲動就要看得到價格、週期、自動續訂、開始收費日、怎麼取消 */
  footerCancel: '可隨時在 Google Play 取消',
  termsCancel: '隨時可以在 Google Play 取消，取消後到本期結束前都能照常使用',
  termsPriceLock: '開賣後 90 天內開始訂閱的你，只要不中斷，續訂維持你訂閱時的價格',
  termsKeep: '到期或取消後，已經產生的回顧冊照樣看得到、可以匯出',
  ctaTrial: '開始 7 天免費試用',
  ctaSubscribe: '訂閱同頻 Plus',
  restore: '恢復購買',
  restoring: '恢復中',
  skip: '先不用',
  testBanner: '測試版本：不會真的扣款',
  confirmTitle: '確認訂閱',
  processing: '處理中',
  successTitle: '你已經是同頻 Plus',
  successTrial: (until: string, from: string, period: 'month' | 'year', amount: number) =>
    `試用到${until}，${from}起每${perPeriod(period)} ${price(amount)}`,
  successPrimary: '去看看我的回顧',
  successSecondary: '回到剛剛的地方',
  failTitle: '這次沒有訂閱成功',
  failNoCharge: '沒有扣款',
  failRetry: '再試一次',
  failTimeout: '連線逾時',
  restored: '已恢復同頻 Plus',
  restoreNone: '這個帳號沒有找到可恢復的購買',
  restoreFailed: '恢復失敗，請稍後再試',
  loadFailed: '方案資訊暫時讀不到',
  manage: '管理訂閱',
  manageCancel: '管理或取消訂閱',
  manageTestNote: '測試：正式版會開啟 Google Play',
  managePriceLock: '只要不中斷，續訂維持你訂閱時的價格',
  ownedAppearance: '已購買的外觀與造型',
  cancelTitle: '取消同頻 Plus',
  cancelDesc: (until: string) => `到${until}前照常使用，之後回到免費版。已經產生的回顧冊照樣看得到、可以匯出`,
  cancelConfirm: '取消訂閱',
  grace: (until: string) => `付款沒有成功，${until}前更新就不會中斷`,
  graceUpdate: '到 Google Play 更新付款方式',
  graceUpdateTest: '模擬更新成功',
  trialEnding: (from: string, period: 'month' | 'year', amount: number) =>
    `${from}起每${perPeriod(period)} ${price(amount)}，不想續訂可以在 Google Play 取消`,
  expiredTitle: '同頻 Plus 已經結束',
  expiredDesc: '你的回顧冊都還在，可以照常翻看和匯出，只是不會再產生新的',
  expiredPrimary: '看我的回顧冊',
  expiredSecondary: '知道了',
}
