/**
 * 測試版的「Google Play」：產生假的購買憑證，並記住這台裝置買過什麼（拿來模擬恢復購買）。
 *
 * 後端只認「購買憑證」，不認「模擬結果」——假憑證的格式是 fake:{success|fail|cancel}:{隨機}，
 * 走的路跟之後接 Google Play 完全一樣：Play 付完款給一張憑證，App 把它送到後端兌換。
 * 換成真的時只換這個檔案。
 */

export type FakeOutcome = 'success' | 'fail' | 'cancel'

const STORAGE_KEY = 'same-day-fake-purchases'

export function fakeToken(outcome: FakeOutcome): string {
  const random = typeof crypto !== 'undefined' && 'randomUUID' in crypto
    ? crypto.randomUUID().replace(/-/g, '')
    : Math.random().toString(36).slice(2) + Date.now().toString(36)
  return `fake:${outcome}:${random}`
}

/** 付款成功的憑證記下來：真的 Play 也會記得這個帳號買過什麼，恢復購買時交出來。 */
export function rememberPurchase(planId: string, purchaseToken: string) {
  try {
    const list = remembered()
    list.push({ planId, purchaseToken })
    localStorage.setItem(STORAGE_KEY, JSON.stringify(list))
  } catch {
    // 記不住就只是不能恢復，不影響這次購買
  }
}

export function remembered(): { planId: string; purchaseToken: string }[] {
  try {
    const parsed = JSON.parse(localStorage.getItem(STORAGE_KEY) ?? '[]')
    return Array.isArray(parsed) ? parsed : []
  } catch {
    return []
  }
}
