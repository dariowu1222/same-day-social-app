import { useEffect, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { ChevronRight } from 'lucide-react'
import { getCaughtCount } from './api'
import './gratitude.css'

function Row({ title, desc, onClick }: { title: string; desc: string; onClick: () => void }) {
  return (
    <button className="me-row" type="button" onClick={onClick}>
      <span className="me-row-text">
        {title}
        <small>{desc}</small>
      </span>
      <ChevronRight size={18} strokeWidth={2} aria-hidden="true" />
    </button>
  )
}

/**
 * 我的頁「樹洞裡的你」（UI 規格：S20 到 S22 的共同容器）。只有本人看得到。
 * 第一行是你接住過幾個人；這個數字不出現在任何別人看得到的地方。
 */
export default function MeGratitudeSection() {
  const navigate = useNavigate()
  const [count, setCount] = useState<number | null>(null)

  useEffect(() => {
    getCaughtCount().then((res) => setCount(res.data.count)).catch(() => setCount(null))
  }, [])

  return (
    <section className="me-card me-rows" aria-label="樹洞裡的你">
      {count !== null && (
        <p className={`caught-count-row${count === 0 ? ' is-zero' : ''}`}>
          {count === 0 ? '在樹洞回應別人，這裡會記得你陪過幾個人' : `你接住過 ${count} 個人`}
        </p>
      )}
      <Row title="我的回顧" desc="這段日子的心情起伏" onClick={() => navigate('/review')} />
      <Row title="收到的感謝" desc="原PO 謝過你的回應" onClick={() => navigate('/thanks')} />
      <Row title="收藏的回應" desc="讓你好過一點的那幾句" onClick={() => navigate('/saved')} />
    </section>
  )
}
