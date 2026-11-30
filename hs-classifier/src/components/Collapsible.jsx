import { useId, useState } from 'react'
import { ChevronDown } from 'lucide-react'

// Panel yang buka/tutup mulus (tinggi dianimasikan lewat grid 0fr -> 1fr, lihat .collapse di design-system.css).
// Isi tetap ter-mount saat tertutup, jadi state di dalamnya (filter, input) tidak hilang.
export function Collapse({ open, id, labelledBy, children }) {
  return (
    <div id={id} role="region" aria-labelledby={labelledBy} className={`collapse${open ? ' open' : ''}`}>
      <div className="collapse-inner">{children}</div>
    </div>
  )
}

// Section dengan header berupa tombol. `title` = isi header.
export default function Collapsible({ title, className = '', defaultOpen = false, children }) {
  const [open, setOpen] = useState(defaultOpen)
  const uid = useId()
  return (
    <section className={`collapsible ${className}`}>
      <button type="button" id={`${uid}-h`} className="collapse-toggle subheading" aria-expanded={open}
        aria-controls={`${uid}-p`} onClick={() => setOpen(o => !o)}>
        <div>{title}</div>
        <ChevronDown size={16} className="collapse-chevron" aria-hidden="true" />
      </button>
      <Collapse open={open} id={`${uid}-p`} labelledBy={`${uid}-h`}>
        <div className="collapse-body">{children}</div>
      </Collapse>
    </section>
  )
}
