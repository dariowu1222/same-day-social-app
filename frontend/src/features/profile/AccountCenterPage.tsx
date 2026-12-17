import { useCallback, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { ChevronLeft } from 'lucide-react'
import { useAuth } from '../auth/AuthContext'
import { deleteAccount } from '../auth/api'
import { useEscapeKey } from '../../shared/hooks/useEscapeKey'

export default function AccountCenterPage() {
  const navigate = useNavigate()
  const { user, logout } = useAuth()
  const [confirming, setConfirming] = useState(false)
  const [busy, setBusy] = useState(false)
  // 刪除中不能關，跟點遮罩的規則一樣
  const closeConfirm = useCallback(() => setConfirming(false), [])
  useEscapeKey(confirming && !busy, closeConfirm)
  const [error, setError] = useState('')

  if (!user) return null

  async function handleDelete() {
    setBusy(true)
    setError('')
    try {
      await deleteAccount()
      logout() // 清 token + user → 導回登入頁
    } catch (e) {
      setError(e instanceof Error ? e.message : '刪除失敗，請稍後再試')
      setBusy(false)
    }
  }

  return (
    <div className="page account-page">
      <div className="detail-topbar">
        <button className="detail-back-btn" type="button" onClick={() => navigate('/settings')} aria-label="返回">
          <ChevronLeft size={22} />
        </button>
        <span className="detail-topbar-title">帳號</span>
      </div>

      <section className="panel" style={{ marginTop: 12 }}>
        <p className="setting-section-title">帳號</p>
        <div className="account-row"><span>暱稱</span><strong>{user.nickname}</strong></div>
        {user.email && <div className="account-row"><span>Email</span><strong>{user.email}</strong></div>}
      </section>

      <section className="panel">
        <p className="setting-section-title">危險操作</p>
        <p className="account-danger-note">
          申請後帳號會先停用，30 天內登入可以復原；期滿後個人資料、今日、樹洞、送出的訊息和上傳的照片都會刪除
        </p>
        <button className="account-delete-btn" type="button" onClick={() => setConfirming(true)}>
          刪除帳號
        </button>
        {error && <p className="account-error">{error}</p>}
      </section>

      {confirming && (
        <div className="cr-confirm-mask" onClick={() => !busy && setConfirming(false)}>
          <div className="cr-confirm" role="alertdialog" onClick={e => e.stopPropagation()}>
            <div className="cr-confirm-title">確定要刪除帳號？</div>
            <div className="cr-confirm-desc">帳號會先停用，30 天內登入可以復原，期滿後資料會刪除</div>
            <div className="cr-confirm-actions">
              <button className="cr-confirm-cancel" type="button" disabled={busy} onClick={() => setConfirming(false)}>取消</button>
              <button className="cr-confirm-ok danger" type="button" disabled={busy} onClick={handleDelete}>
                {busy ? '刪除中⋯' : '確定刪除'}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}
