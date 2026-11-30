import { useEffect, useState, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { useNavigate } from 'react-router-dom'
import { ChevronLeft } from 'lucide-react'
import { tagLabel } from '../../shared/lib/tagLabels'
import PlusIntroSheet from '../plus/PlusIntroSheet'
import { twDate } from '../plus/format'
import { getPlusStatus, type PlusStatus } from '../plus/api'
import {
  getAiConsent, getAiMonth, getDays, getMonthCard, getSummary, getYearBook, needsConsent, needsPlus, setAiConsent,
  type AiMonthReview, type EventCount, type MonthCard, type ReviewDay, type ReviewSummary, type YearBook,
} from './api'
import './review.css'
import '../plus/paid-topbar.css'

/**
 * 心情的顏色（UI 規格 S13）。不是評分：沒有好壞，只是讓一排圓點看得出起伏。
 * 五組：暖、平靜、累、低落、緊繃。顏色不是唯一的資訊——點開時一定用文字寫出心情。
 */
const MOOD_COLORS: Record<string, string> = {
  HAPPY: '#f2c46d', EXCITED: '#f2c46d',
  CALM: '#7aaa88',
  TIRED: '#d9c3a5',
  SAD: '#8fa8c8', LONELY: '#8fa8c8',
  ANXIOUS: '#d9a08a', ANGRY: '#d9a08a', WRONGED: '#d9a08a',
}

/** 三個月、六個月的起伏聚成每週一顆，顏色取那週出現最多的心情（一樣多取比較晚的）。 */
function weekly(series: { date: string; mood: string | null }[]) {
  const weeks: { date: string; mood: string | null }[] = []
  for (let i = 0; i < series.length; i += 7) {
    const chunk = series.slice(i, i + 7)
    const counts = new Map<string, { n: number; last: number }>()
    chunk.forEach((p, idx) => {
      if (!p.mood) return
      const c = counts.get(p.mood) ?? { n: 0, last: 0 }
      counts.set(p.mood, { n: c.n + 1, last: idx })
    })
    const best = [...counts.entries()].sort((a, b) => b[1].n - a[1].n || b[1].last - a[1].last)[0]
    weeks.push({ date: chunk[0].date, mood: best ? best[0] : null })
  }
  return weeks
}
const moodColor = (mood: string | null) => (mood ? MOOD_COLORS[mood] ?? '#b9b0a4' : undefined)

const INTROS = {
  trend: { title: '長期回顧', description: '看見好幾個月的起伏，不只最近七天' },
  events: { title: '常見的事', description: '這段日子裡，最常放在心上的是哪些事' },
  month: { title: '每月心情卡', description: '每個月一張卡，收起那個月的樣子' },
  year: { title: '這一年的你', description: '一本年度回顧冊，翻翻這一年走過的路' },
  ai: { title: 'AI 月回顧', description: '每個月初，替你把上個月寫下的今日整理成一段話，只有你自己看得到' },
}

function taipeiParts(date = new Date()) {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Taipei', year: 'numeric', month: '2-digit', day: '2-digit' })
    .formatToParts(date)
  const get = (type: string) => Number(parts.find((p) => p.type === type)?.value)
  return { year: get('year'), month: get('month') }
}

function monthPeriods(count: number): string[] {
  const { year, month } = taipeiParts()
  return Array.from({ length: count }, (_, i) => {
    const d = new Date(Date.UTC(year, month - 1 - i, 1))
    return `${d.getUTCFullYear()}-${String(d.getUTCMonth() + 1).padStart(2, '0')}`
  })
}

const monthLabel = (period: string) => `${Number(period.slice(5, 7))} 月`
const dayLabel = (date: string) => `${Number(date.slice(5, 7))}/${Number(date.slice(8, 10))}`

/** 常見的事：寫成一句話，不給百分比（規格 S13）。 */
function eventSentences(events: EventCount[]): string[] {
  return events.map((e, i) => (i === 0 ? `${tagLabel(e.eventType)}的事佔了大部分` : `也常提到${tagLabel(e.eventType)}`))
}

/** 免費使用者看到的樣子：外框和標題留著，內容蓋一層霧面，中間一行字加「看看是什麼」。不用鎖頭。 */
function Frost({ onIntro }: { onIntro: () => void }) {
  return (
    <div className="review-frost">
      <div className="review-frost-blur" aria-hidden="true">
        {Array.from({ length: 14 }, (_, i) => <span key={i} className="review-dot" style={{ background: Object.values(MOOD_COLORS)[i % 9] }} />)}
      </div>
      <div className="review-frost-label">
        <span>這是 Plus 功能</span>
        <button type="button" className="review-link" onClick={onIntro}>看看是什麼</button>
      </div>
    </div>
  )
}

function Section({ title, aside, children }: { title: string; aside?: ReactNode; children: ReactNode }) {
  return (
    <section className="review-section">
      <div className="review-section-head">
        <h2>{title}</h2>
        {aside}
      </div>
      {children}
    </section>
  )
}

type Loadable<T> = T | 'locked' | 'error' | null

/**
 * 回顧頁（UI 規格 S13、S14）。最近 7 天免費；其餘區塊是 Plus。
 * 已經產生過的每月心情卡、年冊、AI 月回顧，Plus 到期之後照樣看得到——後端決定，這裡照它回的畫。
 */
export default function ReviewPage() {
  const navigate = useNavigate()
  const [plus, setPlus] = useState<PlusStatus | null>(null)
  const [days, setDays] = useState<Loadable<ReviewDay[]>>(null)
  const [openDay, setOpenDay] = useState<string | null>(null)
  const [range, setRange] = useState<'4w' | '3m' | '6m'>('4w')
  const [summary, setSummary] = useState<Loadable<ReviewSummary>>(null)
  const [months, setMonths] = useState<Record<string, Loadable<MonthCard>>>({})
  const [year, setYear] = useState<Loadable<YearBook>>(null)
  const [aiEnabled, setAiEnabled] = useState(false)
  const [ai, setAi] = useState<Loadable<AiMonthReview> | 'consent'>(null)
  const [intro, setIntro] = useState<keyof typeof INTROS | null>(null)
  const [consentSheet, setConsentSheet] = useState(false)
  const [offDialog, setOffDialog] = useState(false)
  const [reloadKey, setReloadKey] = useState(0)

  const periods = monthPeriods(3)
  const previousMonth = periods[1]
  const longReview = !!plus?.entitlements.reviewLong

  useEffect(() => {
    getPlusStatus().then((r) => setPlus(r.data)).catch(() => setPlus(null))
    getDays().then((r) => setDays(r.data)).catch(() => setDays('error'))
    // 月卡與年冊一律問後端：沒 Plus 也可能有已經產生過的成品
    for (const period of monthPeriods(3)) {
      getMonthCard(period)
        .then((r) => setMonths((m) => ({ ...m, [period]: r.data })))
        .catch((e) => setMonths((m) => ({ ...m, [period]: needsPlus(e) ? 'locked' : 'error' })))
    }
    getYearBook(taipeiParts().year).then((r) => setYear(r.data)).catch((e) => setYear(needsPlus(e) ? 'locked' : 'error'))
    getAiConsent().then((r) => setAiEnabled(r.data.enabled)).catch(() => setAiEnabled(false))
    getAiMonth(monthPeriods(2)[1])
      .then((r) => setAi(r.data))
      .catch((e) => setAi(needsPlus(e) ? 'locked' : needsConsent(e) ? 'consent' : 'error'))
  }, [reloadKey])

  useEffect(() => {
    if (!longReview) return
    let alive = true
    getSummary(range)
      .then((r) => { if (alive) setSummary(r.data) })
      .catch((e) => { if (alive) setSummary(needsPlus(e) ? 'locked' : 'error') })
    return () => { alive = false }
  }, [range, longReview])

  async function turnOnAi() {
    const r = await setAiConsent(true)
    setAiEnabled(r.data.enabled)
    setConsentSheet(false)
    setReloadKey((k) => k + 1)
  }

  async function turnOffAi(deleteExisting: boolean) {
    const r = await setAiConsent(false, deleteExisting)
    setAiEnabled(r.data.enabled)
    setOffDialog(false)
    setReloadKey((k) => k + 1)
  }

  const noData = Array.isArray(days) && days.every((d) => !d.hasEntry)
  const selected = Array.isArray(days) ? days.find((d) => d.date === openDay) : undefined

  return (
    <div className="page review-page">
      <div className="detail-topbar">
        <button className="detail-back-btn" type="button" onClick={() => navigate(-1)} aria-label="返回">
          <ChevronLeft size={22} />
        </button>
        <span className="detail-topbar-title">我的回顧</span>
      </div>

      {/* 1. 最近 7 天（免費） */}
      <Section title="最近 7 天">
        {days === 'error' && (
          <p className="review-note">回顧暫時讀不到 <button type="button" className="review-link" onClick={() => setReloadKey((k) => k + 1)}>重新整理</button></p>
        )}
        {days === null && <div className="review-dots">{Array.from({ length: 7 }, (_, i) => <span key={i} className="review-dot is-skeleton" />)}</div>}
        {Array.isArray(days) && (
          <>
            <div className="review-dots" role="list">
              {days.map((day) => (
                <button
                  key={day.date}
                  type="button"
                  role="listitem"
                  className={`review-day${day.hasEntry ? '' : ' is-empty'}${openDay === day.date ? ' is-open' : ''}`}
                  disabled={!day.hasEntry}
                  aria-label={`${dayLabel(day.date)}${day.mood ? `，${tagLabel(day.mood)}` : '，沒有寫'}`}
                  onClick={() => setOpenDay(openDay === day.date ? null : day.date)}
                >
                  <span className="review-dot" style={day.hasEntry ? { background: moodColor(day.mood) } : undefined} />
                  <span className="review-day-label">{dayLabel(day.date)}</span>
                </button>
              ))}
            </div>
            {noData && (
              <div className="review-empty">
                <p>寫下第一則今日，這裡就會開始有你的樣子</p>
                <button type="button" className="keycap-btn" onClick={() => navigate('/')}>去寫今日</button>
              </div>
            )}
            {selected && (
              <div className="review-entries">
                {selected.mood && <p className="review-entry-mood">{twDate(selected.date)}・{tagLabel(selected.mood)}</p>}
                {selected.entries.map((entry) => (
                  <p key={entry.id} className="review-entry">{entry.content || '（只選了心情，沒有寫字）'}</p>
                ))}
              </div>
            )}
          </>
        )}
      </Section>

      {/* 2. 起伏（Plus） */}
      <Section
        title="起伏"
        aside={longReview && (
          <div className="review-ranges" role="tablist">
            {(['4w', '3m', '6m'] as const).map((r) => (
              <button key={r} type="button" role="tab" aria-selected={range === r} className={range === r ? 'is-on' : ''} onClick={() => setRange(r)}>
                {r === '4w' ? '四週' : r === '3m' ? '三個月' : '六個月'}
              </button>
            ))}
          </div>
        )}
      >
        {!longReview ? <Frost onIntro={() => setIntro('trend')} /> : typeof summary === 'object' && summary && (
          <div className={`review-series is-${summary.range}`}>
            {(range === '4w' ? summary.moodSeries : weekly(summary.moodSeries)).map((point) => (
              <span key={point.date} className={`review-bar${point.mood ? '' : ' is-empty'}`} style={{ background: moodColor(point.mood) }} title={point.date} />
            ))}
          </div>
        )}
      </Section>

      {/* 3. 常見的事（Plus） */}
      <Section title="常見的事">
        {!longReview ? <Frost onIntro={() => setIntro('events')} /> : typeof summary === 'object' && summary && (
          summary.topEventTypes.length === 0
            ? <p className="review-note">再多寫幾天，這裡就會整理出來</p>
            : <ul className="review-events">{eventSentences(summary.topEventTypes).map((s) => <li key={s}>{s}</li>)}</ul>
        )}
      </Section>

      {/* 4. 每月心情卡（Plus；產生過的照樣看得到） */}
      <Section title="每月心情卡">
        <div className="review-months">
          {/* 看得到的卡先列；沒權限的月份合併成最後一塊霧面，不要每個月各一塊 */}
          {periods.map((period) => {
            const card = months[period]
            if (!card || card === 'error' || card === 'locked') return null
            return (
              <div key={period} className="review-month-card">
                <p className="review-month-title">{monthLabel(period)}</p>
                {card.enoughData ? (
                  <>
                    <span className="review-month-mood" style={{ background: moodColor(card.mood) }} />
                    <p className="review-month-text">寫了 {card.daysWritten} 天{card.mood ? `，最常是「${tagLabel(card.mood)}」` : ''}</p>
                    {card.topEventTypes[0] && <p className="review-note">{eventSentences(card.topEventTypes.slice(0, 1))[0]}</p>}
                  </>
                ) : (
                  <p className="review-note">再寫幾天，這個月的卡片就會出現</p>
                )}
              </div>
            )
          })}
          {periods.some((period) => months[period] === 'locked') && <Frost onIntro={() => setIntro('month')} />}
        </div>
      </Section>

      {/* 5. 這一年的你（Plus；產生過的照樣看得到） */}
      <Section title="這一年的你">
        {year === 'locked' ? <Frost onIntro={() => setIntro('year')} /> : typeof year === 'object' && year && (
          year.enoughData ? (
            <div className="review-year">
              <div className="review-year-grid">
                {year.months.map((m) => (
                  <span key={m.period} className={`review-year-cell${m.daysWritten ? '' : ' is-empty'}`} style={{ background: moodColor(m.mood) }} title={monthLabel(m.period)} />
                ))}
              </div>
              <p className="review-month-text">這一年寫了 {year.daysWritten} 天{year.mood ? `，最常是「${tagLabel(year.mood)}」` : ''}</p>
            </div>
          ) : <p className="review-note">再寫一陣子，這一年的回顧冊就會出現</p>
        )}
      </Section>

      {/* 6. AI 月回顧（Plus，預設關閉，要自己開） */}
      <Section
        title="AI 月回顧"
        aside={(plus?.entitlements.aiMonthReview || aiEnabled) && (
          <button
            type="button"
            className={`review-switch${aiEnabled ? ' is-on' : ''}`}
            role="switch"
            aria-checked={aiEnabled}
            aria-label="AI 月回顧"
            onClick={() => (aiEnabled ? setOffDialog(true) : setConsentSheet(true))}
          >
            <span />
          </button>
        )}
      >
        {ai === 'locked' && <Frost onIntro={() => setIntro('ai')} />}
        {ai === 'consent' && <p className="review-note">開啟之後，每個月初會替你把上個月整理成一段話</p>}
        {typeof ai === 'object' && ai && (
          ai.enoughData
            ? <div className="review-ai"><p className="review-month-title">{monthLabel(previousMonth)}</p><p className="review-ai-text">{ai.text}</p></div>
            : <p className="review-note">上個月寫滿 5 天，AI 月回顧就會出現</p>
        )}
      </Section>

      {/* 7. 匯出：免費，永遠都在 */}
      <div className="review-footer">
        <button type="button" className="review-link" onClick={() => navigate('/settings/privacy')}>匯出我的原始資料</button>
      </div>

      {intro && <PlusIntroSheet {...INTROS[intro]} onClose={() => setIntro(null)} />}

      {/* S14：開啟 AI 月回顧的同意面板 */}
      {consentSheet && createPortal(
        <div className="report-mask" onClick={() => setConsentSheet(false)}>
          <div className="report-sheet" onClick={(e) => e.stopPropagation()} role="dialog" aria-label="開啟 AI 月回顧">
            <div className="report-head"><span className="report-title">開啟 AI 月回顧</span></div>
            <div className="report-body review-consent">
              <p>每個月初，我們會把你上個月自己寫的今日內容交給第三方 AI 服務（OpenAI，位於美國）分析</p>
              <p>只分析你自己寫的內容，不包含別人的回應或聊天</p>
              <p>分析結果只有你自己看得到，也不會拿去配對</p>
              <p>隨時可以關掉，關掉後不再送出新的內容</p>
            </div>
            <div className="report-actions">
              <button type="button" className="report-cancel" onClick={() => setConsentSheet(false)}>先不要</button>
              <button type="button" className="report-submit" onClick={() => void turnOnAi()}>同意並開啟</button>
            </div>
          </div>
        </div>,
        document.body,
      )}

      {/* S14：關閉時問要留著還是刪掉 */}
      {offDialog && createPortal(
        <div className="confirm-mask" onClick={() => setOffDialog(false)}>
          <div className="confirm-dialog" role="alertdialog" aria-modal="true" aria-label="關閉 AI 月回顧" onClick={(e) => e.stopPropagation()}>
            <div className="confirm-body">
              <p className="confirm-title">關閉 AI 月回顧</p>
              <p className="confirm-desc">之後不會再送出你的文字，已經產生的回顧要留著還是刪掉</p>
            </div>
            <div className="confirm-actions">
              <button type="button" className="confirm-btn" onClick={() => void turnOffAi(false)}>留著</button>
              <button type="button" className="confirm-btn is-primary is-danger" onClick={() => void turnOffAi(true)}>一起刪掉</button>
            </div>
          </div>
        </div>,
        document.body,
      )}
    </div>
  )
}
