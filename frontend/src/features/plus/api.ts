import { request } from '../../shared/api/httpClient'

/** 同頻 Plus 的 API（UI 規格 4.1）。只在付費分支用得到。 */

export type Plan = { id: string; period: 'month' | 'year'; price: number; currency: 'TWD'; trialDays: number }

export type PlusStatusName = 'none' | 'trial' | 'active' | 'canceled' | 'grace' | 'expired'

export type PlusStatus = {
  status: PlusStatusName
  planId: string | null
  trialEligible: boolean
  trialEndsAt: string | null
  chargeStartsAt: string | null
  currentPeriodEnd: string | null
  graceEndsAt: string | null
  autoRenew: boolean
  /** 目前這筆訂閱有沒有鎖價（管理頁用） */
  priceLocked: boolean
  /** 現在開始訂閱會不會鎖價（方案頁用） */
  priceLockEligible: boolean
  isTest: boolean
  entitlements: { reviewLong: boolean; aiMonthReview: boolean; writingPrompts: boolean; sharedPoints: boolean }
}

export const getPlans = () => request<Plan[]>('/api/plus/plans')
export const getPlusStatus = () => request<PlusStatus>('/api/plus/status')

export function purchasePlus(planId: string, purchaseToken: string) {
  return request<PlusStatus>('/api/plus/purchase', { method: 'POST', body: JSON.stringify({ planId, purchaseToken }) })
}

export function restorePlus(purchases: { planId: string; purchaseToken: string }[]) {
  return request<{ found: boolean; status: PlusStatus }>('/api/plus/restore', {
    method: 'POST',
    body: JSON.stringify({ purchases }),
  })
}

export type MockAction = 'cancel' | 'renew-fail' | 'renew' | 'expire'
export const mockPlus = (action: MockAction) => request<PlusStatus>(`/api/plus/mock/${action}`, { method: 'POST' })
