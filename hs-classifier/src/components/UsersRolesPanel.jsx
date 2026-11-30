import { useCallback, useEffect, useRef, useState } from 'react'
import { AlertTriangle, Check, ChevronDown, KeyRound, Pencil, Plus, Search, Shield, Users } from 'lucide-react'
import Modal from './Modal'
import {
  createRole, createUser, deleteRole, deleteUser, listRoles, listUsers,
  resetUserPassword, updateRole, updateUser,
} from '../services/apiClient'

// Admin: kelola user dan role (CRUD) dengan modal & tata letak simetris.

function Feedback({ error, notice }) {
  if (error)  return <p role="alert" className="notice danger"><AlertTriangle size={16} aria-hidden="true" /><span>{error}</span></p>
  if (notice) return <p role="status" className="notice success"><Check size={16} aria-hidden="true" /><span>{notice}</span></p>
  return null
}

/** Runs an async action, then reports success or the server's error message. */
function useAction() {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState(null)
  const [notice, setNotice] = useState(null)
  const clear = () => { setError(null); setNotice(null) }
  const run = async (fn, okMessage) => {
    setBusy(true); setError(null); setNotice(null)
    try { await fn(); if (okMessage) setNotice(okMessage); return true }
    catch (e) { setError(e.message); return false }
    finally { setBusy(false) }
  }
  return { busy, error, notice, clear, run }
}

// ─── Roles ────────────────────────────────────────────────────────────────────

function RolesPanel({ roles, reload }) {
  const [modal, setModal] = useState(null) // null | { mode: 'create' | 'edit', id?, isSystem?, name, description }
  const addBtnRef = useRef(null)
  const act = useAction()
  const modalAct = useAction()

  const openCreate = () => {
    modalAct.clear()
    setModal({ mode: 'create', name: '', description: '' })
  }
  const openEdit = (r) => {
    modalAct.clear()
    setModal({ mode: 'edit', id: r.id, isSystem: r.isSystem, name: r.name, description: r.description || '' })
  }
  const closeModal = () => setModal(null)

  const submitModal = async (e) => {
    e.preventDefault()
    if (!modal) return
    const ok = modal.mode === 'create'
      ? await modalAct.run(() => createRole(modal.name.trim(), modal.description.trim()))
      : await modalAct.run(() => updateRole(modal.id, {
          ...(modal.isSystem ? {} : { name: modal.name.trim() }),
          description: modal.description.trim(),
        }))
    if (ok) {
      closeModal()
      reload()
    }
  }

  const toggle = (r) => act.run(
    () => updateRole(r.id, { isActive: !r.isActive }),
    r.isActive ? `Role ${r.name} dinonaktifkan.` : `Role ${r.name} diaktifkan.`,
  ).then(reload)

  const remove = (r) => {
    if (!confirm(`Hapus role ${r.name}?`)) return
    act.run(() => deleteRole(r.id), `Role ${r.name} dihapus.`).then(reload)
  }

  return (
    <section className="panel ur-panel">
      <div className="ur-header">
        <div className="ur-title">
          <Shield size={18} aria-hidden="true" />
          <div>
            <h2>Manajemen Role</h2>
            <p className="hint">{roles.length} role terdaftar</p>
          </div>
        </div>
        <button ref={addBtnRef} type="button" className="primary-button" onClick={openCreate}>
          <Plus size={16} aria-hidden="true" />
          <span>Tambah Role</span>
        </button>
      </div>

      <Feedback error={act.error} notice={act.notice} />

      <div className="table-scroll">
        <table className="data-table ur-table">
          <thead>
            <tr>
              <th scope="col">Nama Role</th>
              <th scope="col">Deskripsi</th>
              <th scope="col" className="ur-col-num">Jumlah User</th>
              <th scope="col">Status</th>
              <th scope="col" className="ur-col-actions">Aksi</th>
            </tr>
          </thead>
          <tbody>
            {roles.map(r => (
              <tr key={r.id}>
                <td><strong>{r.name}</strong></td>
                <td className="ur-desc">{r.description || <span className="hint">—</span>}</td>
                <td className="ur-col-num">{r.userCount}</td>
                <td>
                  <span className={`badge ${r.isActive ? 'success' : 'neutral'}`}>
                    {r.isActive ? 'Aktif' : 'Nonaktif'}
                  </span>
                </td>
                <td className="ur-col-actions">
                  <div className="ur-actions">
                    <button type="button" className="outline-button" onClick={() => openEdit(r)} disabled={act.busy}>
                      <Pencil size={14} aria-hidden="true" />
                      <span>Edit</span>
                    </button>
                    {!r.isSystem && (
                      <>
                        <button type="button" className="outline-button" onClick={() => toggle(r)} disabled={act.busy}>
                          {r.isActive ? 'Nonaktifkan' : 'Aktifkan'}
                        </button>
                        <button type="button" className="danger-button" onClick={() => remove(r)} disabled={act.busy}>
                          Hapus
                        </button>
                      </>
                    )}
                  </div>
                </td>
              </tr>
            ))}
            {roles.length === 0 && (
              <tr><td colSpan={5} className="ur-empty">Belum ada role.</td></tr>
            )}
          </tbody>
        </table>
      </div>

      <Modal
        open={!!modal}
        onClose={closeModal}
        returnFocusRef={addBtnRef}
        titleId="role-modal-title"
        title={modal?.mode === 'create' ? 'Tambah Role Baru' : `Edit Role: ${modal?.name}`}
        footer={(
          <>
            <Feedback error={modalAct.error} />
            <div className="ur-modal-actions">
              <button type="button" className="outline-button" onClick={closeModal} disabled={modalAct.busy}>
                Batal
              </button>
              <button type="submit" form="role-modal-form" className="primary-button" disabled={modalAct.busy}>
                {modalAct.busy ? 'Menyimpan...' : 'Simpan'}
              </button>
            </div>
          </>
        )}
      >
        {modal && (
          <form id="role-modal-form" onSubmit={submitModal} className="ur-form">
            <label className="field">
              <span>Nama Role</span>
              <input
                type="text"
                required
                maxLength={50}
                disabled={modal.isSystem}
                value={modal.name}
                placeholder="mis. Auditor"
                onChange={e => setModal(m => ({ ...m, name: e.target.value }))}
              />
            </label>
            <label className="field">
              <span>Deskripsi</span>
              <textarea
                rows={3}
                maxLength={200}
                value={modal.description}
                placeholder="Jelaskan tugas atau batasan role ini..."
                onChange={e => setModal(m => ({ ...m, description: e.target.value }))}
              />
            </label>
          </form>
        )}
      </Modal>
    </section>
  )
}

