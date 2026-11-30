import { request } from '../../shared/api/httpClient'

/** 外觀商店（UI 規格 4.5）。只在付費分支用得到。 */

export type StoreType = 'theme' | 'firefly' | 'chat_bg' | 'avatar_style'

export type StoreItem = {
  id: string
  type: StoreType
  name: string
  /** 要買的商品代號。分身付費款整批共用一個；免費款是 null */
  productId: string | null
  /** null＝免費（含已經轉免費的分身批） */
  price: number | null
  owned: boolean
  equipped: boolean
  preview: string
  /** 現在買得到嗎（分身批轉免費前 14 天停售） */
  onSale: boolean
  /** 分身批哪天轉免費（ISO）；已經轉免費或不適用是 null */
  freeFrom: string | null
  /** 分身批停售日（轉免費前 14 天，ISO）；不適用是 null */
  saleEndsAt: string | null
  /** 跟著哪一批上架（那批還沒轉免費才有）：前端拿來標「新」 */
  batch: string | null
}

export const getStoreItems = (type?: StoreType) =>
  request<StoreItem[]>(`/api/store/items${type ? `?type=${type}` : ''}`)

/** 回傳購買後的全部項目 */
export function purchaseStoreItem(productId: string, purchaseToken: string) {
  return request<StoreItem[]>('/api/store/purchase', {
    method: 'POST',
    body: JSON.stringify({ itemId: productId, purchaseToken }),
  })
}

/** 回傳這個類別套用後的項目 */
export function equipStoreItem(type: StoreType, itemId: string) {
  return request<StoreItem[]>('/api/store/equip', { method: 'PUT', body: JSON.stringify({ type, itemId }) })
}
