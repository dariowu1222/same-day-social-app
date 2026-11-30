import { useEffect, useMemo, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { ChevronLeft, X } from 'lucide-react'
import { useAuth } from '../auth/AuthContext'
import { useTheme } from '../../shared/theme/ThemeContext'
import { avatarLetter, avatarTone } from '../rant/rantAvatar'
import { getPlusStatus } from '../plus/api'
import { fakeToken, type FakeOutcome } from '../plus/fakeBilling'
import AvatarPattern from './AvatarPattern'
import { equipStoreItem, getStoreItems, purchaseStoreItem, type StoreItem, type StoreType } from './api'
import { applyPalette, PALETTES, paletteOf, paletteStyle } from './palettes'
import './appearance.css'
import '../plus/paid-topbar.css'

const TABS: { type: StoreType; label: string }[] = [
  { type: 'theme', label: '主題配色' },
  { type: 'firefly', label: '螢火蟲款式' },
  { type: 'chat_bg', label: '聊天背景' },
  { type: 'avatar_style', label: '樹洞分身' },
]

const COPY = {
  avatarNote: '樹洞分身造型只是外觀，樹洞上照樣顯示你的暱稱',
  batchFreeLater: (date: string) => `這批造型 ${date}起會開放給所有人，現在買可以先用`,
  batchStopped: (date: string) => `${date}起免費開放`,
  added: '已加入你的外觀',
  applied: '已套用',
  loadFailed: '外觀暫時讀不到，等一下再試試',
  testBanner: '測試版：不會真的扣款',
  processing: '正在處理付款',
  failTitle: '這次沒有買成',
  failNoCharge: '沒有扣款',
  timeout: '等太久沒有回應，這次沒有扣款',
  sampleReply: '今天也辛苦了，慢慢來就好',
}

const TIMEOUT_MS = 15000

/** 固定的日期一律寫出年份（UI 規格 0.4，例如 2027年3月1日），台灣時間 */
function fullDate(iso: string | null | undefined): string {
  if (!iso) return ''
  const parts = new Intl.DateTimeFormat('zh-TW', { timeZone: 'Asia/Taipei', year: 'numeric', month: 'numeric', day: 'numeric' })
    .formatToParts(new Date(iso))
  const get = (type: string) => parts.find((p) => p.type === type)?.value ?? ''
  return `${get('year')}年${get('month')}月${get('day')}日`
}

type Preview =
  | { kind: 'item'; item: StoreItem }
  | { kind: 'batch'; items: StoreItem[] }

type Pay =
  | { kind: 'closed' }
  | { kind: 'confirm' }
  | { kind: 'processing' }
  | { kind: 'failed'; reason: string }

/**
 * 外觀頁（UI 規格 S17、S18）。
 * 免費的永遠排在最前面；分身付費款整批一張卡，價格下方固定寫轉免費的具體日期。
 * 購買走簡化版的購買確認：一次付清，沒有續訂和試用。成功不放大型過場，只有 toast。
 */
export default function AppearancePage() {
  const navigate = useNavigate()
  const [params] = useSearchParams()
  const ownedOnly = params.get('owned') === '1'
  const { user } = useAuth()
  const { mode } = useTheme()
  const [tab, setTab] = useState<StoreType>('theme')
  const [items, setItems] = useState<StoreItem[] | null>(null)
  const [failed, setFailed] = useState(false)
  const [isTest, setIsTest] = useState(false)
  const [preview, setPreview] = useState<Preview | null>(null)
  const [pay, setPay] = useState<Pay>({ kind: 'closed' })
  const [busy, setBusy] = useState(false)
  const [toast, setToast] = useState('')
  const timer = useRef<number | undefined>(undefined)

  useEffect(() => {
    getStoreItems()
      .then((res) => setItems(res.data))
      .catch(() => setFailed(true))
    getPlusStatus().then((res) => setIsTest(res.data.isTest)).catch(() => {})
    const t = timer
    return () => window.clearTimeout(t.current)
  }, [])

  function flash(text: string) {
    setToast(text)
    window.setTimeout(() => setToast(''), 2200)
  }

  /** 後端回的是某個類別或全部；用回來的覆蓋舊的 */
  function merge(next: StoreItem[]) {
    setItems((prev) => {
      if (!prev) return next
      const byId = new Map(next.map((x) => [x.id, x]))
      return prev.map((x) => byId.get(x.id) ?? x)
    })
  }

  const nickname = user?.nickname ?? '你'
  const tone = avatarTone(nickname)
  const letter = avatarLetter(nickname)

  const shown = useMemo(() => {
    const list = (items ?? []).filter((x) => x.type === tab && (!ownedOnly || x.owned))
    // 分身造型的付費款整批賣，收成一張卡；其他類別每款一張
    const isBatch = (x: StoreItem) => x.type === 'avatar_style' && x.price !== null && !x.owned && !!x.productId
    const free = list.filter((x) => !isBatch(x))
    const batches = new Map<string, StoreItem[]>()
    for (const x of list) {
      if (isBatch(x) && x.productId) {
        batches.set(x.productId, [...(batches.get(x.productId) ?? []), x])
      }
    }
    return { free, batches: [...batches.values()] }
  }, [items, tab, ownedOnly])

  async function equip(item: StoreItem) {
    setBusy(true)
    try {
      const res = await equipStoreItem(item.type, item.id)
      merge(res.data)
      if (item.type === 'theme') applyPalette(paletteOf(item.id))
      flash(COPY.applied)
      setPreview(null)
    } catch (e) {
      flash(e instanceof Error ? e.message : '沒有成功')
    } finally {
      setBusy(false)
    }
  }

  const buying = preview ? (preview.kind === 'batch' ? preview.items : [preview.item]) : []
  const product = buying[0]

  async function buy(outcome: FakeOutcome) {
    if (!product?.productId) return
    setPay({ kind: 'processing' })
    const timedOut = new Promise<'timeout'>((resolve) => {
      timer.current = window.setTimeout(() => resolve('timeout'), TIMEOUT_MS)
    })
    try {
      const result = await Promise.race([purchaseStoreItem(product.productId, fakeToken(outcome)), timedOut])
      window.clearTimeout(timer.current)
      if (result === 'timeout') {
        setPay({ kind: 'failed', reason: COPY.timeout })
        return
      }
      setItems(result.data)
      setPay({ kind: 'closed' })
      // 整批買下：預覽換成第一款，按鈕變「套用」
      const bought = result.data.find((x) => x.id === product.id)
      if (bought) setPreview({ kind: 'item', item: bought })
      flash(COPY.added)
    } catch (e) {
      window.clearTimeout(timer.current)
      setPay({ kind: 'failed', reason: e instanceof Error ? e.message : '付款被拒' })
    }
  }

  function badge(item: StoreItem) {
    if (item.equipped) return <span className="ap-badge is-on">使用中</span>
    if (item.price === null && !item.productId) {
      return item.batch ? <span className="ap-badge is-new">新・免費</span> : <span className="ap-badge">免費</span>
    }
    if (item.owned) return <span className="ap-badge">已擁有</span>
    return <span className="ap-badge is-price">NT${item.price}</span>
  }

  function swatch(item: StoreItem, size: 'card' | 'big' = 'card') {
    if (item.type === 'theme') {
      const palette = PALETTES[paletteOf(item.id) ?? 'default']
      return (
        <span className={`ap-theme ap-theme-${size}`}>
          {(['day', 'night'] as const).map((m) => (
            <span key={m} className="ap-theme-half" style={paletteStyle(palette[m])}>
              <span className="ap-theme-card" />
              <span className="ap-theme-btn" />
            </span>
          ))}
        </span>
      )
    }
    if (item.type === 'avatar_style') {
      return (
        <span className={`ap-avatar tone-${tone} ${size === 'big' ? 'is-big' : ''}`}>
          <AvatarPattern styleId={item.id} />
          {letter}
        </span>
      )
    }
    // 螢火蟲款式、聊天背景：款式還沒定（等 UI），先用名稱
    return <span className="ap-plain">{item.name}</span>
  }

  return (
    <div className="page ap-page">
      <div className="detail-topbar">
        <button className="detail-back-btn" type="button" onClick={() => navigate(-1)} aria-label="返回">
          <ChevronLeft size={22} />
        </button>
        <span className="detail-topbar-title">{ownedOnly ? '已購買的外觀與造型' : '外觀'}</span>
      </div>

      <div className="ap-tabs" role="tablist">
        {TABS.map((t) => (
          <button key={t.type} type="button" role="tab" aria-selected={tab === t.type}
            className={tab === t.type ? 'is-on' : ''} onClick={() => setTab(t.type)}>
            {t.label}
          </button>
        ))}
      </div>

      {/* 分身頁頂部固定一行，不能收起（樹洞顯示的是真暱稱，不能讓人以為買了就匿名） */}
      {tab === 'avatar_style' && <p className="ap-note">{COPY.avatarNote}</p>}

      {failed && <p className="ap-note">{COPY.loadFailed}</p>}

      {items && (
        <div className="ap-grid">
          {shown.free.map((item) => (
            <button key={item.id} type="button" className="ap-card" onClick={() => setPreview({ kind: 'item', item })}>
              {badge(item)}
              {swatch(item)}
              <span className="ap-card-name">{item.name}</span>
            </button>
          ))}

          {shown.batches.map((batch) => {
            const first = batch[0]
            return (
              <button key={first.productId} type="button" className="ap-card ap-batch" onClick={() => setPreview({ kind: 'batch', items: batch })}>
                {/* 付費批也標「新」，跟同批的新免費款對稱（UI 驗收） */}
                {first.onSale ? <span className="ap-badge is-price">新・NT${first.price}</span> : <span className="ap-badge">停售</span>}
                <span className="ap-batch-row">{batch.map((x) => <span key={x.id}>{swatch(x)}</span>)}</span>
                <span className="ap-card-name">{batch.map((x) => x.name).join('・')}</span>
                {first.freeFrom && (
                  <span className="ap-batch-free">
                    {first.onSale ? COPY.batchFreeLater(fullDate(first.freeFrom)) : COPY.batchStopped(fullDate(first.freeFrom))}
                  </span>
                )}
              </button>
            )
          })}

          {!shown.free.length && !shown.batches.length && <p className="ap-note">這裡還沒有東西</p>}
        </div>
      )}

      {/* 全螢幕預覽 */}
      {preview && createPortal(
        <div className="ap-preview" role="dialog" aria-label="預覽">
          <div className="ap-preview-top">
            <button type="button" className="detail-back-btn" onClick={() => setPreview(null)} aria-label="關閉"><X size={22} /></button>
            <span className="detail-topbar-title">{buying.map((x) => x.name).join('・')}</span>
          </div>

          <div className="ap-preview-body"
            style={product?.type === 'theme' ? paletteStyle(PALETTES[paletteOf(product.id) ?? 'default'][mode]) : undefined}>
            {product?.type === 'theme' && <FakeRantList />}

            {product?.type === 'avatar_style' && (
              <>
                <p className="ap-note">{COPY.avatarNote}</p>
                {buying.map((x) => (
                  <div key={x.id} className="ap-fake-reply">
                    <span className={`ap-avatar tone-${tone}`}><AvatarPattern styleId={x.id} />{letter}</span>
                    <div>
                      <p className="ap-fake-name">{nickname}<span className="ap-fake-style">{x.name}</span></p>
                      <p className="ap-fake-text">{COPY.sampleReply}</p>
                    </div>
                  </div>
                ))}
                {preview.kind === 'item' && <div className="ap-big">{swatch(preview.item, 'big')}</div>}
              </>
            )}

            {product && product.type !== 'theme' && product.type !== 'avatar_style' && (
              <div className="ap-big">{swatch(product, 'big')}</div>
            )}
          </div>

          <div className="ap-preview-actions">
            {product?.freeFrom && product.price !== null && !product.owned && (
              <p className="ap-batch-free">
                {product.onSale ? COPY.batchFreeLater(fullDate(product.freeFrom)) : COPY.batchStopped(fullDate(product.freeFrom))}
              </p>
            )}
            {product && (product.owned
              ? (
                <button type="button" className="keycap-btn" disabled={busy || product.equipped} onClick={() => void equip(product)}>
                  {product.equipped ? '使用中' : '套用'}
                </button>
              )
              : product.onSale || !product.freeFrom
                ? (
                  <button type="button" className="keycap-btn" onClick={() => setPay({ kind: 'confirm' })}>
                    購買 NT${product.price}
                  </button>
                )
                : null)}
          </div>
        </div>,
        document.body,
      )}

      {/* 簡化版購買確認：一次付清，沒有續訂和試用 */}
      {pay.kind !== 'closed' && product && createPortal(
        <div className="report-mask ap-pay-mask" onClick={pay.kind === 'processing' ? undefined : () => setPay({ kind: 'closed' })}>
          <div className="report-sheet" onClick={(e) => e.stopPropagation()} role="dialog" aria-label="購買確認">
            {pay.kind === 'confirm' && (
              <>
                <div className="report-head">
                  <span className="report-title">購買確認</span>
                  <button type="button" className="report-close" onClick={() => setPay({ kind: 'closed' })} aria-label="關閉"><X size={18} /></button>
                </div>
                <div className="report-body">
                  <dl className="ap-rows">
                    <div className="ap-row"><dt>項目</dt><dd>{product.type === 'avatar_style' ? `樹洞分身造型（${buying.length} 款一組）` : product.name}</dd></div>
                    <div className="ap-row"><dt>金額</dt><dd>NT${product.price}</dd></div>
                    <div className="ap-row"><dt>付款</dt><dd>一次付清，不會續訂</dd></div>
                  </dl>
                  {product.type === 'avatar_style' && <p className="ap-note">{COPY.avatarNote}</p>}
                  {product.freeFrom && <p className="ap-note">{COPY.batchFreeLater(fullDate(product.freeFrom))}</p>}
                  {isTest && (
                    <div className="ap-test">
                      <p>{COPY.testBanner}</p>
                      <button type="button" className="keycap-btn" onClick={() => void buy('success')}>模擬付款成功</button>
                      <button type="button" className="report-cancel" onClick={() => void buy('fail')}>模擬付款失敗</button>
                      <button type="button" className="report-cancel" onClick={() => void buy('cancel')}>模擬取消付款</button>
                    </div>
                  )}
                </div>
                <div className="report-actions">
                  <button type="button" className="report-cancel" onClick={() => setPay({ kind: 'closed' })}>取消</button>
                </div>
              </>
            )}
            {pay.kind === 'processing' && <div className="report-body ap-processing" aria-live="polite">{COPY.processing}</div>}
            {pay.kind === 'failed' && (
              <>
                <div className="report-body" role="alert">
                  <p className="ap-fail-title">{COPY.failTitle}</p>
                  <p>{pay.reason}</p>
                  <p className="ap-note">{COPY.failNoCharge}</p>
                </div>
                <div className="report-actions">
                  <button type="button" className="report-cancel" onClick={() => setPay({ kind: 'closed' })}>先不用</button>
                  <button type="button" className="report-submit" onClick={() => setPay({ kind: 'confirm' })}>再試一次</button>
                </div>
              </>
            )}
          </div>
        </div>,
        document.body,
      )}

      {toast && <div className="center-toast">{toast}</div>}
    </div>
  )
}

/** 主題預覽用的假樹洞列表：只用 --theme-* 變數，套哪組色票就長什麼樣 */
function FakeRantList() {
  return (
    <div className="ap-fake">
      <p className="ap-fake-title">樹洞</p>
      {['今天開會被打斷三次，有點想放空', '下班路上看到很漂亮的晚霞', '睡不著，想找人說說話'].map((text) => (
        <div key={text} className="ap-fake-card">
          <span className="ap-fake-tag">心情</span>
          <p>{text}</p>
        </div>
      ))}
      <span className="ap-fake-btn">寫一則</span>
    </div>
  )
}