// ─── Users ────────────────────────────────────────────────────────────────────

function UsersPanel({ roles }) {
  const [data, setData] = useState({ items: [], total: 0 })
  const [filter, setFilter] = useState({ search: '', role: '', isActive: '' })
  const [page, setPage] = useState(1)
  const [userModal, setUserModal] = useState(null) // null | { mode: 'create' | 'edit', id?, email, password, role, isActive }
  const [pwModal, setPwModal] = useState(null)     // null | { id, email, newPassword }

  const addBtnRef = useRef(null)
  const act = useAction()
  const modalAct = useAction()
  const pwAct = useAction()

  const load = useCallback(() =>
    listUsers({ ...filter, page }).then(setData, e => act.run(() => { throw e })),
  // eslint-disable-next-line react-hooks/exhaustive-deps
  [filter, page])
  useEffect(() => { load() }, [load])

  const activeRoles = roles.filter(r => r.isActive)
  const defaultRole = activeRoles.find(r => r.name === 'Classifier')?.name || activeRoles[0]?.name || 'Classifier'

  const openCreate = () => {
    modalAct.clear()
    setUserModal({ mode: 'create', email: '', password: '', role: defaultRole, isActive: true })
  }
  const openEdit = (u) => {
    modalAct.clear()
    setUserModal({ mode: 'edit', id: u.id, email: u.email, password: '', role: u.role, isActive: u.isActive })
  }
  const openResetPw = (u) => {
    pwAct.clear()
    setPwModal({ id: u.id, email: u.email, newPassword: '' })
  }

  const submitUserModal = async (e) => {
    e.preventDefault()
    if (!userModal) return
    const ok = userModal.mode === 'create'
      ? await modalAct.run(() => createUser(userModal.email.trim(), userModal.password, userModal.role))
      : await modalAct.run(() => updateUser(userModal.id, {
          email: userModal.email.trim(),
          role: userModal.role,
          isActive: userModal.isActive,
        }))
    if (ok) {
      setUserModal(null)
      load()
    }
  }

  const submitPwModal = async (e) => {
    e.preventDefault()
    if (!pwModal) return
    const ok = await pwAct.run(() => resetUserPassword(pwModal.id, pwModal.newPassword))
    if (ok) {
      setPwModal(null)
      act.run(async () => {}, `Password untuk ${pwModal.email} berhasil diubah.`)
    }
  }

  const remove = (u) => {
    if (!confirm(`Nonaktifkan user ${u.email}? Riwayat kasusnya tetap tersimpan.`)) return
    act.run(() => deleteUser(u.id), `User ${u.email} dinonaktifkan.`).then(load)
  }

  const activate = (u) => {
    act.run(() => updateUser(u.id, { isActive: true }), `User ${u.email} diaktifkan.`).then(load)
  }

  const totalPages = Math.max(1, Math.ceil(data.total / 20))

  return (
    <section className="panel ur-panel">
      <div className="ur-header">
        <div className="ur-title">
          <Users size={18} aria-hidden="true" />
          <div>
            <h2>Manajemen Pengguna</h2>
            <p className="hint">{data.total} pengguna terdaftar</p>
          </div>
        </div>
        <button ref={addBtnRef} type="button" className="primary-button" onClick={openCreate}>
          <Plus size={16} aria-hidden="true" />
          <span>Tambah User</span>
        </button>
      </div>

      <Feedback error={act.error} notice={act.notice} />

      <div className="ur-filter-bar">
        <label className="field">
          <span>Cari Email</span>
          <div className="search">
            <Search size={16} aria-hidden="true" />
            <input
              type="search"
              placeholder="nama@perusahaan.com"
              value={filter.search}
              onChange={e => { setPage(1); setFilter(f => ({ ...f, search: e.target.value })) }}
            />
          </div>
        </label>
        <label className="field">
          <span>Filter Role</span>
          <div className="select-wrap">
            <select value={filter.role} onChange={e => { setPage(1); setFilter(f => ({ ...f, role: e.target.value })) }}>
              <option value="">Semua Role</option>
              {roles.map(r => <option key={r.id} value={r.name}>{r.name}</option>)}
            </select>
            <ChevronDown size={15} aria-hidden="true" />
          </div>
        </label>
        <label className="field">
          <span>Filter Status</span>
          <div className="select-wrap">
            <select value={filter.isActive} onChange={e => { setPage(1); setFilter(f => ({ ...f, isActive: e.target.value })) }}>
              <option value="">Semua Status</option>
              <option value="true">Aktif</option>
              <option value="false">Nonaktif</option>
            </select>
            <ChevronDown size={15} aria-hidden="true" />
          </div>
        </label>
      </div>

      <div className="table-scroll">
        <table className="data-table ur-table">
          <thead>
            <tr>
              <th scope="col">Email</th>
              <th scope="col">Role</th>
              <th scope="col">Status</th>
              <th scope="col" className="ur-col-actions">Aksi</th>
            </tr>
          </thead>
          <tbody>
            {data.items.map(u => (
              <tr key={u.id}>
                <td><strong>{u.email}</strong></td>
                <td>{u.role}</td>
                <td>
                  <span className={`badge ${u.isActive ? 'success' : 'neutral'}`}>
                    {u.isActive ? 'Aktif' : 'Nonaktif'}
                  </span>
                </td>
                <td className="ur-col-actions">
                  <div className="ur-actions">
                    <button type="button" className="outline-button" onClick={() => openEdit(u)} disabled={act.busy}>
                      <Pencil size={14} aria-hidden="true" />
                      <span>Edit</span>
                    </button>
                    <button type="button" className="outline-button" onClick={() => openResetPw(u)} disabled={act.busy}>
                      <KeyRound size={14} aria-hidden="true" />
                      <span>Reset Password</span>
                    </button>
                    {u.isActive
                      ? <button type="button" className="danger-button" onClick={() => remove(u)} disabled={act.busy}>Nonaktifkan</button>
                      : <button type="button" className="outline-button" onClick={() => activate(u)} disabled={act.busy}>Aktifkan</button>}
                  </div>
                </td>
              </tr>
            ))}
            {data.items.length === 0 && (
              <tr><td colSpan={4} className="ur-empty">Tidak ada pengguna yang cocok.</td></tr>
            )}
          </tbody>
        </table>
      </div>

      <div className="ur-pagination">
        <span className="hint">Halaman {page} dari {totalPages}</span>
        <div className="ur-actions">
          <button type="button" className="outline-button" disabled={page <= 1} onClick={() => setPage(p => p - 1)}>
            Sebelumnya
          </button>
          <button type="button" className="outline-button" disabled={page >= totalPages} onClick={() => setPage(p => p + 1)}>
            Berikutnya
          </button>
        </div>
      </div>

      <Modal
        open={!!userModal}
        onClose={() => setUserModal(null)}
        returnFocusRef={addBtnRef}
        titleId="user-modal-title"
        title={userModal?.mode === 'create' ? 'Tambah User Baru' : 'Edit User'}
        footer={(
          <>
            <Feedback error={modalAct.error} />
            <div className="ur-modal-actions">
              <button type="button" className="outline-button" onClick={() => setUserModal(null)} disabled={modalAct.busy}>
                Batal
              </button>
              <button type="submit" form="user-modal-form" className="primary-button" disabled={modalAct.busy}>
                {modalAct.busy ? 'Menyimpan...' : 'Simpan'}
              </button>
            </div>
          </>
        )}
      >
        {userModal && (
          <form id="user-modal-form" onSubmit={submitUserModal} className="ur-form">
            <label className="field">
              <span>Email</span>
              <input
                type="email"
                required
                maxLength={200}
                value={userModal.email}
                placeholder="user@perusahaan.com"
                onChange={e => setUserModal(m => ({ ...m, email: e.target.value }))}
              />
            </label>
            {userModal.mode === 'create' && (
              <label className="field">
                <span>Password (minimal 8 karakter)</span>
                <input
                  type="password"
                  required
                  minLength={8}
                  value={userModal.password}
                  placeholder="••••••••"
                  onChange={e => setUserModal(m => ({ ...m, password: e.target.value }))}
                />
              </label>
            )}
            <label className="field">
              <span>Role</span>
              <div className="select-wrap">
                <select
                  value={userModal.role}
                  onChange={e => setUserModal(m => ({ ...m, role: e.target.value }))}
                >
                  {roles
                    .filter(r => r.isActive || r.name === userModal.role)
                    .map(r => <option key={r.id} value={r.name}>{r.name}</option>)}
                </select>
                <ChevronDown size={15} aria-hidden="true" />
              </div>
            </label>
            {userModal.mode === 'edit' && (
              <label className="field">
                <span>Status Akun</span>
                <div className="select-wrap">
                  <select
                    value={userModal.isActive ? 'true' : 'false'}
                    onChange={e => setUserModal(m => ({ ...m, isActive: e.target.value === 'true' }))}
                  >
                    <option value="true">Aktif</option>
                    <option value="false">Nonaktif</option>
                  </select>
                  <ChevronDown size={15} aria-hidden="true" />
                </div>
              </label>
            )}
          </form>
        )}
      </Modal>

      <Modal
        open={!!pwModal}
        onClose={() => setPwModal(null)}
        titleId="pw-modal-title"
        title={`Reset Password: ${pwModal?.email || ''}`}
        footer={(
          <>
            <Feedback error={pwAct.error} />
            <div className="ur-modal-actions">
              <button type="button" className="outline-button" onClick={() => setPwModal(null)} disabled={pwAct.busy}>
                Batal
              </button>
              <button type="submit" form="pw-modal-form" className="primary-button" disabled={pwAct.busy}>
                {pwAct.busy ? 'Menyimpan...' : 'Simpan Password'}
              </button>
            </div>
          </>
        )}
      >
        {pwModal && (
          <form id="pw-modal-form" onSubmit={submitPwModal} className="ur-form">
            <label className="field">
              <span>Password Baru (minimal 8 karakter)</span>
              <input
                type="password"
                required
                minLength={8}
                value={pwModal.newPassword}
                placeholder="••••••••"
                onChange={e => setPwModal(m => ({ ...m, newPassword: e.target.value }))}
              />
            </label>
          </form>
        )}
      </Modal>
    </section>
  )
}

// ─── Container ────────────────────────────────────────────────────────────────

export default function UsersRolesPanel() {
  const [roles, setRoles] = useState([])
  const [error, setError] = useState(null)
  const reload = useCallback(() => listRoles().then(setRoles, e => setError(e.message)), [])
  useEffect(() => { reload() }, [reload])

  return (
    <>
      <div className="content-heading">
        <div className="content-heading-lead">
          <span className="content-heading-icon" aria-hidden="true"><Users size={19} /></span>
          <div>
            <h2>User &amp; Role</h2>
            <p>Kelola akun pengguna dan role akses aplikasi.</p>
          </div>
        </div>
      </div>
      <div className="admin-stack">
        {error && <Feedback error={error} />}
        <RolesPanel roles={roles} reload={reload} />
        <UsersPanel roles={roles} key={roles.length} />
      </div>
    </>
  )
}
