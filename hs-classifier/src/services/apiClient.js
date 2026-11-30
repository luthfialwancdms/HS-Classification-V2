/**
 * apiClient.js — V2 client for the C# backend (Tasks 18.1, 18.3).
 * All HS codes, descriptions and rates come from the backend database; the
 * browser no longer calls any LLM directly.
 */

import { notifyError } from './toast'

const BASE_URL = (import.meta.env.VITE_API_URL ?? (import.meta.env.DEV ? 'http://localhost:5284' : '')).replace(/\/+$/, '')

// ─── Auth helpers ─────────────────────────────────────────────────────────────

export function getToken()  { return localStorage.getItem('hs_token') }
export function getRole()   { return localStorage.getItem('hs_role') }
export function clearToken(){ localStorage.removeItem('hs_token'); localStorage.removeItem('hs_role') }

// Tamu = pengunjung tanpa login: hanya klasifikasi, hasil heading 4 digit, dibatasi server per browser (X-Guest-Id).
export const isGuest = () => localStorage.getItem('hs_guest') === '1'
export const leaveGuest = () => localStorage.removeItem('hs_guest')
export function enterGuest() {
  localStorage.setItem('hs_guest', '1')
  if (!localStorage.getItem('hs_guest_id')) localStorage.setItem('hs_guest_id', uuid())
}
// crypto.randomUUID() hanya ada di konteks aman (https/localhost); getRandomValues jalan di http juga.
function uuid() {
  const b = crypto.getRandomValues(new Uint8Array(16))
  b[6] = (b[6] & 0x0f) | 0x40; b[8] = (b[8] & 0x3f) | 0x80
  const h = [...b].map(x => x.toString(16).padStart(2, '0')).join('')
  return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`
}
const guestHeaders = () => ({ 'X-Guest-Id': localStorage.getItem('hs_guest_id') || '' })

/** Fired when the session is missing/expired so the app can show the login screen. */
export const AUTH_EVENT = 'hs:auth-required'

function authHeaders() {
  const token = getToken()
  return token ? { Authorization: `Bearer ${token}` } : {}
}

// ─── Fetch with friendly errors + retry on transient failures (Task 18.3) ────

const FRIENDLY_STATUS = {
  400: 'Data yang dikirim tidak valid. Periksa kembali isian form.',
  401: 'Sesi Anda berakhir. Silakan login kembali.',
  403: 'Anda tidak memiliki akses untuk aksi ini.',
  404: 'Data tidak ditemukan di server.',
  500: 'Terjadi kesalahan di server. Coba beberapa saat lagi.',
}
const TRANSIENT = new Set([502, 503, 504])
const MAX_RETRIES = 2

const sleep = ms => new Promise(r => setTimeout(r, ms))

export async function apiFetch(path, options = {}, attempt = 0) {
  const isForm = options.body instanceof FormData
  let res
  try {
    res = await fetch(`${BASE_URL}${path}`, {
      ...options,
      headers: {
        ...(isForm ? {} : { 'Content-Type': 'application/json' }),
        ...authHeaders(),
        ...(options.headers || {}),
      },
    })
  } catch {
    // Network error (server down / CORS / offline)
    if (attempt < MAX_RETRIES) { await sleep(500 * 2 ** attempt); return apiFetch(path, options, attempt + 1) }
    const msg = 'Tidak dapat terhubung ke server backend. Pastikan API berjalan.'
    if (!options.silent) notifyError(msg)
    throw new Error(msg)
  }

  if (TRANSIENT.has(res.status) && attempt < MAX_RETRIES) {
    await sleep(500 * 2 ** attempt)
    return apiFetch(path, options, attempt + 1)
  }

  if (res.status === 401 && path !== '/api/auth/login') {
    clearToken()
    dispatchEvent(new Event(AUTH_EVENT))
  }

  if (!res.ok) {
    const body = await res.json().catch(() => ({}))
    const msg = body?.message || FRIENDLY_STATUS[res.status] || `Kesalahan API (${res.status})`
    if (!options.silent) notifyError(msg)
    throw new Error(msg)
  }

  const type = res.headers.get('content-type') || ''
  return type.includes('application/json') ? res.json() : res.blob()
}

// ─── Auth ─────────────────────────────────────────────────────────────────────

export async function login(email, password) {
  const data = await apiFetch('/api/auth/login', {
    method: 'POST',
    body: JSON.stringify({ email, password }),
  })
  // ponytail: token in localStorage is readable by any XSS; upgrade path is an httpOnly cookie issued by the API.
  leaveGuest()
  localStorage.setItem('hs_token', data.token)
  localStorage.setItem('hs_role', data.role)
  return data
}

// ─── Classification ────────────────────────────────────────────────────────────

/** Map V1 form fields → backend fact types. Unknown facts stay null (never defaulted). */
function mapFormToFacts(form) {
  return {
    commercial_name:   form.nama_dagang       || null,
    generic_name:      form.nama_generik      || null,
    material:          form.material_utama?.join(', ') || null,
    form:              form.bentuk_fisik      || null,
    primary_function:  form.fungsi_utama      || null,
    mobility:          form.mobilitas         || null,
    operating_area:    form.area_operasi      || null,
    primary_use:       form.sektor            || null,
    assembled_status:  mapKondisi(form.kondisi_impor),
    // "Kondisi Saat Impor" can itself say part / set / mixture; the explicit questions win when answered
    part_accessory:    kondisiIs(form, 'Aksesori') ? 'accessory'
                       : form.apakah_part === 'Ya' || kondisiIs(form, 'Bagian/Part') ? 'part'
                       : form.apakah_part === 'Tidak' ? 'complete' : null,
    set_kit:           form.apakah_set === 'Ya' || kondisiIs(form, 'Set/Kit') ? 'retail_set' : null,
    mixture_composite: kondisiIs(form, 'Campuran') ? 'mixture' : null,
    packaging_container: kondisiIs(form, 'Wadah/Kemasan') ? 'with_goods' : null,
    bulk_unit:         kondisiIs(form, 'Curah') ? 'bulk' : null,
    used_condition:    kondisiIs(form, 'Barang bekas') ? 'used' : null,
    waste_scrap:       kondisiIs(form, 'Sisa/Skrap') ? 'waste_scrap' : null,
    multifunction:     form.ada_komponen_tambahan?.startsWith('Ya') ? 'yes' : null,
    power_source:      form.cara_kerja?.join(', ') || null,
    supporting_documents: form.spesifikasi    || null,
  }
}

const kondisiIs = (form, label) => (form.kondisi_impor || '').startsWith(label)

/** Only real assembly states; part/set/mixture/bulk options are mapped to their own facts, not "complete". */
function mapKondisi(kondisi) {
  if (!kondisi) return null
  if (kondisi.includes('CKD')) return 'CKD'
  if (kondisi.includes('SKD')) return 'SKD'
  if (kondisi.startsWith('Belum selesai')) return 'unfinished'
  if (kondisi.startsWith('Belum lengkap')) return 'incomplete'
  if (kondisi.startsWith('Lengkap')) return 'complete'
  return null
}

/** Start a classification from the form. */
export function classifyWithBackend(form) {
  return runClassification('/api/classification/start', mapFormToFacts(form))
}

/** Answer clarification questions; the backend merges them into the stored case facts. */
export function submitAnswers(caseId, answers) {
  return runClassification(`/api/classification/${caseId}/facts`, answers)
}

async function runClassification(path, facts) {
  const data = await apiFetch(path, {
    method: 'POST',
    body: JSON.stringify({ facts }),
  })

  if (data.status === 'NEED_CLARIFICATION') {
    return {
      status:         'NEED_CLARIFICATION',
      caseId:         data.caseId,
      message:        data.message,
      questions:      data.questions || [],
      candidateCodes: data.candidateCodes || [],
    }
  }
  if (data.status === 'ERROR') throw new Error(data.message || 'Klasifikasi gagal divalidasi.')

  // Reasoning chain is optional for display; a failure here must not hide the result.
  const reasoningChain = data.caseId
    ? await getReasoning(data.caseId).catch(() => [])
    : []
  return toResult({ ...data, reasoningChain })
}

/** Shared ResultPanel shape for a fresh classification and a case reopened from history. */
function toResult(d) {
  const expert = d.status === 'NEED_EXPERT_REVIEW'
  return {
    status:     d.status,
    hs_code:    d.finalCode,
    uraian:     d.finalDescription,
    confidence: mapConfidence(d.confidence),
    confidenceScore:  d.confidenceScore ?? null,
    confidenceDetail: d.confidenceDetail ?? null,
    perlu_expert_review:  expert,
    alasan_expert_review: expert ? (d.message || 'Hasil berisiko tinggi, butuh review ahli kepabeanan.') : null,
    candidateCodes:  d.candidateCodes || [],
    caseId:          d.caseId,
    tariffs:         d.tariffs,
    reasoningChain:  d.reasoningChain || [],
    eliminatedCount: d.eliminatedCount,
    corrections:     d.corrections || [],
    facts:           d.facts,
  }
}

// Case status is stored as an enum name; the live API speaks SCREAMING_SNAKE.
const STATUS_API = { Determined: 'DETERMINED', NeedClarification: 'NEED_CLARIFICATION',
  NeedExpertReview: 'NEED_EXPERT_REVIEW', Rejected: 'REJECTED' }

// ─── History (Riwayat) ────────────────────────────────────────────────────────

export function listCases({ status, q, from, to, page = 1, pageSize = 20 } = {}) {
  const p = new URLSearchParams({ page, pageSize })
  if (status) p.set('status', status)
  if (q) p.set('q', q)
  if (from) p.set('from', from)
  if (to) p.set('to', to)
  return apiFetch(`/api/classification/cases?${p}`)
}

/** Reopen a stored case in the same shape as a live result (tariffs only exist with a final code). */
export async function loadCase(caseId) {
  const [c, reasoningChain] = await Promise.all([
    apiFetch(`/api/classification/${caseId}`),
    getReasoning(caseId).catch(() => []),
  ])
  const tariffs = c.finalCode ? await apiFetch(`/api/classification/${caseId}/tariffs`).catch(() => null) : null
  return toResult({ ...c, caseId: c.id, status: STATUS_API[c.status] || c.status, reasoningChain, tariffs })
}

export function getReasoning(caseId) {
  return apiFetch(`/api/classification/${caseId}/reasoning`, { silent: true })
}

// ─── Expert review ────────────────────────────────────────────────────────────

const post = (path, body) => apiFetch(path, { method: 'POST', body: JSON.stringify(body) })

export const approveCase   = (caseId, code, reason) => post(`/api/review/${caseId}/approve`, { code, reason })
export const rejectCase    = (caseId, reason)       => post(`/api/review/${caseId}/reject`, { reason })
export const requestReview = (caseId, reason)       => post(`/api/classification/${caseId}/request-review`, { reason })

// ─── Export ───────────────────────────────────────────────────────────────────

/** Guest versions: same flow, but the API returns only a 4-digit heading (`hs_code`) and no tariffs, confidence or reasoning. */
export const guestClassify = (form) => runGuest('/api/guest/classification/start', mapFormToFacts(form))
export const guestSubmitAnswers = (caseId, answers) => runGuest(`/api/guest/classification/${caseId}/facts`, answers)
export const getGuestQuota = () => apiFetch('/api/guest/classification/quota', { headers: guestHeaders() })

async function runGuest(path, facts) {
  const d = await apiFetch(path, { method: 'POST', headers: guestHeaders(), body: JSON.stringify({ facts }) })
  if (d.status === 'NEED_CLARIFICATION') {
    return { status: d.status, caseId: d.caseId, message: null, questions: d.questions || [], candidateCodes: d.candidateHeadings || [] }
  }
  if (d.status === 'ERROR') throw new Error(d.message || 'Klasifikasi gagal.')
  return { status: d.status, guest: true, hs_code: d.heading || null, alasan_expert_review: d.message || null, candidateCodes: [] }
}

/** Today's classification quota of the signed-in user: `{ limit, used, remaining, resetAt }`; `limit` 0 = unlimited. */
export const getQuota = () => apiFetch('/api/classification/quota')

/** Report of one case. `format`: json | docx | pdf. Always resolves to a Blob (apiFetch parses JSON bodies itself). */
export async function exportCase(caseId, format) {
  const r = await apiFetch(`/api/classification/${caseId}/export?format=${encodeURIComponent(format)}`, { method: 'POST' })
  return r instanceof Blob ? r : new Blob([JSON.stringify(r, null, 2)], { type: 'application/json' })
}

/** Official BTKI line for a code, or null when it does not exist in the active version. */
export const lookupCode = (code) =>
  apiFetch(`/api/btki/${encodeURIComponent(code)}`, { silent: true }).catch(() => null)

// ─── BTKI search ──────────────────────────────────────────────────────────────

export function searchBtki(query, limit = 10) {
  return apiFetch(`/api/btki/search?q=${encodeURIComponent(query)}&limit=${limit}`)
}

export function getBtkiStats() {
  return apiFetch('/api/btki/stats')
}

// ─── Helpers ──────────────────────────────────────────────────────────────────

function mapConfidence(c) {
  const upper = (c || '').toUpperCase()
  if (upper === 'HIGH')   return 'TINGGI'
  if (upper === 'MEDIUM') return 'SEDANG'
  return 'RENDAH'
}

// ─── User & role management (Admin) ───────────────────────────────────────────

const send = (method, path, body) => apiFetch(path, { method, ...(body === undefined ? {} : { body: JSON.stringify(body) }) })

export function listUsers({ search, role, isActive, page = 1, pageSize = 20 } = {}) {
  const p = new URLSearchParams({ page, pageSize })
  if (search) p.set('search', search)
  if (role) p.set('role', role)
  if (isActive !== undefined && isActive !== '') p.set('isActive', isActive)
  return apiFetch(`/api/admin/users?${p}`)
}
export const createUser = (email, password, role) => send('POST', '/api/admin/users', { email, password, role })
export const updateUser = (id, changes) => send('PUT', `/api/admin/users/${id}`, changes)
export const deleteUser = (id) => send('DELETE', `/api/admin/users/${id}`)
export const resetUserPassword = (id, newPassword) => send('POST', `/api/admin/users/${id}/reset-password`, { newPassword })

export const listRoles = () => apiFetch('/api/admin/roles')
export const createRole = (name, description) => send('POST', '/api/admin/roles', { name, description })
export const updateRole = (id, changes) => send('PUT', `/api/admin/roles/${id}`, changes)
export const deleteRole = (id) => send('DELETE', `/api/admin/roles/${id}`)

// ─── AI status (Admin) ────────────────────────────────────────────────────────
// Additive. GET status only reads the last result held by the server; POST check makes one small request to the AI.

/** Last connection check from server memory (does not call the AI). */
export const getAiStatus = () => apiFetch('/api/admin/ai/status')

/** Runtime AI provider settings (API key is always masked, never returned plaintext). */
export const getAiConfig = (provider) =>
  apiFetch(provider ? `/api/admin/ai/config?provider=${encodeURIComponent(provider)}` : '/api/admin/ai/config')
export const saveAiConfig = (cfg) =>
  apiFetch('/api/admin/ai/config', { method: 'PUT', body: JSON.stringify(cfg) })
export const resetAiConfig = () =>
  apiFetch('/api/admin/ai/config/reset', { method: 'POST' })

/** One small live request to the AI. The server allows at most one real check per ~10 s and otherwise returns the cached result (`dariCache`). */
export const checkAiConnection = () => apiFetch('/api/admin/ai/check', { method: 'POST' })

/** Totals for today / 7 days / 30 days / all time plus the last `days` days one by one. */
export const getAiUsage = (days = 7) => apiFetch(`/api/admin/ai/usage?days=${days}`)

/** Newest-first request history. `status`: Success | Failed. `kind`: TermSuggest | HealthCheck | TariffEstimate. `from`/`to`: yyyy-MM-dd. */
/** Switch for the AI estimate of PPN, PPh 22 and FTA scheme names: `{ aktif, jumlahTersimpan }`. */
export const getTariffEstimate = () => apiFetch('/api/admin/ai/tariff-estimate')
export const setTariffEstimate = (aktif) =>
  apiFetch('/api/admin/ai/tariff-estimate', { method: 'PUT', body: JSON.stringify({ aktif }) })
/** Deletes every stored estimate; the next lookup of a code asks the AI again. Returns `{ dihapus }`. */
export const clearTariffEstimateCache = () => apiFetch('/api/admin/ai/tariff-estimate/cache', { method: 'DELETE' })
export function listAiRequests({ status, kind, from, to, page = 1, pageSize = 20 } = {}) {
  const p = new URLSearchParams({ page, pageSize })
  if (status) p.set('status', status)
  if (kind) p.set('kind', kind)
  if (from) p.set('from', from)
  if (to) p.set('to', to)
  return apiFetch(`/api/admin/ai/requests?${p}`)
}
