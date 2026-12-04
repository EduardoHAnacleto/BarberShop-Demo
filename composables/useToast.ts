// Toast notification composable. Maintains a shared array of active toasts
// and exposes helpers to add/remove them by type.
// See sprint plan S1.4 for the full spec.
import type { Toast } from '~/types'

// Monotonic counter used when crypto.randomUUID is unavailable.
let _fallbackSeq = 0

// Generates a toast id.
//
// crypto.randomUUID only exists in a secure context (HTTPS or localhost), and
// this product is plausibly served over plain HTTP on a LAN — the Dockerfile
// exposes 0.0.0.0:3000 and the cookie helper explicitly turns off `secure`
// outside production. There, the bare call threw TypeError. That mattered far
// more than it looks: nearly every toast.error() sits inside a catch block, so
// the TypeError replaced the original error and escaped as an unhandled
// rejection — the user pressed a button, nothing happened, no message
// appeared, and the real reason was destroyed on the way out.
function toastId(): string {
  const uuid = globalThis.crypto?.randomUUID?.()
  return uuid ?? `toast-${Date.now()}-${++_fallbackSeq}`
}

// Pending auto-dismissals, keyed by toast id, so a manual remove() can cancel
// them.
//
// Module-level on purpose: the toast that ToastContainer dismisses was almost
// always added by some other component's useToast(), and each call used to get
// a map of its own — so the container's remove() looked in an empty map and
// the timer it should have cancelled ran on regardless. Unlike the toast list
// below this holds no user data, and it is only ever written in the browser
// (add() returns early on the server), so sharing it cannot leak anything
// between visitors.
const timers = new Map<string, ReturnType<typeof setTimeout>>()

export function useToast() {
  // Per-request on the server, shared singleton in the browser.
  //
  // This was a module-level ref, with a comment explaining that it kept the
  // list "outside Nuxt's per-request context". That reasoning holds for a
  // browser tab, which has one user — but the module is evaluated once per
  // Nitro *process*, which serves every user concurrently. Nothing pushed a
  // toast during SSR today, so it was armed rather than firing; the day
  // someone added a toast.error() to a useAsyncData catch, one visitor's error
  // message would have been delivered in another visitor's payload.
  const toasts = useState<Toast[]>('toasts', () => [])

  // Appends a new toast and schedules its auto-removal after `duration` ms.
  function add(toast: Omit<Toast, 'id'>): void {
    // A toast is a UI affordance; there is nobody to show it to during SSR,
    // and queueing one would leave a timer holding the Nitro event loop.
    if (import.meta.server) return

    const id = toastId()
    toasts.value = [...toasts.value, { ...toast, id }]

    // Remove the toast automatically after the configured duration.
    timers.set(id, setTimeout(() => remove(id), toast.duration ?? 4_000))
  }

  // Removes the toast with the given ID from the list.
  function remove(id: string): void {
    const timer = timers.get(id)
    if (timer) {
      // Without this, dismissing a toast by hand left its timer pending for up
      // to six seconds, holding the closure and running a pointless filter.
      clearTimeout(timer)
      timers.delete(id)
    }
    toasts.value = toasts.value.filter((t) => t.id !== id)
  }

  // Convenience method for success notifications (green).
  function success(message: string, duration?: number): void {
    add({ type: 'success', message, duration })
  }

  // Convenience method for error notifications (red). Default duration is
  // longer than the others so the user has time to read longer error messages.
  function error(message: string, duration?: number): void {
    add({ type: 'error', message, duration: duration ?? 6_000 })
  }

  // Convenience method for warning notifications (yellow).
  function warning(message: string, duration?: number): void {
    add({ type: 'warning', message, duration })
  }

  // Convenience method for informational notifications (blue).
  function info(message: string, duration?: number): void {
    add({ type: 'info', message, duration })
  }

  return {
    // Expose as readonly so components cannot mutate the list directly.
    toasts: readonly(toasts),
    add,
    remove,
    success,
    error,
    warning,
    info,
  }
}
