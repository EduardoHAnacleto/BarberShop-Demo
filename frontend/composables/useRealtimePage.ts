// Binds a real-time subscription to the lifetime of the calling component.
//
// Replaces the pattern that had been copy-pasted into eight pages:
//
//   let unsubscribe: (() => void) | null = null
//   onMounted(async () => {
//     await Promise.all([ ...fetches... ])
//     unsubscribe = store.subscribeRealtime()
//   })
//   onUnmounted(() => { unsubscribe?.() })
//
// The bug in that shape is subtle. onUnmounted is registered correctly, but if
// the component unmounts while the awaited fetches are still in flight, it runs
// while `unsubscribe` is still null — and the assignment then happens *after*,
// registering a callback into the module-level listener registry that nothing
// can ever remove. Navigating away from a slow-loading admin page ten times
// left ten dead subscriptions, each firing a full refetch on every server push
// for the rest of the session.
//
// Subscribing synchronously during setup removes the window entirely: there is
// no await between registering the listener and registering its cleanup.

export function useRealtimePage(subscribe: () => () => void): void {
  // Hubs are a browser concern; nothing to wire during SSR.
  if (!import.meta.client) return

  const unsubscribe = subscribe()
  onScopeDispose(unsubscribe)
}
