import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { getReports, reviewReport, setLegalHold, type ModerationReport, type ReportSource, type ReportStatus } from '../api'
import { CATEGORY_LABEL, ChatSnapshot, SeverityBadge, TARGET_LABEL, formatDate } from '../ui'

export default function ReportsPage() {
  const [status, setStatus] = useState<ReportStatus | ''>('PENDING')
  const [source, setSource] = useState<ReportSource>('')
  const [items, setItems] = useState<ModerationReport[]>([])
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [loading, setLoading] = useState(false)
  const [openId, setOpenId] = useState<string | null>(null)
  // 違法性內容下架（保存 180 天）。打開處理面板時決定預設值：已經勾過的、或性相關的預設勾起
  const [takedown, setTakedown] = useState(false)
  const [resolution, setResolution] = useState('')

  useEffect(() => { load() }, [status, source])

  async function load() {
    setLoading(true)
    setError('')
    try {
      setItems(await getReports(status, 50, source))
    } catch (e) {
      setError(e instanceof Error ? e.message : '載入失敗')
    } finally {
      setLoading(false)
    }
  }

  async function review(id: string, next: ReportStatus, hideTarget: boolean | null) {
    setError('')
    try {
      await reviewReport(id, {
        status: next,
        resolution: resolution.trim() || undefined,
        hideTarget,
        illegalTakedown: next === 'RESOLVED' ? takedown : undefined,
      })
      setNotice(next === 'DISMISSED' ? '已駁回此檢舉' : '已標記處理完成')
      setOpenId(null)
      setResolution('')
      await load()
    } catch (e) {
      setError(e instanceof Error ? e.message : '處置失敗')
    }
  }

  function openPanel(r: ModerationReport) {
    setOpenId(r.id)
    setTakedown(r.illegalTakedownAt != null || r.category === 'SEXUAL')
  }

  async function toggleHold(r: ModerationReport) {
    const on = !r.legalHold
    let note: string | undefined
    if (on) {
      const input = window.prompt('設為保存中：這筆檢舉與指到的內容不會被清除，直到手動解除\n請填來函機關或案號（會記在審核軌跡）')
      if (input === null) return
      note = input.trim() || undefined
    } else if (!window.confirm('解除保存中？之後會照一般期限清除')) {
      return
    }
    setError('')
    try {
      await setLegalHold(r.id, { on, note })
      setNotice(on ? '已設為保存中' : '已解除保存中')
      await load()
    } catch (e) {
      setError(e instanceof Error ? e.message : '設定失敗')
    }
  }

  return (
    <>
      <div className="page-head">
        <h1 className="page-title">檢舉處理</h1>
        <span className="page-sub">依嚴重度排序，自我傷害與暴力威脅永遠排在最前</span>
      </div>

      <div className="toolbar">
        <select className="select" value={status} onChange={(e) => setStatus(e.target.value as ReportStatus | '')}>
          <option value="PENDING">待處理</option>
          <option value="RESOLVED">已處理</option>
          <option value="DISMISSED">已駁回</option>
          <option value="RESTORED">已退回</option>
          <option value="">全部</option>
        </select>
        {/* 系統標記＝審核規則命中但照常發出的內容（提醒不擋，2026-12-02） */}
        <select className="select" value={source} onChange={(e) => setSource(e.target.value as ReportSource)}>
          <option value="">檢舉與系統標記</option>
          <option value="user">只看使用者檢舉</option>
          <option value="system">只看系統標記</option>
        </select>
        <button className="btn" onClick={load} disabled={loading}>重新整理</button>
      </div>

      {error && <div className="msg msg-error">{error}</div>}
      {notice && <div className="msg msg-ok">{notice}</div>}

      {loading && <div className="empty">載入中…</div>}
      {!loading && items.length === 0 && <div className="empty">目前沒有檢舉</div>}

      <div style={{ display: 'grid', gap: 12 }}>
        {items.map((r) => (
          <div className="card" key={r.id}>
            <div style={{ display: 'flex', gap: 10, alignItems: 'center', flexWrap: 'wrap', marginBottom: 8 }}>
              <SeverityBadge severity={r.severity} />
              <strong>{CATEGORY_LABEL[r.category] ?? r.category}</strong>
              <span className="badge badge-tier">{TARGET_LABEL[r.targetType] ?? r.targetType}</span>
              {r.systemFlag && <span className="badge">系統標記・已照常發出</span>}
              <span className="mono">{formatDate(r.createdAt)}</span>
              {r.severity >= 100 && (
                <span className="badge badge-sev-high">請優先關心當事人</span>
              )}
            </div>

            {r.detail && (
              <div style={{ marginBottom: 8 }}>
                <div className="stat-label">{r.systemFlag ? '系統標記原因' : '檢舉人補充'}</div>
                <div>{r.detail}</div>
              </div>
            )}

            <div style={{ marginBottom: 8 }}>
              <div className="stat-label">{r.systemFlag ? '內容（發出當下的快照）' : '被檢舉內容（檢舉當下的快照）'}</div>
              {r.targetType === 'CHAT_MESSAGE'
                ? <ChatSnapshot reportId={r.id} />
                : <div className="snapshot">{r.contextSnapshot || '（無內容）'}</div>}
            </div>

            <div className="field-row">
              <span className="field-label">{r.systemFlag ? "發文者" : "被檢舉人"}</span>
              <span className="field-value">
                <Link className="link-btn" to={`/users/${r.reportedUserId}`}>{r.reportedUserId}</Link>
                　累計被檢舉 <strong>{r.reportsAgainstUser}</strong> 次
              </span>
            </div>

            {(r.targetHidden != null || r.targetNote) && (
              <div className="field-row">
                <span className="field-label">內容狀態</span>
                <span className="field-value">
                  {/* targetNote：本人已經刪除／收回（內容還會留到哪一天），或貼文作者已經
                      自己把這則回應藏起來。有這句話的時候它比「正常顯示中」重要——
                      本人拿掉的內容一般使用者已經看不到了，這裡的快照是唯一看得到的地方。 */}
                  {r.targetNote
                    ? r.targetNote
                    : r.targetHidden ? '已隱藏，一般使用者與原作者都看不到' : '正常顯示中'}
                  {r.targetNote && r.targetHidden && '；後台已隱藏'}
                </span>
              </div>
            )}

            {r.targetCreatedAt && (
              <div className="field-row">
                <span className="field-label">發文時間</span>
                <span className="field-value mono">{formatDate(r.targetCreatedAt)}</span>
              </div>
            )}

            {/* 保存：違法性內容下架從下架那天起保存 180 天；保存中（警方或檢調調資料）開著就不清 */}
            <div className="field-row">
              <span className="field-label">保存</span>
              <span className="field-value">
                {r.legalHold && <span className="badge badge-sev-high">保存中，不會清除</span>}
                {r.illegalTakedownAt && (
                  <span>　違法性內容下架，保存到 {formatDate(new Date(new Date(r.illegalTakedownAt).getTime() + 180 * 86400000).toISOString())}</span>
                )}
                {!r.legalHold && !r.illegalTakedownAt && <span className="page-sub">一般期限（處理完 30 天清內容）</span>}
                {'　'}
                <button className="btn btn-sm" onClick={() => toggleHold(r)}>
                  {r.legalHold ? '解除保存中' : '設為保存中'}
                </button>
              </span>
            </div>

            {r.status !== 'PENDING' && (
              <>
                <div className="field-row">
                  <span className="field-label">處理紀錄</span>
                  <span className="field-value">
                    <span className="mono">{r.status}　{formatDate(r.reviewedAt)}　by {r.reviewedBy ?? '—'}</span>
                    {r.resolution && <div>{r.resolution}</div>}
                  </span>
                </div>
                {/* 寄信會失敗（SMTP 額度、查無信箱），失敗之後沒有地方看得出來，
                    管理者會以為當事人已經被通知了。 */}
                <div className="field-row">
                  <span className="field-label">結果通知</span>
                  <span className="field-value">
                    {r.outcomeMailSent === true && '已寄出給檢舉人與被檢舉人'}
                    {r.outcomeMailSent === false && '寄信失敗，對方沒有收到通知'}
                    {r.outcomeMailSent == null && '未寄送（自我傷害通報不寄信，或查不到信箱）'}
                  </span>
                </div>
              </>
            )}

            {openId === r.id ? (
              <div style={{ marginTop: 10 }}>
                <textarea
                  className="textarea"
                  placeholder="處理說明（會記錄在這筆檢舉上）"
                  value={resolution}
                  onChange={(e) => setResolution(e.target.value)}
                />
                <label style={{ display: 'flex', gap: 6, alignItems: 'center', marginTop: 8 }}>
                  <input type="checkbox" checked={takedown} onChange={(e) => setTakedown(e.target.checked)} />
                  違法性內容下架（保存 180 天）
                </label>
                <div className="page-sub">結案時才算數；駁回或退回會一併取消</div>
                <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap', marginTop: 8 }}>
                  {/* 已經隱藏的內容要給得出一條回頭路。
                      原本三顆按鈕送的 hideTarget 只有 true 與 null——null 的意思是
                      「這次不要動隱藏狀態」，所以誤判之後怎麼按都救不回來：
                      後端的 SetTargetHidden(false) 一直在，只是後台叫不到它。 */}
                  {r.targetHidden === true ? (
                    <button className="btn btn-primary" onClick={() => review(r.id, 'DISMISSED', false)}>
                      退回給作者（解除隱藏）
                    </button>
                  ) : (
                    <button className="btn btn-danger" onClick={() => review(r.id, 'RESOLVED', true)}>
                      隱藏內容並結案
                    </button>
                  )}
                  <button className="btn btn-primary" onClick={() => review(r.id, 'RESOLVED', null)}>
                    不動內容，結案
                  </button>
                  <button className="btn" onClick={() => review(r.id, 'DISMISSED', null)}>
                    駁回檢舉
                  </button>
                  <button className="btn" onClick={() => { setOpenId(null); setResolution('') }}>取消</button>
                </div>
                <div className="page-sub" style={{ marginTop: 6 }}>
                  {r.targetHidden === true
                    ? '退回會讓這則內容重新公開。貼文會把累積的檢舉次數歸零（不然再被檢舉一次就又會自動隱藏）'
                    : '需要停權或封鎖帳號，請點上方被檢舉人進入其詳細頁處置'}
                </div>
              </div>
            ) : (
              <button className="btn btn-sm" style={{ marginTop: 8 }} onClick={() => openPanel(r)}>
                處理這筆
              </button>
            )}
          </div>
        ))}
      </div>
    </>
  )
}

/**
 * 私人聊天的檢舉內容：預設不顯示，按了才向後端要，每按一次後端都留查看紀錄（誰、何時、哪一筆）。
 * 內容是檢舉當下留存的被檢舉訊息與前後各最多 5 則
 */

