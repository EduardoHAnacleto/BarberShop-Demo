// Unit tests for stores/schedule.ts.
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { setActivePinia, createPinia } from 'pinia'
import { mockNuxtImport } from '@nuxt/test-utils/runtime'
import { ClosureType } from '~/types'
import type { WorkingHours } from '~/types'

// ── Mocks ─────────────────────────────────────────────────────────────────────

const mockGetSchedule = vi.hoisted(() => vi.fn())
const mockGetClosures = vi.hoisted(() => vi.fn())
const mockUpdateSchedule = vi.hoisted(() => vi.fn())
const mockAddClosure = vi.hoisted(() => vi.fn())
const mockRemoveClosure = vi.hoisted(() => vi.fn())
const mockIsOpen = vi.hoisted(() => vi.fn())
const mockToastSuccess = vi.hoisted(() => vi.fn())
const mockToastError = vi.hoisted(() => vi.fn())
const mockOnScheduleChanged = vi.hoisted(() => vi.fn())

mockNuxtImport('useApi', () => () => ({
  api: {
    schedule: {
      getSchedule: mockGetSchedule,
      getClosures: mockGetClosures,
      updateSchedule: mockUpdateSchedule,
      addClosure: mockAddClosure,
      removeClosure: mockRemoveClosure,
      isOpen: mockIsOpen,
    },
  },
}))

mockNuxtImport('useToast', () => () => ({ success: mockToastSuccess, error: mockToastError }))

mockNuxtImport('useSignalR', () => () => ({
  onScheduleChanged: mockOnScheduleChanged,
}))

const { useScheduleStore } = await import('~/stores/schedule')

beforeEach(() => {
  setActivePinia(createPinia())
  mockGetSchedule.mockReset()
  mockGetClosures.mockReset()
  mockUpdateSchedule.mockReset()
  mockAddClosure.mockReset()
  mockRemoveClosure.mockReset()
  mockIsOpen.mockReset()
  mockToastSuccess.mockReset()
  mockToastError.mockReset()
  mockOnScheduleChanged.mockReset()
})

// ── Tests ─────────────────────────────────────────────────────────────────────

describe('schedule store — fetchSchedule()', () => {
  it('populates schedules from the API', async () => {
    mockGetSchedule.mockResolvedValueOnce([
      { id: 1, dayOfWeek: 1, isOpen: true, openTime: '09:00:00', closeTime: '18:00:00' },
    ])

    const store = useScheduleStore()
    await store.fetchSchedule()

    expect(store.schedules).toHaveLength(1)
    expect(store.schedules[0]!.dayOfWeek).toBe(1)
  })
})

describe('schedule store — fetchClosures()', () => {
  it('populates closures from the API', async () => {
    mockGetClosures.mockResolvedValueOnce([
      {
        id: 7,
        closedFrom: '2026-12-25T00:00:00Z',
        reason: 'Christmas',
        closureType: ClosureType.UntilNextOpening,
      },
    ])

    const store = useScheduleStore()
    await store.fetchClosures()

    expect(store.closures).toHaveLength(1)
    expect(store.closures[0]!.reason).toBe('Christmas')
  })
})

// A promise the test resolves by hand, to hold a request in flight.
function deferred<T>() {
  let resolve!: (v: T) => void
  const promise = new Promise<T>((r) => { resolve = r })
  return { promise, resolve }
}

describe('schedule store — separate load state per list', () => {
  it('keeps a closures failure when the weekly schedule is (re)fetched', async () => {
    mockGetClosures.mockRejectedValueOnce(new Error('closures down'))
    mockGetSchedule.mockResolvedValue([])

    const store = useScheduleStore()
    await Promise.all([store.fetchSchedule(), store.fetchClosures()])
    expect(store.closuresError).toBe('closures down')

    // The bug: fetchSchedule reset the one shared error when it started.
    await store.fetchSchedule()

    expect(store.closuresError).toBe('closures down')
    expect(store.schedulesError).toBeNull()
    expect(store.error).toBe('closures down')
  })

  it('keeps the error on screen while a retry runs, and clears it on success', async () => {
    mockGetClosures.mockRejectedValueOnce(new Error('closures down'))
    const store = useScheduleStore()
    await store.fetchClosures()

    const retry = deferred<WorkingHours[]>()
    mockGetClosures.mockReturnValueOnce(retry.promise)
    const pending = store.fetchClosures()
    expect(store.closuresError).toBe('closures down')
    expect(store.closuresLoading).toBe(true)

    retry.resolve([])
    await pending
    expect(store.closuresError).toBeNull()
    expect(store.closuresLoading).toBe(false)
  })

  it('stays loading until both lists have loaded, whichever finishes first', async () => {
    const schedule = deferred<[]>()
    mockGetSchedule.mockReturnValueOnce(schedule.promise)
    mockGetClosures.mockResolvedValueOnce([])

    const store = useScheduleStore()
    const scheduleDone = store.fetchSchedule()
    await store.fetchClosures()

    // Closures are done, the weekly schedule is not. The shared flag used to
    // be switched off here by whichever request finished first.
    expect(store.closuresLoading).toBe(false)
    expect(store.schedulesLoading).toBe(true)
    expect(store.loading).toBe(true)

    schedule.resolve([])
    await scheduleDone
    expect(store.loading).toBe(false)
  })

  it('ignores an older closures response that resolves after a newer one', async () => {
    const older = deferred<WorkingHours[]>()
    const newer = deferred<WorkingHours[]>()
    mockGetClosures.mockReturnValueOnce(older.promise).mockReturnValueOnce(newer.promise)

    const store = useScheduleStore()
    const first = store.fetchClosures()
    const second = store.fetchClosures()

    newer.resolve([{ id: 2, closedFrom: '2026-12-31T00:00:00', reason: 'New', closureType: ClosureType.UntilNextOpening }])
    await second
    older.resolve([{ id: 1, closedFrom: '2026-12-25T00:00:00', reason: 'Old', closureType: ClosureType.UntilNextOpening }])
    await first

    expect(store.closures.map((c) => c.reason)).toEqual(['New'])
    expect(store.closuresLoading).toBe(false)
  })
})

