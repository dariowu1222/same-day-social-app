import { useEffect, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { ChevronRight, ExternalLink, RotateCcw, Sparkles } from 'lucide-react'
import ConfirmDialog from '../../shared/ui/ConfirmDialog'
import { getPlans, getPlusStatus, mockPlus, restorePlus, type MockAction, type Plan, type PlusStatus } from './api'
import { remembered } from './fakeBilling'
import { COPY, priceTag, twDate } from './format'
import './plus.css'
import './paid-topbar.css'

const STATUS_TEXT: Record<PlusStatus['status'], string> = {
  none: '免費版',
  trial: '試用中',
  active: '訂閱中',
  canceled: '已取消續訂',
  grace: '付款沒有成功',
  expired: '已結束',
}

/**
 * 方案與訂閱管理（UI 規格 S8、S9、S11、S12）。
 * 取消路徑不藏、不放第三層以下、不用淡灰小字；不放挽留話術。
 * 測試區（模擬取消、續訂失敗、到期）只在測試版出現。
 */
export default function PlanManagePage() {
  const navigate = useNavigate()
  const [status, setStatus] = useState<PlusStatus | null>(null)
  const [plans, setPlans] = useState<Plan[]>([])
  const [failed, setFailed] = useState(false)
  const [confirmCancel, setConfirmCancel] = useState(false)
  const [restoring, setRestoring] = useState(false)
  const [toast, setToast] = useState('')

  useEffect(() => {
    Promise.all([getPlusStatus(), getPlans()])
      .then(([s, p]) => { setStatus(s.data); setPlans(p.data) })
      .catch(() => setFailed(true))
  }, [])

  function flash(text: string) {
    setToast(text)
    window.setTimeout(() => setToast(''), 2200)
  }

  async function mock(action: MockAction) {
    try {
      setStatus((await mockPlus(action)).data)
    } catch (e) {
      flash(e instanceof Error ? e.message : '沒有成功')
    }
  }

  async function restore() {
    setRestoring(true)
    try {
      const res = await restorePlus(remembered())
      setStatus(res.data.status)
      flash(res.data.found ? COPY.restored : COPY.restoreNone)
    } catch {
      flash(COPY.restoreFailed)
    } finally {
      setRestoring(false)
    }
  }

  const plan = plans.find((p) => p.id === status?.planId)
  const subscribed = status && ['trial', 'active', 'canceled', 'grace'].includes(status.status)

  return (
    <div className="page plus-page">
      {/* 頂列跟設定頁同一款（PM 定案） */}
      <header className="me-header is-sub">
        <button className="me-back" type="button" onClick={() => navigate(-1)} aria-label="返回">‹</button>
        <h1>方案與訂閱</h1>
      </header>

      {failed && <p className="plus-note" style={{ padding: 24 }}>{COPY.loadFailed}</p>}

      {status && (
        <div className="plan-manage">
          {/* S11：寬限期頂部提示卡 */}
          {status.status === 'grace' && (
            <div className="plus-notice" style={{ background: 'rgba(201, 80, 47, 0.12)' }}>
              <p className="plus-notice-text">{COPY.grace(twDate(status.graceEndsAt))}</p>
              <div className="plus-notice-actions">
                {status.isTest
                  ? <button type="button" className="keycap-btn" onClick={() => void mock('renew')}>{COPY.graceUpdateTest}</button>
                  : <button type="button" className="keycap-btn">{COPY.graceUpdate}</button>}
              </div>
            </div>
          )}

          <div className="set-card plan-manage-current">
            <p className="plan-manage-name">{subscribed ? COPY.title : '免費版'}</p>
            {subscribed && plan && <p className="plan-manage-meta">{priceTag(plan.price, plan.period)}・{STATUS_TEXT[status.status]}</p>}
            {status.status === 'trial' && status.trialEndsAt && (
              <p className="plan-manage-meta">試用到{twDate(status.trialEndsAt)}{status.autoRenew ? `，${twDate(status.chargeStartsAt)}起收費` : ''}</p>
            )}
            {status.status === 'active' && status.currentPeriodEnd && (
              <p className="plan-manage-meta">{status.autoRenew ? `下次續訂${twDate(status.currentPeriodEnd)}` : `到${twDate(status.currentPeriodEnd)}`}</p>
            )}
            {status.status === 'canceled' && (
              <p className="plan-manage-meta">{COPY.title} 到{twDate(status.currentPeriodEnd)}・之後回到免費版</p>
            )}
            {status.priceLocked && <p className="plan-manage-meta">{COPY.managePriceLock}</p>}
            {!subscribed && (
              <button type="button" className="keycap-btn plus-cta" onClick={() => navigate('/plus')}>看方案</button>
            )}
          </div>

          <div className="set-card plan-manage-list">
            {subscribed && (
              <button type="button" className="set-row" onClick={() => flash(status.isTest ? COPY.manageTestNote : COPY.manageCancel)}>
                {/* 會離開 App 到 Google Play，用外連圖示先講清楚 */}
                <span className="set-row-seat" style={{ background: '#eef0f6' }}><ExternalLink size={17} strokeWidth={1.9} style={{ color: '#5a70a8' }} /></span>
                <span className="set-row-text"><span className="set-row-title">{COPY.manageCancel}</span></span>
                <ChevronRight size={15} className="set-row-chevron" aria-hidden="true" />
              </button>
            )}
            <button type="button" className="set-row" disabled={restoring} onClick={() => void restore()}>
              <span className="set-row-seat" style={{ background: '#e9f2ec' }}><RotateCcw size={17} strokeWidth={1.9} style={{ color: '#4a8a62' }} /></span>
              <span className="set-row-text"><span className="set-row-title">{restoring ? COPY.restoring : COPY.restore}</span></span>
              <ChevronRight size={15} className="set-row-chevron" aria-hidden="true" />
            </button>
            <button type="button" className="set-row" onClick={() => navigate('/appearance?owned=1')}>
              <span className="set-row-seat" style={{ background: '#fdf0e4' }}><Sparkles size={17} strokeWidth={1.9} style={{ color: '#c88a3c' }} /></span>
              <span className="set-row-text"><span className="set-row-title">{COPY.ownedAppearance}</span></span>
              <ChevronRight size={15} className="set-row-chevron" aria-hidden="true" />
            </button>
          </div>

          {status.isTest && (
            <div className="plan-manage-test">
              <p>{COPY.testBanner}</p>
              <div className="plan-manage-test-buttons">
                <button type="button" disabled={!subscribed || !status.autoRenew} onClick={() => setConfirmCancel(true)}>模擬取消</button>
                <button type="button" disabled={!subscribed || !status.autoRenew || status.status === 'grace'} onClick={() => void mock('renew-fail')}>模擬續訂失敗</button>
                <button type="button" disabled={!subscribed || !status.autoRenew} onClick={() => void mock('renew')}>模擬扣款成功</button>
                <button type="button" disabled={!subscribed} onClick={() => void mock('expire')}>模擬到期</button>
              </div>
            </div>
          )}
        </div>
      )}

      {/* S9：測試版的「模擬取消」先問一次 */}
      {confirmCancel && status && (
        <ConfirmDialog
          title={COPY.cancelTitle}
          description={COPY.cancelDesc(twDate(status.currentPeriodEnd))}
          confirmLabel={COPY.cancelConfirm}
          danger
          onConfirm={async () => setStatus((await mockPlus('cancel')).data)}
          onClose={() => setConfirmCancel(false)}
        />
      )}

      {toast && <div className="center-toast">{toast}</div>}
    </div>
  )
}
