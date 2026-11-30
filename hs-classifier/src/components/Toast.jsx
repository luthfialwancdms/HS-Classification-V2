import { useEffect, useState } from 'react'
import { AlertTriangle, Check, X } from 'lucide-react'
import { TOAST_EVENT } from '../services/toast'

let nextId = 1

/** Standard popup notification container (auto-dismisses after 4.5s). */
export default function ToastContainer() {
  const [items, setItems] = useState([])

  useEffect(() => {
    const onToast = (e) => {
      const id = nextId++
      const item = { id, ...e.detail }
      setItems(prev => {
        // Deduplicate identical consecutive messages
        if (prev.some(x => x.message === item.message && x.type === item.type)) return prev
        return [...prev.slice(-3), item]
      })
      setTimeout(() => setItems(prev => prev.filter(x => x.id !== id)), 4500)
    }
    addEventListener(TOAST_EVENT, onToast)
    return () => removeEventListener(TOAST_EVENT, onToast)
  }, [])

  if (items.length === 0) return null

  return (
    <div className="toast-stack" aria-live="polite" aria-atomic="true">
      {items.map(t => (
        <div key={t.id} role={t.type === 'danger' ? 'alert' : 'status'} className={`toast ${t.type}`}>
          {t.type === 'danger'
            ? <AlertTriangle size={17} aria-hidden="true" />
            : <Check size={17} aria-hidden="true" />}
          <span>{t.message}</span>
          <button type="button" className="toast-close" aria-label="Tutup notifikasi"
            onClick={() => setItems(prev => prev.filter(x => x.id !== t.id))}>
            <X size={14} aria-hidden="true" />
          </button>
        </div>
      ))}
    </div>
  )
}
