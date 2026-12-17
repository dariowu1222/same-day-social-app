import { LogOut, MessageSquare, PenLine, Sun, Trees, User } from 'lucide-react'
import { useNavigate } from 'react-router-dom'
import { useAuth } from '../../features/auth/AuthContext'
import { useIsDesktop } from '../hooks/useIsDesktop'
import BrandMark from './BrandMark'
import MoodFace from '../../features/today/MoodFace'
import { useTodayMood } from '../../features/today/todayMood'

export type PageKey = 'today' | 'rant' | 'chat' | 'profile'

// 四分頁：今日/樹洞/聊天/我的。設定不是每天會去的地方，收進「我的」右上角的齒輪；
// 通知中心也從那裡進去。任務未來回歸時插在「樹洞」與「聊天」之間。
const items: { key: PageKey; label: string; Icon: typeof Sun }[] = [
  { key: 'today', label: '今日', Icon: Sun },
  { key: 'rant', label: '樹洞', Icon: Trees },
  // { key: 'tasks', label: '任務', Icon: Flag }, // 任務功能暫時下架（後端保留）
  { key: 'chat', label: '聊天', Icon: MessageSquare },
  { key: 'profile', label: '我的', Icon: User },
]

type Props = {
  activePage: PageKey
  onChange: (page: PageKey) => void
  chatUnread?: number
}

export default function BottomNav({ activePage, onChange, chatUnread = 0 }: Props) {
  // 桌面版這條導覽會變成左側直欄，有空間放品牌與使用者資訊；
  // 手機版維持底部橫條，以下兩區塊連 DOM 都不會產生。
  const isDesktop = useIsDesktop()
  const { user, logout } = useAuth()
  const navigate = useNavigate()
  const todayMood = useTodayMood(isDesktop ? user?.userId : undefined)

  return (
    <nav className="bottom-nav" aria-label="主要導覽">
      {isDesktop && (
        <div className="nav-brand">
          <span className="nav-brand-mark" aria-hidden="true"><BrandMark /></span>
          <span className="nav-brand-text">同頻 <span className="nav-brand-today">Today</span></span>
        </div>
      )}

      {items.map(({ key, label, Icon }) => {
        const active = activePage === key
        return (
          <button
            key={key}
            type="button"
            className={`bn-tab nav-${key}${active ? ' active' : ''}`}
            onClick={() => onChange(key)}
            aria-current={active ? 'page' : undefined}
          >
            <span className="bn-capsule">
              <span className="bn-icon">
                <Icon size={21} strokeWidth={active ? 2.2 : 1.9} />
                {key === 'chat' && chatUnread > 0 && (
                  <span className="bn-badge">{chatUnread > 99 ? '99+' : chatUnread}</span>
                )}
              </span>
              <span className="bn-label">{label}</span>
            </span>
            </button>
        )
      })}

      {/* 電腦版：「說說看」常駐在導覽下方，「今天的你」小卡（UI 電腦版規格 12.3）。手機版沒有這兩塊 */}
      {isDesktop && user && (
        <>
          <button type="button" className="keycap-btn nav-compose" onClick={() => navigate('/rant/new')}>
            <PenLine size={22} strokeWidth={2.2} aria-hidden="true" />
            說說看
          </button>
          <section className="nav-mood" aria-label="今天的你">
            <p className="nav-mood-label">今天的你</p>
            {todayMood ? (
              <>
                <div className="nav-mood-row">
                  <MoodFace kind={todayMood.key} />
                  <div className="nav-mood-text">
                    <strong className="nav-mood-title">{todayMood.label}</strong>
                    <span className="nav-mood-sub">{todayMood.helper}</span>
                  </div>
                </div>
                <button type="button" className="nav-mood-change" onClick={() => onChange('today')}>換一個心情 ›</button>
              </>
            ) : (
              <>
                <p className="nav-mood-empty">今天過得怎麼樣</p>
                <button type="button" className="nav-mood-write" onClick={() => onChange('today')}>寫下今天</button>
              </>
            )}
          </section>
        </>
      )}

      {isDesktop && user && (
        <div className="nav-user">
          <span className="nav-user-avatar" aria-hidden="true">
            {user.nickname.trim()[0]?.toUpperCase() ?? '?'}
          </span>
          <span className="nav-user-name">{user.nickname}</span>
          <button type="button" className="nav-user-logout" onClick={logout} aria-label="登出">
            <LogOut size={16} strokeWidth={1.9} />
          </button>
        </div>
      )}
    </nav>
  )
}
