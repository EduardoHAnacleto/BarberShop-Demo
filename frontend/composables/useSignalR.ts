// SignalR composable. Manages WebSocket hub connections for all eight real-time
// hubs the API exposes. Supports auto-reconnect, typed event shortcuts, and
// a reactive isConnected flag. See sprint plan S1.4 for the full spec.
import {
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
} from '@microsoft/signalr'
import type { HubConnection } from '@microsoft/signalr'

// Union type of all hub identifiers used in the application.
type HubName =
  | 'appointments'
  | 'workers'
  | 'customers'
  | 'services'
  | 'users'
  | 'reviews'
  | 'schedule'
  | 'workerSchedules'

// Maps each hub name to its WebSocket endpoint path on the API.
const HUB_ROUTES: Record<HubName, string> = {
  appointments: '/appointmentsHub',
  workers: '/workersHub',
  customers: '/customersHub',
  services: '/servicesHub',
  users: '/usersHub',
  reviews: '/reviewsHub',
  schedule: '/scheduleHub',
  workerSchedules: '/workerSchedulesHub',
}

// Events emitted by each hub; the client subscribes to these to trigger
// store refreshes when the server pushes a change notification.
const HUB_EVENTS: Record<HubName, string[]> = {
  appointments: ['AppointmentsChanged'],
  workers: ['WorkersChanged'],
  customers: ['CustomersChanged'],
  services: ['ServicesChanged'],
  users: ['UsersChanged'],
  reviews: ['ReviewsChanged'],
  schedule: ['ScheduleChanged'],
  workerSchedules: ['WorkerSchedulesChanged'],
}

// Module-level maps — one entry per active hub connection.
const connections = new Map<HubName, HubConnection>()

// In-flight handshakes, keyed by hub. A connection is only added to
// `connections` once it exists, but building and starting it is asynchronous:
// without this map, two callers arriving during the same handshake window both
// passed the "already connected?" check and opened a second socket. The loser
// of the race was orphaned — still open, still firing every registered
// callback, and invisible to disconnectAll() because the map only held one
// entry per hub. On /admin that happened on every single page load.
const pending = new Map<HubName, Promise<void>>()

// Backoff timers for hubs whose handshake failed outright.
const retryTimers = new Map<HubName, ReturnType<typeof setTimeout>>()

// How long to wait before retrying a hub that failed to connect.
const RETRY_DELAY_MS = 15_000

// Connections closed on purpose, by disconnect(). Their close is not a drop,
// so it must not schedule a retry. A WeakSet, so a stopped connection is not
// kept alive by being remembered here.
const stoppedOnPurpose = new WeakSet<HubConnection>()

// Stores all registered callbacks keyed by "{hub}:{event}" so they can be
// cleaned up individually when a caller unsubscribes.
const listeners = new Map<string, Set<() => void>>()

// Reactive flag; true when at least one hub is in the Connected state.
const isConnectedRef = ref(false)

// Updates isConnected by checking whether any hub is currently connected.
function refreshConnectedState(): void {
  isConnectedRef.value = [...connections.values()].some(
    (c) => c.state === HubConnectionState.Connected,
  )
}

// A connection still worth reusing: anything that is up, coming up, or coming
// back. A Disconnected entry is dead weight — withAutomaticReconnect does not
// re-arm itself once its retry schedule is exhausted, so it must be discarded
// and rebuilt rather than handed back to the caller.
function isLive(conn: HubConnection | undefined): conn is HubConnection {
  return (
    !!conn
    && (conn.state === HubConnectionState.Connected
      || conn.state === HubConnectionState.Connecting
      || conn.state === HubConnectionState.Reconnecting)
  )
}

