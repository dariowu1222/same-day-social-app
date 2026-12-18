import { apiPath, request } from '../../shared/api/httpClient'
import type { ChatRoom, ChatMessage, ChatMemberSetting, ChatRoomOverview } from './types'

export async function getChatRooms(userId: string) {
  return request<ChatRoom[]>(apiPath`/api/chats/user/${userId}`)
}

// 聊天列表走這支，一個請求拿完房間、對方資料與最後一則訊息
export async function getChatOverview(userId: string) {
  return request<ChatRoomOverview[]>(apiPath`/api/chats/user/${userId}/overview`)
}

/** 每間有未讀的房間與其未讀數。沒有未讀的房間不會出現在結果裡。 */
export async function getChatUnread(userId: string) {
  return request<Record<string, number>>(`/api/chats/user/${userId}/unread`)
}

/** 把一間房標成已讀。後端冪等，水位只前進不後退。 */
export async function markChatRead(chatRoomId: string) {
  return request<boolean>(apiPath`/api/chats/${chatRoomId}/read`, { method: 'POST' })
}

// 後端一頁給幾則（ChatService.DefaultMessageLimit）。拿到滿滿一頁＝前面可能還有。
export const CHAT_PAGE_SIZE = 50

// before：只要這個時間點之前的訊息，給「往上滑載入更早的」用。
// 傳上一頁最舊那一則的 createdAt，原樣送回去就好。
export async function getMessages(chatRoomId: string, before?: string) {
  const query = before ? `?${new URLSearchParams({ before }).toString()}` : ''
  return request<ChatMessage[]>(apiPath`/api/chats/${chatRoomId}/messages` + query)
}

// 只有「引用哪一則」。引用的是誰、說了什麼由伺服器查原訊息決定，
// 而且必須是同一間房的訊息（見 ChatService.ResolveQuote）。
export type QuoteInfo = { quotedMessageId: string }

// 被引用的那一則已經收回時，引用那一欄的字。伺服器存的就是這一句
// （ChatService.RecalledQuoteText），兩邊要一起改。
export const RECALLED_QUOTE = '（訊息已收回）'

export async function sendMessage(chatRoomId: string, content: string, quote?: QuoteInfo) {
  return request<ChatMessage>(apiPath`/api/chats/${chatRoomId}/messages`, { method: 'POST', body: JSON.stringify({ content, ...quote }) })
}

export async function recallMessage(chatRoomId: string, messageId: string) {
  return request<ChatMessage>(apiPath`/api/chats/${chatRoomId}/messages/${messageId}/recall`, { method: 'POST' })
}

export async function getMemberSettings(userId: string) {
  return request<ChatMemberSetting[]>(apiPath`/api/chats/user/${userId}/settings`)
}

export async function updateChatSetting(chatRoomId: string, patch: { noteName?: string | null; pinned?: boolean; muted?: boolean }) {
  return request<ChatMemberSetting>(apiPath`/api/chats/${chatRoomId}/settings`, { method: 'PUT', body: JSON.stringify(patch) })
}

export async function leaveChatRoom(chatRoomId: string) {
  return request<boolean>(apiPath`/api/chats/${chatRoomId}/leave`, { method: 'POST' })
}

export async function blockChatUser(chatRoomId: string) {
  return request<boolean>(apiPath`/api/chats/${chatRoomId}/block`, { method: 'POST' })
}

export async function reportChatUser(chatRoomId: string, reason?: string) {
  return request<boolean>(apiPath`/api/chats/${chatRoomId}/report`, { method: 'POST', body: JSON.stringify({ reason }) })
}
