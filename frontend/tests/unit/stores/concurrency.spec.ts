// Concurrency tests for the Pinia stores.
//
// The nine existing store specs all drive their mocks with mockResolvedValueOnce,
// which settles immediately and in call order — so nothing in the suite ever
// modelled two operations overlapping, which is exactly where the bugs were.
// These hold promises open deliberately.
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { setActivePinia, createPinia } from 'pinia'
import { mockNuxtImport } from '@nuxt/test-utils/runtime'
import type { WorkerSchedule } from '~/types'

const mockGetByWorker = vi.hoisted(() => vi.fn())
const mockUpsert = vi.hoisted(() => vi.fn())
const mockDelay = vi.hoisted(() => vi.fn())
const mockToastError = vi.hoisted(() => vi.fn())
const mockToastSuccess = vi.hoisted(() => vi.fn())

mockNuxtImport('useApi', () => {
  return () => ({
    api: {
      workerSchedule: { getByWorker: mockGetByWorker, upsert: mockUpsert, remove: vi.fn() },
      appointments: { delay: mockDelay, all: vi.fn().mockResolvedValue([]) },
    },
  })
})

mockNuxtImport('useToast', () => {
  return () => ({
    success: mockToastSuccess,
    error: mockToastError,
    warning: vi.fn(),
    info: vi.fn(),
    add: vi.fn(),
    remove: vi.fn(),
    toasts: { value: [] },
  })
})

mockNuxtImport('useSignalR', () => {
  return () => ({
    onWorkerSchedulesChanged: vi.fn(() => vi.fn()),
    onAppointmentsChanged: vi.fn(() => vi.fn()),
  })
})

const { useWorkerScheduleStore } = await import('~/stores/workerSchedule')
const { useAppointmentsStore } = await import('~/stores/appointments')

const row = (workerId: number): WorkerSchedule =>
  ({ id: workerId, workerId, dayOfWeek: 1, isOpen: true } as WorkerSchedule)

beforeEach(() => {
  setActivePinia(createPinia())
  vi.clearAllMocks()
})

describe('workerSchedule store — overlapping fetches', () => {
  it('ignores a slow response for a worker the admin has already switched away from', async () => {
    let resolveFirst!: (v: WorkerSchedule[]) => void
    mockGetByWorker
      .mockImplementationOnce(() => new Promise((r) => { resolveFirst = r }))
      .mockResolvedValueOnce([row(2)])

    const store = useWorkerScheduleStore()

    const first = store.fetchByWorker(1)
    await store.fetchByWorker(2)

    // Worker 1's response lands last. Before the request guard it overwrote
    // worker 2's rows while the header still read "worker 2" — and saving from
    // that screen wrote one barber's hours onto the other's record.
    resolveFirst([row(1)])
    await first

    expect(store.overrides).toHaveLength(1)
    expect(store.overrides[0]!.workerId).toBe(2)
  })

  it('clears the previous worker rows immediately, so stale data is never shown as fresh', async () => {
    mockGetByWorker.mockResolvedValueOnce([row(1)])
    const store = useWorkerScheduleStore()
    await store.fetchByWorker(1)
    expect(store.overrides).toHaveLength(1)

    // Second fetch left pending on purpose: this is the window the operator
    // sees, and it used to still contain worker 1's hours.
    mockGetByWorker.mockImplementationOnce(() => new Promise(() => {}))
    void store.fetchByWorker(2)

    expect(store.overrides).toHaveLength(0)
    expect(store.loading).toBe(true)
  })

  it('keeps loading true while the newest request is still in flight', async () => {
    let resolveFirst!: (v: WorkerSchedule[]) => void
    mockGetByWorker
      .mockImplementationOnce(() => new Promise((r) => { resolveFirst = r }))
      .mockImplementationOnce(() => new Promise(() => {}))

    const store = useWorkerScheduleStore()
    const first = store.fetchByWorker(1)
    void store.fetchByWorker(2)

    // The stale request finishing must not clear the spinner belonging to the
    // request that is still running.
    resolveFirst([row(1)])
    await first

    expect(store.loading).toBe(true)
  })

  it('does not display another worker rows when saving triggers its own refetch', async () => {
    mockGetByWorker.mockResolvedValueOnce([row(2)])
    const store = useWorkerScheduleStore()
    await store.fetchByWorker(2)
    expect(store.overrides[0]!.workerId).toBe(2)

    mockUpsert.mockResolvedValueOnce({})
    mockGetByWorker.mockResolvedValueOnce([row(1)])

    // upsert() refetches internally. That refetch used to go through
    // fetchByWorker, which reassigns the "currently selected worker" — so
    // saving worker 1 while worker 2 was on screen both replaced the visible
    // rows and made every later realtime push reload worker 1 instead.
    await store.upsert(1, 1, { dayOfWeek: 1, isOpen: true })

    expect(store.overrides[0]!.workerId).toBe(2)
  })
})

describe('appointments store — delayMany input validation', () => {
  it.each([
    ['an emptied field', '' as unknown as number],
    ['a negative value', -30],
    ['a value past 24 hours', 1440],
    ['a fractional value', 5.5],
    ['zero', 0],
  ])('refuses %s without calling the API', async (_label, minutes) => {
    const store = useAppointmentsStore()
    const ok = await store.delayMany([1, 2, 3], minutes)

    // The emptied-field case is the one that mattered most: `'' / 60` is 0, so
    // the old code sent "00:00:00", the API accepted it, and the operator was
    // told "Delayed 3 appointment(s) by  min" — believing three customers had
    // been moved when none had.
    expect(ok).toBe(false)
    expect(mockDelay).not.toHaveBeenCalled()
    expect(mockToastError).toHaveBeenCalled()
  })

  it('accepts a valid amount and formats it as a TimeSpan', async () => {
    mockDelay.mockResolvedValueOnce({})
    const store = useAppointmentsStore()

    const ok = await store.delayMany([1], 90)

    expect(ok).toBe(true)
    expect(mockDelay).toHaveBeenCalledWith([1], '01:30:00')
  })

  it('does nothing when the selection is empty', async () => {
    const store = useAppointmentsStore()
    expect(await store.delayMany([], 30)).toBe(false)
    expect(mockDelay).not.toHaveBeenCalled()
  })
})
