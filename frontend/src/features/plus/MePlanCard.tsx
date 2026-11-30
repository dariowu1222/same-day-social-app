import { useEffect, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { ChevronRight, X } from 'lucide-react'
import PlusMark from './PlusMark'
import { getPlans, getPlusStatus, type Plan, type PlusStatus } from './api'
import { COPY, twDate } from './format'
import './plus.css'

const TRIAL_REMINDER_MS = 2 * 86400000

function seen(key: string) {
  try { return localStorage.getItem(key) === '1' } catch { return false }
}
function markSeen(key: string) {
  try { localStorage.setItem(key, '1') } catch { /* 記不住就下次再出現一次 */ }
}

/**
 * 我的頁方案卡（UI 規格 S7），上方可能多一條試用到期提示（S10）或一張到期卡（S9）。
 * 只有本人看得到；個人資料卡、配對卡、樹洞都不顯示任何會員標示。
 */
export default function MePlanCard({ userId }: { userId: string }) {
  const navigate = useNavigate()
  const [status, setStatus] = useState<PlusStatus | null>(null)
  const [plans, setPlans] = useState<Plan[]>([])
  const [, force] = useState(0)
  // 「現在」在第一次畫的時候取一次就好：render 裡直接叫 Date.now() 每次結果都不一樣
  const [now] = useState(() => Date.now())

  useEffect(() => {
    Promise.all([getPlusStatus(), getPlans()])
      .then(([s, p]) => { setStatus(s.data); setPlans(p.data) })
      .catch(() => setStatus(null)) // 讀不到就不顯示這張卡，不擋我的頁
  }, [])

  if (!status) return null

  const plan = plans.find((p) => p.id === status.planId)
  // S10：試用剩 2 天內、還會續訂。關掉後同一次試用不再出現
  const reminderKey = `same-day-plus-trial-reminder-${userId}-${status.trialEndsAt ?? ''}`
  const showReminder = status.status === 'trial' && status.autoRenew && !!status.trialEndsAt && !!plan
    && new Date(status.trialEndsAt).getTime() - now <= TRIAL_REMINDER_MS
    && !seen(reminderKey)
  // S9：到期後第一次打開，只出現一次
  const expiredKey = `same-day-plus-expired-seen-${userId}`
  const showExpired = status.status === 'expired' && !seen(expiredKey)

  let title = COPY.title
  let desc = '把這段日子，慢慢看清楚'
  let to = '/plus'
  let variant: 'overlap' | 'apart' = 'apart'
  let warning = false
  switch (status.status) {
    case 'trial':
      desc = status.autoRenew ? `試用中・${twDate(status.chargeStartsAt)}起收費` : `試用到${twDate(status.trialEndsAt)}`
      to = '/settings/plan'; variant = 'overlap'
      break
    case 'active':
      desc = status.autoRenew && status.currentPeriodEnd ? `${COPY.title}・下次續訂 ${twDate(status.currentPeriodEnd)}` : COPY.title
      title = COPY.title; to = '/settings/plan'; variant = 'overlap'
      break
    case 'canceled':
      desc = `${COPY.title} 到${twDate(status.currentPeriodEnd)}・之後回到免費版`
      to = '/settings/plan'; variant = 'overlap'
      break
    case 'grace':
      desc = COPY.grace(twDate(status.graceEndsAt))
      to = '/settings/plan'; variant = 'overlap'; warning = true
      break
  }

  return (
    <div className="me-plan-wrap">
      {showExpired && (
        <div className="plus-notice">
          <p className="plus-notice-title">{COPY.expiredTitle}</p>
          <p className="plus-notice-text">{COPY.expiredDesc}</p>
          <div className="plus-notice-actions">
            <button type="button" className="keycap-btn" onClick={() => { markSeen(expiredKey); navigate('/review') }}>{COPY.expiredPrimary}</button>
            <button type="button" className="plus-text-btn" onClick={() => { markSeen(expiredKey); force((n) => n + 1) }}>{COPY.expiredSecondary}</button>
          </div>
        </div>
      )}

      {showReminder && plan && (
        <div className="plus-notice" role="status">
          <p className="plus-notice-text">{COPY.trialEnding(twDate(status.chargeStartsAt), plan.period, plan.price)}</p>
          <div className="plus-notice-actions">
            <button type="button" className="plus-text-btn" onClick={() => navigate('/settings/plan')}>{COPY.manage}</button>
            <button type="button" className="plus-text-btn" aria-label="關閉提示" onClick={() => { markSeen(reminderKey); force((n) => n + 1) }}>
              <X size={16} />
            </button>
          </div>
        </div>
      )}

      <button type="button" className={`me-plan-card${warning ? ' is-warning' : ''}`} onClick={() => navigate(to)}>
        <PlusMark variant={variant} size={30} />
        <span className="me-plan-card-text">
          <span className="me-plan-card-title">{title}</span>
          <span className="me-plan-card-desc">{desc}</span>
        </span>
        <ChevronRight size={18} aria-hidden="true" />
      </button>
    </div>
  )
}
