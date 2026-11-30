import { request } from '../../shared/api/httpClient'

/** 回顧（UI 規格 4.2）。沒有權限時後端回 403，前端不負責藏資料。 */

export type ReviewEntry = { id: string; content: string; eventType: string; emotionTags: string[]; createdAt: string }
export type ReviewDay = {
  date: string
  hasEntry: boolean
  mood: string | null
  emotionTags: string[]
  eventType: string | null
  entries: ReviewEntry[]
}
export type EventCount = { eventType: string; count: number }
export type ReviewSummary = {
  range: string
  from: string
  to: string
  topEventTypes: EventCount[]
  moodSeries: { date: string; mood: string | null }[]
}
export type MonthCard = {
  period: string
  daysWritten: number
  entryCount: number
  mood: string | null
  emotionCounts: Record<string, number>
  topEventTypes: EventCount[]
  complete: boolean
  enoughData: boolean
  daysNeeded: number
  saved: boolean
}
export type YearBook = {
  period: string
  daysWritten: number
  entryCount: number
  mood: string | null
  topEventTypes: EventCount[]
  months: { period: string; daysWritten: number; mood: string | null }[]
  complete: boolean
  enoughData: boolean
  saved: boolean
}
export type AiMonthReview = {
  period: string
  text: string
  daysWritten: number
  enoughData: boolean
  daysNeeded: number
  generator: string
  saved: boolean
}

export const getDays = (from?: string, to?: string) => {
  const params = new URLSearchParams()
  if (from) params.set('from', from)
  if (to) params.set('to', to)
  const query = params.toString()
  return request<ReviewDay[]>(`/api/review/days${query ? `?${query}` : ''}`)
}
export const getSummary = (range: '4w' | '3m' | '6m') => request<ReviewSummary>(`/api/review/summary?range=${range}`)
export const getMonthCard = (period: string) => request<MonthCard>(`/api/review/month/${period}`)
export const getYearBook = (year: number) => request<YearBook>(`/api/review/year/${year}`)
export const getAiConsent = () => request<{ enabled: boolean }>('/api/review/ai-consent')
export const setAiConsent = (enabled: boolean, deleteExisting = false) =>
  request<{ enabled: boolean }>('/api/review/ai-consent', { method: 'PUT', body: JSON.stringify({ enabled, deleteExisting }) })
export const getAiMonth = (period: string) => request<AiMonthReview>(`/api/review/ai-month/${period}`)

/** 沒有 Plus（PLUS_REQUIRED）。httpClient 的 ApiError 帶著後端的錯誤代碼。 */
export const needsPlus = (error: unknown) => (error as { code?: string } | null)?.code === 'PLUS_REQUIRED'

/** AI 月回顧還沒開啟（AI_CONSENT_REQUIRED）。 */
export const needsConsent = (error: unknown) => (error as { code?: string } | null)?.code === 'AI_CONSENT_REQUIRED'