export function useSignalR() {
  const config = useRuntimeConfig()

  // Builds a hub connection with the standard retry schedule and wires the
  // module-level listener registry to its events.
  function buildConnection(hub: HubName): HubConnection {
    // signalrBase lets the hubs live on another origin; empty = apiBase.
    const hubBase = (config.public.signalrBase as string) || (config.public.apiBase as string)
    const url = `${hubBase}${HUB_ROUTES[hub]}`

    const conn = new HubConnectionBuilder()
      .withUrl(url, {
        // Reads the JWT cookie on every reconnect attempt so a fresh token
        // is used after the user re-authenticates.
        accessTokenFactory: () => readTokenCookie(),
      })
      // Retry delays (ms): immediate, 2 s, 5 s, 10 s, 30 s.
      .withAutomaticReconnect([0, 2_000, 5_000, 10_000, 30_000])
      .configureLogging(LogLevel.Warning)
      .build()

    // Register all events for this hub so stored callbacks fire correctly.
    for (const event of HUB_EVENTS[hub]) {
      conn.on(event, () => {
        const key = `${hub}:${event}`
        listeners.get(key)?.forEach((cb) => cb())
      })
    }

    // The reconnect window is not a connected state, and onclose does NOT fire
    // during it. Without this hook the header indicator kept showing "Live"
    // for the full 47 s retry schedule while events were being missed.
    conn.onreconnecting(() => {
      refreshConnectedState()
    })

    // Re-fetch store data after reconnecting so the UI is always up to date.
    conn.onreconnected(() => {
      refreshConnectedState()
      const key = `${hub}:reconnected`
      listeners.get(key)?.forEach((cb) => cb())
    })

    conn.onclose(() => {
      // Drop the dead entry so the next connect() rebuilds instead of handing
      // back a permanently Disconnected socket. Previously the entry stayed in
      // the map forever: once the retry schedule ran out, real-time was dead
      // for the rest of the session and only a full reload recovered it.
      //
      // Only this connection's own entry, though. The close arrives after the
      // close handshake, and by then a page may already have connected the
      // hub again: deleting by hub name evicted that newer connection. It kept
      // running where disconnect() could no longer reach it, a retry built a
      // third one beside it, and every push was delivered twice.
      if (connections.get(hub) === conn) connections.delete(hub)
      refreshConnectedState()
      // A close we asked for is not a drop. Retrying it after logout opened
      // an anonymous socket 15 s later for the listeners still registered.
      if (!stoppedOnPurpose.has(conn)) scheduleRetry(hub)
    })

    return conn
  }

  // Reads the auth cookie without going through useCookie(). Called from
  // callbacks that run outside a Vue effect scope (SignalR's token factory,
  // axios interceptors), where useCookie registers a cookieStore listener and
  // a watcher it can never clean up.
  function readTokenCookie(): string {
    if (import.meta.server || typeof document === 'undefined') return ''
    const match = document.cookie.match(/(?:^|;\s*)bs_token=([^;]*)/)
    return match?.[1] ? decodeURIComponent(match[1]) : ''
  }

  // Whether any page is still listening to this hub.
  function hasListeners(hub: HubName): boolean {
    return [...listeners.entries()].some(
      ([key, set]) => key.startsWith(`${hub}:`) && set.size > 0,
    )
  }

  // Queues one delayed reconnect attempt for a hub that still has listeners.
  function scheduleRetry(hub: HubName): void {
    if (retryTimers.has(hub)) return

    if (!hasListeners(hub)) return

    const timer = setTimeout(() => {
      retryTimers.delete(hub)
      // Checked again when the timer fires, not only when it was set: the
      // page may have unsubscribed, or the user signed out, in the meantime.
      if (!hasListeners(hub)) return
      connect(hub).catch(() => {
        // Still down. onclose (or the catch in connect) queues the next try.
        scheduleRetry(hub)
      })
    }, RETRY_DELAY_MS)

    retryTimers.set(hub, timer)
  }

  // Establishes a connection to the given hub. Idempotent and race-safe: a
  // caller arriving mid-handshake receives the in-flight promise rather than
  // starting a second connection.
  function connect(hub: HubName): Promise<void> {
    const existing = connections.get(hub)
    if (isLive(existing)) return Promise.resolve()

    // A Disconnected leftover cannot be revived — discard it.
    if (existing) connections.delete(hub)

    const inFlight = pending.get(hub)
    if (inFlight) return inFlight

    const attempt = (async () => {
      const conn = buildConnection(hub)
      // Registered before start() so a concurrent caller sees it, and removed
      // again if the handshake fails.
      connections.set(hub, conn)
      try {
        await conn.start()
      } catch (err) {
        // Its own entry only, as in onclose.
        if (connections.get(hub) === conn) connections.delete(hub)
        throw err
      } finally {
        refreshConnectedState()
      }
    })()
      .finally(() => {
        pending.delete(hub)
      })

    pending.set(hub, attempt)
    return attempt
  }

  // Stops the connection for a single hub and removes it from the map.
  async function disconnect(hub: HubName): Promise<void> {
    const timer = retryTimers.get(hub)
    if (timer) {
      clearTimeout(timer)
      retryTimers.delete(hub)
    }

    const conn = connections.get(hub)
    if (!conn) return

    // Removed from the map *before* awaiting stop(): the close handshake can
    // take hundreds of milliseconds, and a connect() arriving in that window
    // used to see the entry still present, return immediately, and register
    // listeners against a hub that was about to be deleted — leaving the page
    // silently subscribed to nothing.
    connections.delete(hub)
    refreshConnectedState()
    stoppedOnPurpose.add(conn)

    try {
      await conn.stop()
    } catch {
      // Already closing or closed; nothing left to do.
    }
  }

  // Stops all active hub connections. Called in onUnmounted of the admin layout
  // and on logout, so sockets authenticated with a revoked token do not linger.
  async function disconnectAll(): Promise<void> {
    // Pending retries too. Walking the connection map alone missed them: a hub
    // waiting to retry has no entry in it, so its timer fired after logout.
    for (const [hub, timer] of retryTimers) {
      clearTimeout(timer)
      retryTimers.delete(hub)
    }
    await Promise.all([...connections.keys()].map(disconnect))
  }

  // Registers a callback for a specific hub event. Auto-connects the hub if it
  // is not already connected. Returns an unsubscribe function.
  function on(hub: HubName, event: string, callback: () => void): () => void {
    const key = `${hub}:${event}`

    if (!listeners.has(key)) {
      listeners.set(key, new Set())
    }
    listeners.get(key)!.add(callback)

    // Ensure the hub is connected when a listener is added.
    // The rejection must be handled: withAutomaticReconnect only covers drops
    // *after* a successful start, so a failed initial handshake left the hub
    // permanently dead and produced an unhandled rejection on the way out.
    if (!isLive(connections.get(hub))) {
      connect(hub).catch(() => {
        scheduleRetry(hub)
      })
    }

    // Returns a cleanup function the caller can invoke to unsubscribe.
    return () => {
      listeners.get(key)?.delete(callback)
    }
  }

  // Subscribes to a hub's change event AND its reconnect event. The same
  // callback fires for both: store consumers typically want to refetch when
  // the server pushes a change OR when the connection comes back after a
  // drop (data may have changed during the disconnect window).
  function subscribeWithReconnect(
    hub: HubName,
    event: string,
    callback: () => void,
  ): () => void {
    const unsubChange = on(hub, event, callback)
    const unsubReconnect = on(hub, 'reconnected', callback)
    return () => {
      unsubChange()
      unsubReconnect()
    }
  }

  // ── Typed event shortcuts ────────────────────────────────────────────────
  // Each shortcut wires the canonical event name for that hub and auto-fires
  // the callback on reconnect via subscribeWithReconnect.

  const onAppointmentsChanged = (cb: () => void) =>
    subscribeWithReconnect('appointments', 'AppointmentsChanged', cb)

  const onWorkersChanged = (cb: () => void) =>
    subscribeWithReconnect('workers', 'WorkersChanged', cb)

  const onCustomersChanged = (cb: () => void) =>
    subscribeWithReconnect('customers', 'CustomersChanged', cb)

  const onServicesChanged = (cb: () => void) =>
    subscribeWithReconnect('services', 'ServicesChanged', cb)

  const onUsersChanged = (cb: () => void) =>
    subscribeWithReconnect('users', 'UsersChanged', cb)

  const onReviewsChanged = (cb: () => void) =>
    subscribeWithReconnect('reviews', 'ReviewsChanged', cb)

  const onScheduleChanged = (cb: () => void) =>
    subscribeWithReconnect('schedule', 'ScheduleChanged', cb)

  const onWorkerSchedulesChanged = (cb: () => void) =>
    subscribeWithReconnect('workerSchedules', 'WorkerSchedulesChanged', cb)

  return {
    connect,
    disconnect,
    disconnectAll,
    on,
    onAppointmentsChanged,
    onWorkersChanged,
    onCustomersChanged,
    onServicesChanged,
    onUsersChanged,
    onReviewsChanged,
    onScheduleChanged,
    onWorkerSchedulesChanged,
    isConnected: readonly(isConnectedRef),
  }
}
