import { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useNavigate } from 'react-router-dom'
import { ChevronRight, X } from 'lucide-react'
import PlusMark from './PlusMark'
import { getPlans, getPlusStatus, purchasePlus, restorePlus, type Plan, type PlusStatus } from './api'
import { fakeToken, remembered, rememberPurchase, type FakeOutcome } from './fakeBilling'
import { COPY, daysFromNow, priceTag, twDate } from './format'
import './plus.css'
import './paid-topbar.css'

type Step =
  | { kind: 'closed' }
  | { kind: 'confirm' }
  | { kind: 'processing' }
  | { kind: 'failed'; reason: string }

const TIMEOUT_MS = 15000

/**
 * 方案頁（UI 規格 S1），連同購買確認（S3）、處理中（S4）、成功過場（S5）、失敗（S6）、恢復購買（S12）。
 *
 * 政策要求：價格、週期、自動續訂、試用後價格與開始收費日、怎麼取消、略過按鈕，
 * 不捲動、不點開任何東西就看得到——條款區不折疊，「先不用」常駐在右上角。
 * 沒有倒數、沒有「限時」「最後機會」、沒有挽留話術。
 */
export default function PlusPlanPage() {
  const navigate = useNavigate()
  const [plans, setPlans] = useState<Plan[] | null>(null)
  const [status, setStatus] = useState<PlusStatus | null>(null)
  const [failed, setFailed] = useState(false)
  // 預設選月繳（PM 2026-11-29 定案）：承諾較小。預設貴的、又把選項藏在下面，接近暗黑模式
  const [selected, setSelected] = useState<string>('plus_monthly')
  const [step, setStep] = useState<Step>({ kind: 'closed' })
  const [success, setSuccess] = useState<PlusStatus | null>(null)
  const [restoring, setRestoring] = useState(false)
  const [toast, setToast] = useState('')
  const timeout = useRef<number | undefined>(undefined)

  // 讀方案與狀態。state 只在 promise 回來之後才改，不在 effect 裡同步改
  function fetchAll() {
    return Promise.all([getPlans(), getPlusStatus()])
      .then(([p, s]) => { setPlans(p.data); setStatus(s.data); setFailed(false) })
      .catch(() => setFailed(true))
  }

  function reload() {
    setFailed(false)
    void fetchAll()
  }

  useEffect(() => {
    void fetchAll()
    const timer = timeout
    return () => window.clearTimeout(timer.current)
  }, [])

  function flash(text: string) {
    setToast(text)
    window.setTimeout(() => setToast(''), 2200)
  }

  const plan = plans?.find((p) => p.id === selected)
  const trial = !!status?.trialEligible
  const chargeDate = plan ? twDate(daysFromNow(plan.trialDays)) : ''

  async function pay(outcome: FakeOutcome) {
    if (!plan) return
    setStep({ kind: 'processing' })
    const token = fakeToken(outcome)
    // 超過 15 秒沒回應當作失敗（規格 S4）
    const timedOut = new Promise<'timeout'>((resolve) => {
      timeout.current = window.setTimeout(() => resolve('timeout'), TIMEOUT_MS)
    })
    try {
      const result = await Promise.race([purchasePlus(plan.id, token), timedOut])
      window.clearTimeout(timeout.current)
      if (result === 'timeout') {
        setStep({ kind: 'failed', reason: COPY.failTimeout })
        return
      }
      rememberPurchase(plan.id, token)
      setStatus(result.data)
      setStep({ kind: 'closed' })
      setSuccess(result.data)
    } catch (e) {
      window.clearTimeout(timeout.current)
      setStep({ kind: 'failed', reason: e instanceof Error ? e.message : '付款被拒' })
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

  const isPlus = status && ['trial', 'active', 'canceled', 'grace'].includes(status.status)

  return (
    <div className="page plus-page">
      <div className="plus-topbar">
        {/* 跟設定頁同一款圓形返回鍵（PM 定案）；方案頁沒有標題 */}
        <button className="me-back" type="button" onClick={() => navigate(-1)} aria-label="返回">‹</button>
        <button className="plus-skip" type="button" onClick={() => navigate(-1)}>{COPY.skip}</button>
      </div>

      {/* 主視覺縮成一行，把首屏讓給方案卡（PM 定案、規格 S1） */}
      <div className="plus-hero">
        <p className="plus-hero-title"><PlusMark size={32} />{COPY.title}</p>
        <p className="plus-hero-tagline">{COPY.tagline}</p>
      </div>


      {failed && (
        <section className="plus-section">
          <p className="plus-note">{COPY.loadFailed}</p>
          <button type="button" className="keycap-btn" onClick={reload}>重新整理</button>
        </section>
      )}

      {!failed && !plans && (
        <section className="plus-section" aria-busy="true">
          <div className="plus-plans">
            <div className="plus-skeleton" />
            <div className="plus-skeleton" />
          </div>
        </section>
      )}

      {plans && status && isPlus && (
        <section className="plus-section">
          <div className="plus-terms">
            <p>目前是同頻 Plus{status.currentPeriodEnd ? `，到${twDate(status.currentPeriodEnd)}` : ''}</p>
          </div>
          <button type="button" className="keycap-btn" onClick={() => navigate('/settings/plan')}>{COPY.manage}</button>
        </section>
      )}

      {plans && status && !isPlus && (
        <>
          <section className="plus-section" aria-label="選擇方案">
            <div className="plus-plans" role="radiogroup">
              {[...plans].sort((a) => (a.period === 'month' ? -1 : 1)).map((p) => (
                <button
                  key={p.id}
                  type="button"
                  role="radio"
                  aria-checked={selected === p.id}
                  className={`plus-plan${selected === p.id ? ' is-selected' : ''}`}
                  onClick={() => setSelected(p.id)}
                >
                  <span className="plus-plan-price">{priceTag(p.price, p.period)}</span>
                  {p.period === 'year' && <span className="plus-plan-hint">{COPY.yearlyHint(Math.round(p.price / 12))}</span>}
                </button>
              ))}
            </div>
          </section>

          {/* 功能介紹放在方案選擇之後：月繳／年繳要在首屏、不用捲動就看得到（PM 定案） */}
          <section className="plus-section" aria-label="Plus 包含的功能">
            {/* 一張卡、多列，分隔線跟設定頁的 .set-card／.set-row 一致（UI 校對） */}
            <div className="set-card plus-feature-card">
              {COPY.features.map((feature) => (
                <div key={feature.key} className="set-row plus-feature-row">
                  <span className="set-row-text">
                    <span className="plus-feature-title">{feature.title}</span>
                    <span className="plus-feature-desc">{feature.desc}</span>
                  </span>
                </div>
              ))}
            </div>
            <p className="plus-note">{COPY.oneTimeNote}</p>
            {/* 不能收起，排在功能之後、條款之前（規格 S1） */}
            <div className="plus-free-card">{COPY.freeForever}</div>
          </section>

          {/* 條款區：不能折疊（政策要求）。順序是主視覺 → 方案 → 功能 → 免費說明卡 → 條款（規格 S1）；
              首屏靠底部固定的條款摘要滿足「不捲動就看得到」 */}
          {plan && (
            <section className="plus-section" aria-label="訂閱條款">
              <div className="plus-terms">
                <p>{trial ? COPY.termsTrial(chargeDate, plan.period, plan.price) : COPY.termsNoTrial(plan.period, plan.price)}</p>
                {trial && <p>{COPY.termsReminder}</p>}
                <p>{COPY.termsCancel}</p>
                {status.priceLockEligible && <p>{COPY.termsPriceLock}</p>}
                <p>{COPY.termsKeep}</p>
              </div>
            </section>
          )}

          <div className="plus-footer">
            {/* 政策要求不捲動就看得到價格、週期、自動續訂、開始收費日、怎麼取消。
                小螢幕上方案與條款區會被推到下面，所以按鈕旁邊固定放一行摘要（完整條款在上面） */}
            {plan && (
              <p className="plus-footer-terms">
                {trial ? COPY.termsTrial(chargeDate, plan.period, plan.price) : COPY.termsNoTrial(plan.period, plan.price)}・{COPY.footerCancel}
              </p>
            )}
            <button type="button" className="keycap-btn plus-cta" disabled={!plan} onClick={() => setStep({ kind: 'confirm' })}>
              {trial ? COPY.ctaTrial : COPY.ctaSubscribe}
            </button>
            <button type="button" className="plus-text-btn" disabled={restoring} onClick={() => void restore()}>
              {restoring ? COPY.restoring : COPY.restore}
            </button>
            {status.isTest && <p className="plus-test-banner">{COPY.testBanner}</p>}
          </div>
        </>
      )}

      {step.kind !== 'closed' && plan && status && createPortal(
        <div className="report-mask" onClick={step.kind === 'processing' ? undefined : () => setStep({ kind: 'closed' })}>
          <div className="report-sheet" onClick={(e) => e.stopPropagation()} role="dialog" aria-label={COPY.confirmTitle}>
            {step.kind === 'confirm' && (
              <>
                <div className="report-head">
                  <span className="report-title">{COPY.confirmTitle}</span>
                  <button type="button" className="report-close" onClick={() => setStep({ kind: 'closed' })} aria-label="關閉">
                    <X size={18} />
                  </button>
                </div>
                <div className="report-body">
                  <dl className="plus-sheet-rows">
                    <div className="plus-sheet-row"><dt>方案</dt><dd>同頻 Plus {plan.period === 'year' ? '年繳' : '月繳'}</dd></div>
                    <div className="plus-sheet-row"><dt>金額</dt><dd>{priceTag(plan.price, plan.period)}</dd></div>
                    {trial && <div className="plus-sheet-row"><dt>試用</dt><dd>試用到{chargeDate}</dd></div>}
                    <div className="plus-sheet-row"><dt>開始收費</dt><dd>{trial ? chargeDate : '今天'}</dd></div>
                    <div className="plus-sheet-row"><dt>續訂</dt><dd>自動續訂，可隨時在 Google Play 取消</dd></div>
                  </dl>
                  {/* 測試區：只在測試版顯示 */}
                  {status.isTest && (
                    <div className="plus-test-zone">
                      <p className="plus-test-zone-label">{COPY.testBanner}</p>
                      <button type="button" className="keycap-btn plus-cta" onClick={() => void pay('success')}>模擬付款成功</button>
                      <button type="button" className="report-cancel" onClick={() => void pay('fail')}>模擬付款失敗</button>
                      <button type="button" className="report-cancel" onClick={() => void pay('cancel')}>模擬取消付款</button>
                    </div>
                  )}
                </div>
                <div className="report-actions">
                  <button type="button" className="report-cancel" onClick={() => setStep({ kind: 'closed' })}>取消</button>
                </div>
              </>
            )}

            {step.kind === 'processing' && (
              <div className="report-body plus-processing" aria-live="polite">
                <PlusMark variant="apart" size={44} />
                <p>{COPY.processing}</p>
              </div>
            )}

            {step.kind === 'failed' && (
              <>
                <div className="report-body plus-fail" role="alert">
                  <p className="plus-fail-title">{COPY.failTitle}</p>
                  <p className="plus-fail-reason">{step.reason}</p>
                  <p className="plus-fail-nocharge">{COPY.failNoCharge}</p>
                </div>
                <div className="report-actions">
                  <button type="button" className="report-cancel" onClick={() => setStep({ kind: 'closed' })}>{COPY.skip}</button>
                  <button type="button" className="report-submit" onClick={() => setStep({ kind: 'confirm' })}>{COPY.failRetry}</button>
                </div>
              </>
            )}
          </div>
        </div>,
        document.body,
      )}

      {success && createPortal(
        <div className="plus-success" role="dialog" aria-label={COPY.successTitle}>
          <PlusMark size={88} animate />
          <div className="plus-fade">
            <p className="plus-success-title">{COPY.successTitle}</p>
            {success.status === 'trial' && success.trialEndsAt && plan && (
              <p className="plus-success-sub">
                {COPY.successTrial(twDate(success.trialEndsAt), twDate(success.chargeStartsAt), plan.period, plan.price)}
              </p>
            )}
          </div>
          <div className="plus-success-list plus-fade">
            <div className="set-card plus-feature-card">
              {COPY.features.map((feature) => (
                <button key={feature.key} type="button" className="set-row" onClick={() => navigate(feature.to)}>
                  <span className="set-row-text"><span className="plus-feature-title">{feature.title}</span></span>
                  <ChevronRight size={15} className="set-row-chevron" aria-hidden="true" />
                </button>
              ))}
            </div>
          </div>
          <div className="plus-success-actions plus-fade">
            <button type="button" className="keycap-btn plus-cta" onClick={() => navigate('/review')}>{COPY.successPrimary}</button>
            <button type="button" className="plus-text-btn" onClick={() => navigate(-1)}>{COPY.successSecondary}</button>
          </div>
        </div>,
        document.body,
      )}

      {toast && <div className="center-toast">{toast}</div>}
    </div>
  )
}
