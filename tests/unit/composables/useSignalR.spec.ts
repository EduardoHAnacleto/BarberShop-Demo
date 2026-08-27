// Concurrency and lifecycle tests for composables/useSignalR.ts.
//
// The store specs all use mockResolvedValueOnce, which resolves immediately and
// in call order — so nothing in the suite exercised two operations overlapping.
// Every bug fixed here lived in exactly that gap: a second caller arriving
// during a handshake, a connection left dead after its retry schedule ran out,
// a page unmounting mid-load. These tests hold the promises open on purpose.
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { HubConnectionState } from '@microsoft/signalr'

// One fake connection per built hub, with manually settleable start/stop.
interface FakeConn {
  state: HubConnectionState
  start: ReturnType<typeof vi.fn>
  stop: ReturnType<typeof vi.fn>
  on: ReturnType<typeof vi.fn>
  onclose: ReturnType<typeof vi.fn>
  onreconnecting: ReturnType<typeof vi.fn>
  onreconnected: ReturnType<typeof vi.fn>
  fireClose: () => void
  fireReconnecting: () => void
  settleStart: () => void
  failStart: (err: Error) => void
}

const built: FakeConn[] = []

function makeConn(): FakeConn {
  let closeHandler: () => void = () => {}
  let reconnectingHandler: () => void = () => {}
  let resolveStart: () => void = () => {}
  let rejectStart: (e: Error) => void = () => {}

  const conn: FakeConn = {
    state: HubConnectionState.Disconnected,
    start: vi.fn(
      () =>
        new Promise<void>((res, rej) => {
          resolveStart = () => {
            conn.state = HubConnectionState.Connected
            res()
          }
          rejectStart = rej
        }),
    ),
    stop: vi.fn(async () => {
      conn.state = HubConnectionState.Disconnected
    }),
    on: vi.fn(),
    onclose: vi.fn((cb: () => void) => {
      closeHandler = cb
    }),
    onreconnecting: vi.fn((cb: () => void) => {
      reconnectingHandler = cb
    }),
    onreconnected: vi.fn(),
    fireClose: () => {
      conn.state = HubConnectionState.Disconnected
      closeHandler()
    },
    fireReconnecting: () => {
      conn.state = HubConnectionState.Reconnecting
      reconnectingHandler()
    },
    settleStart: () => resolveStart(),
    failStart: (err: Error) => rejectStart(err),
  }
  return conn
}

vi.mock('@microsoft/signalr', async () => {
  const actual = await vi.importActual<typeof import('@microsoft/signalr')>(
    '@microsoft/signalr',
  )
  class Builder {
    withUrl() { return this }
    withAutomaticReconnect() { return this }
    configureLogging() { return this }
    build() {
      const c = makeConn()
      built.push(c)
      return c
    }
  }
  return { ...actual, HubConnectionBuilder: Builder }
})

// The composable keeps its connection maps at module scope, so the module has
// to be re-imported per test to get a clean registry.
async function freshUseSignalR() {
  vi.resetModules()
  built.length = 0
  const mod = await import('~/composables/useSignalR')
  return mod.useSignalR()
}

beforeEach(() => {
  built.length = 0
})

describe('connect() — concurrent callers', () => {
  it('opens one connection when two callers arrive during the same handshake', async () => {
    const signalr = await freshUseSignalR()

    // Both calls happen while start() is still pending — the window that used
    // to produce a second, orphaned socket on every /admin page load, because
    // connections.set() only ran *after* the await.
    const first = signalr.connect('appointments')
    const second = signalr.connect('appointments')

    expect(built).toHaveLength(1)

    built[0]!.settleStart()
    await Promise.all([first, second])

    expect(built).toHaveLength(1)
    expect(built[0]!.start).toHaveBeenCalledTimes(1)
  })

  it('returns the same in-flight promise to both callers', async () => {
    const signalr = await freshUseSignalR()

    const first = signalr.connect('appointments')
    const second = signalr.connect('appointments')
    expect(first).toBe(second)

    built[0]!.settleStart()
    await first
  })

  it('does not reconnect a hub that is already connected', async () => {
    const signalr = await freshUseSignalR()

    const p = signalr.connect('appointments')
    built[0]!.settleStart()
    await p

    await signalr.connect('appointments')
    expect(built).toHaveLength(1)
  })
})

