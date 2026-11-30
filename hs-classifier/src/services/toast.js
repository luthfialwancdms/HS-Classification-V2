export const TOAST_EVENT = 'hs:toast'

export function notifyError(message) {
  if (!message) return
  dispatchEvent(new CustomEvent(TOAST_EVENT, { detail: { type: 'danger', message } }))
}

export function notifySuccess(message) {
  if (!message) return
  dispatchEvent(new CustomEvent(TOAST_EVENT, { detail: { type: 'success', message } }))
}
