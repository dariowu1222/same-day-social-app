import { apiPath, request } from '../../shared/api/httpClient'

/**
 * 樹洞的感謝、收藏、接住數（UI 規格 4.6，全部免費）。
 * 只在付費分支（PAID_OPTIONS）用得到：主線的後端沒有這些路由。
 */

export type ThanksPreset = { id: string; text: string }

export type ThanksReceivedItem = {
  thanksId: string
  rantPostId: string
  rantReplyId: string
  /** 貼文開頭幾個字。貼文被作者刪掉時是空字串（postDeleted = true）。 */
  postExcerpt: string
  postDeleted: boolean
  replyExcerpt: string
  presetText: string
  createdAt: string
}

export type BookmarkItem = {
  rantPostId: string
  rantReplyId: string
  /** 回應已經看不到了（作者收回、被下架）。這時 replyContent、postExcerpt 是空的。 */
  gone: boolean
  replyContent: string
  postExcerpt: string
  repliedAt: string | null
  bookmarkedAt: string
}

/** 十句預設文案。帶 rantId 會依那篇想要的回應方式排序。 */
export function getThanksPresets(rantId?: string) {
  const query = rantId ? `?rantId=${encodeURIComponent(rantId)}` : ''
  return request<ThanksPreset[]>(`/api/thanks/presets${query}`)
}

export function thankReply(rantId: string, replyId: string, presetId: string) {
  return request<{ thanked: boolean }>(apiPath`/api/rants/${rantId}/replies/${replyId}/thanks`, {
    method: 'POST',
    body: JSON.stringify({ presetId }),
  })
}

export function bookmarkReply(rantId: string, replyId: string) {
  return request<{ bookmarked: boolean }>(apiPath`/api/rants/${rantId}/replies/${replyId}/bookmark`, { method: 'POST' })
}

export function unbookmarkReply(rantId: string, replyId: string) {
  return request<{ bookmarked: boolean }>(apiPath`/api/rants/${rantId}/replies/${replyId}/bookmark`, { method: 'DELETE' })
}

export function dismissCaughtCard(rantId: string) {
  return request<{ dismissed: boolean }>(apiPath`/api/rants/${rantId}/caught-card/dismiss`, { method: 'POST' })
}

export function getThanksReceived() {
  return request<ThanksReceivedItem[]>('/api/me/thanks-received')
}

export function getCaughtCount() {
  return request<{ count: number }>('/api/me/caught-count')
}

export function getBookmarks() {
  return request<BookmarkItem[]>('/api/me/bookmarks')
}