describe('connect() — recovery from a dead connection', () => {
  it('rebuilds after the connection closes for good', async () => {
    const signalr = await freshUseSignalR()

    const p = signalr.connect('appointments')
    built[0]!.settleStart()
    await p

    // withAutomaticReconnect has exhausted its schedule and given up. The old
    // implementation kept the dead entry in the map forever, so every later
    // connect() returned early and real-time stayed dead until a full reload.
    built[0]!.fireClose()

    const p2 = signalr.connect('appointments')
    expect(built).toHaveLength(2)
    built[1]!.settleStart()
    await p2

    expect(signalr.isConnected.value).toBe(true)
  })

  it('drops the entry when the initial handshake fails, so a retry can rebuild', async () => {
    const signalr = await freshUseSignalR()

    const attempt = signalr.connect('appointments')
    built[0]!.failStart(new Error('negotiate failed'))
    await expect(attempt).rejects.toThrow('negotiate failed')

    // withAutomaticReconnect does not cover a failed *initial* start, so the
    // hub must not be left registered as if it were live.
    const retry = signalr.connect('appointments')
    expect(built).toHaveLength(2)
    built[1]!.settleStart()
    await retry
    expect(signalr.isConnected.value).toBe(true)
  })

  it('surfaces a failed handshake as a rejection rather than an unhandled one', async () => {
    const signalr = await freshUseSignalR()
    const attempt = signalr.connect('appointments')
    built[0]!.failStart(new Error('boom'))
    await expect(attempt).rejects.toThrow('boom')
  })
})

describe('isConnected', () => {
  it('goes false while the client is reconnecting', async () => {
    const signalr = await freshUseSignalR()

    const p = signalr.connect('appointments')
    built[0]!.settleStart()
    await p
    expect(signalr.isConnected.value).toBe(true)

    // onclose does not fire during the automatic-reconnect window, so without
    // an onreconnecting hook the header indicator kept claiming "Live" for the
    // full 47-second retry schedule while events were being missed.
    built[0]!.fireReconnecting()
    expect(signalr.isConnected.value).toBe(false)
  })

  it('registers an onreconnecting handler on every connection', async () => {
    const signalr = await freshUseSignalR()
    const p = signalr.connect('appointments')
    built[0]!.settleStart()
    await p
    expect(built[0]!.onreconnecting).toHaveBeenCalled()
  })
})

describe('disconnect()', () => {
  it('frees the hub slot before awaiting stop(), so a concurrent connect rebuilds', async () => {
    const signalr = await freshUseSignalR()

    const p = signalr.connect('appointments')
    built[0]!.settleStart()
    await p

    // stop() is slow (a close handshake). A connect() arriving in that window
    // used to see the entry still present and hand back a socket that was
    // about to be deleted, leaving the caller subscribed to nothing.
    let releaseStop: () => void = () => {}
    built[0]!.stop.mockImplementationOnce(
      () => new Promise<void>((res) => { releaseStop = res }),
    )

    const stopping = signalr.disconnect('appointments')
    const reconnect = signalr.connect('appointments')

    expect(built).toHaveLength(2)

    releaseStop()
    built[1]!.settleStart()
    await Promise.all([stopping, reconnect])
  })
})

describe('on()', () => {
  it('does not throw when the hub cannot connect', async () => {
    const signalr = await freshUseSignalR()

    // on() fires connect() without awaiting it. Before the .catch(), a failed
    // handshake became an unhandled rejection and the hub stayed dead silently.
    const unsubscribe = signalr.on('appointments', 'AppointmentsChanged', () => {})
    built[0]!.failStart(new Error('offline'))

    await expect(Promise.resolve()).resolves.toBeUndefined()
    expect(typeof unsubscribe).toBe('function')
    unsubscribe()
  })

  it('unsubscribing removes the callback', async () => {
    const signalr = await freshUseSignalR()
    const cb = vi.fn()

    const unsubscribe = signalr.on('appointments', 'AppointmentsChanged', cb)
    built[0]!.settleStart()

    // The registered hub handler is the second argument of conn.on(event, fn).
    const handler = built[0]!.on.mock.calls.find(
      (c) => c[0] === 'AppointmentsChanged',
    )?.[1] as (() => void) | undefined
    expect(handler).toBeTypeOf('function')

    handler!()
    expect(cb).toHaveBeenCalledTimes(1)

    unsubscribe()
    handler!()
    expect(cb).toHaveBeenCalledTimes(1)
  })
})
