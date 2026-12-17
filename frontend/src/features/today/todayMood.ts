import { useEffect, useState } from 'react'
import type { MoodKind } from './MoodFace'

export type TodayQuickEntry = {
  key: MoodKind
  label: string
  helper: string
  prompt: string
  responseMode: string
}

/** 今日頁的四張心情卡。電腦版左側欄「今天的你」也讀這份 */
export const TODAY_QUICK_ENTRIES: TodayQuickEntry[] = [
  {
    key: 'tired',
    label: '有點累',
    helper: '想先被接住',
    prompt: '今天其實有點累，想找個人聽我說說...',
    responseMode: 'COMFORT_ME',
  },
  {
    key: 'wronged',
    label: '有點委屈',
    helper: '想被理解',
    prompt: '今天有件事讓我覺得有點委屈，明明...',
    responseMode: 'COMFORT_ME',
  },
  {
    key: 'talk',
    label: '想找人說說',
    helper: '不用急著解決',
    prompt: '今天有個瞬間，我突然很想找人說說...',
    responseMode: 'JUST_LISTEN',
  },
  {
    key: 'good',
    label: '今天還不錯',
    helper: '分享一點亮光',
    prompt: '今天有一件小事讓我覺得還不錯...',
    responseMode: 'SHARE_GOOD_NEWS',
  },
]

/*
 * 「今天的你」：今天送出過的心情，記在這台裝置上（電腦版左側欄小卡用，UI 電腦版規格 12.3）。
 * 只記心情種類和日期，不記內文；隔天自動失效。換帳號登入不會看到別人的。
 */
const STORAGE_KEY = 'sameday.todayMood'
const EVENT = 'sameday:today-mood'

function localDate() {
  const d = new Date()
  return `${d.getFullYear()}-${d.getMonth() + 1}-${d.getDate()}`
}

export function saveTodayMood(userId: string, key: MoodKind) {
  try {
    localStorage.setItem(STORAGE_KEY, JSON.stringify({ userId, key, date: localDate() }))
  } catch { /* 無痕模式寫不進去就算了，小卡顯示未選 */ }
  window.dispatchEvent(new Event(EVENT))
}

export function readTodayMood(userId: string | undefined): TodayQuickEntry | null {
  if (!userId) return null
  try {
    const saved = JSON.parse(localStorage.getItem(STORAGE_KEY) ?? 'null') as { userId?: string; key?: string; date?: string } | null
    if (!saved || saved.userId !== userId || saved.date !== localDate()) return null
    return TODAY_QUICK_ENTRIES.find((e) => e.key === saved.key) ?? null
  } catch {
    return null
  }
}

/** 讀今天的心情，今日頁送出時會即時更新 */
export function useTodayMood(userId: string | undefined) {
  const [mood, setMood] = useState(() => readTodayMood(userId))
  useEffect(() => {
    const sync = () => setMood(readTodayMood(userId))
    sync()
    window.addEventListener(EVENT, sync)
    window.addEventListener('storage', sync)
    return () => {
      window.removeEventListener(EVENT, sync)
      window.removeEventListener('storage', sync)
    }
  }, [userId])
  return mood
}