describe('schedule store — updateSchedule()', () => {
  it('calls toast.success and re-fetches the schedule on success', async () => {
    mockUpdateSchedule.mockResolvedValueOnce(null)
    mockGetSchedule.mockResolvedValueOnce([])

    const store = useScheduleStore()
    const result = await store.updateSchedule(3, { isOpen: false })

    expect(result).toBe(true)
    expect(mockToastSuccess).toHaveBeenCalledWith('Schedule updated')
    expect(mockGetSchedule).toHaveBeenCalled()
  })
})

describe('schedule store — addClosure()', () => {
  it('returns true and re-fetches closures on success', async () => {
    mockAddClosure.mockResolvedValueOnce(null)
    mockGetClosures.mockResolvedValueOnce([])

    const store = useScheduleStore()
    const result = await store.addClosure({ reason: 'Test', closureType: ClosureType.UntilNextOpening })

    expect(result).toBe(true)
    expect(mockToastSuccess).toHaveBeenCalledWith('Closure added')
  })
})

describe('schedule store — removeClosure()', () => {
  it('returns true and re-fetches closures on success', async () => {
    mockRemoveClosure.mockResolvedValueOnce(null)
    mockGetClosures.mockResolvedValueOnce([])

    const store = useScheduleStore()
    const result = await store.removeClosure(5)

    expect(result).toBe(true)
    expect(mockToastSuccess).toHaveBeenCalledWith('Closure removed')
  })
})

describe('schedule store — checkIsOpen()', () => {
  it('returns true when API answers { isOpen: true }', async () => {
    mockIsOpen.mockResolvedValueOnce({ isOpen: true })

    const store = useScheduleStore()
    const result = await store.checkIsOpen('2026-05-14T15:00:00Z')

    expect(result).toBe(true)
  })

  it('returns false when API answers { isOpen: false }', async () => {
    mockIsOpen.mockResolvedValueOnce({ isOpen: false })

    const store = useScheduleStore()
    const result = await store.checkIsOpen('2026-05-14T03:00:00Z')

    expect(result).toBe(false)
  })

  it('returns null (unknown), not false, on API error', async () => {
    // false used to be the "safe default", which the dashboard rendered as
    // "Shop Closed": an outage presented as a definite answer.
    mockIsOpen.mockRejectedValueOnce(new Error('boom'))

    const store = useScheduleStore()
    const result = await store.checkIsOpen('2026-05-14T15:00:00Z')

    expect(result).toBeNull()
  })
})

describe('schedule store — subscribeRealtime()', () => {
  it('registers a callback via onScheduleChanged', () => {
    const unsubscribe = vi.fn()
    mockOnScheduleChanged.mockReturnValue(unsubscribe)

    const store = useScheduleStore()
    const result = store.subscribeRealtime()

    expect(mockOnScheduleChanged).toHaveBeenCalledTimes(1)
    expect(result).toBe(unsubscribe)
  })

  it('re-fetches both the weekly schedule and closures when the hub fires', async () => {
    mockOnScheduleChanged.mockReturnValue(vi.fn())
    mockGetSchedule.mockResolvedValue([])
    mockGetClosures.mockResolvedValue([])

    const store = useScheduleStore()
    store.subscribeRealtime()

    const callback = mockOnScheduleChanged.mock.calls[0]?.[0] as () => void
    expect(callback).toBeTypeOf('function')
    callback()

    expect(mockGetSchedule).toHaveBeenCalled()
    expect(mockGetClosures).toHaveBeenCalled()
  })
})
