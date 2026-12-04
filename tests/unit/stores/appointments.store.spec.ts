// Unit tests for stores/appointments.ts.
// Mocks useApi, useToast, and useSignalR to isolate store logic.
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { NOT_A_LIST_MESSAGE } from '~/utils/expectList'
import { setActivePinia, createPinia } from 'pinia'
import { mockNuxtImport } from '@nuxt/test-utils/runtime'
import { AppointmentStatus } from '~/types'
import type { Appointment } from '~/types'

// ── Helpers ───────────────────────────────────────────────────────────────────

// Builds a minimal Appointment fixture for tests.
function makeAppointment(overrides: Partial<Appointment> = {}): Appointment {
  return {
    id: 1,
    workerId: 1,
    workerName: 'John',
    customerId: 1,
    customerName: 'Alice',
    serviceId: 1,
    serviceName: 'Haircut',
    scheduledFor: new Date().toISOString(),
    status: AppointmentStatus.Scheduled,
    extraDetails: '',
    createdAt: new Date().toISOString(),
    ...overrides,
  }
}

// ── Mocks ─────────────────────────────────────────────────────────────────────

// Hoisted so the factory can reference them.
const mockApiAll = vi.hoisted(() => vi.fn())
const mockApiCreate = vi.hoisted(() => vi.fn())
const mockApiUpdate = vi.hoisted(() => vi.fn())
const mockApiDelete = vi.hoisted(() => vi.fn())
const mockApiDelay = vi.hoisted(() => vi.fn())
const mockApiCancel = vi.hoisted(() => vi.fn())
const mockApiByStatus = vi.hoisted(() => vi.fn())

const mockToastSuccess = vi.hoisted(() => vi.fn())
const mockToastError = vi.hoisted(() => vi.fn())

const mockOnAppointmentsChanged = vi.hoisted(() => vi.fn())

mockNuxtImport('useApi', () => () => ({
  api: {
    appointments: {
      all: mockApiAll,
      create: mockApiCreate,
      update: mockApiUpdate,
      delete: mockApiDelete,
      delay: mockApiDelay,
      cancel: mockApiCancel,
      byStatus: mockApiByStatus,
    },
  },
}))

mockNuxtImport('useToast', () => () => ({
  success: mockToastSuccess,
  error: mockToastError,
}))

mockNuxtImport('useSignalR', () => () => ({
  onAppointmentsChanged: mockOnAppointmentsChanged,
}))

// ── Import store after mocks ───────────────────────────────────────────────────

const { useAppointmentsStore } = await import('~/stores/appointments')

// ── Setup ─────────────────────────────────────────────────────────────────────

beforeEach(() => {
  setActivePinia(createPinia())
  mockApiAll.mockReset()
  mockApiCreate.mockReset()
  mockApiUpdate.mockReset()
  mockApiDelete.mockReset()
  mockApiDelay.mockReset()
  mockApiCancel.mockReset()
  mockApiByStatus.mockReset()
  mockToastSuccess.mockReset()
  mockToastError.mockReset()
  mockOnAppointmentsChanged.mockReset()
})

// ── Tests ─────────────────────────────────────────────────────────────────────

describe('appointments store — fetchAll()', () => {
  it('shows loading on the first load, not on a refetch over rows already loaded', async () => {
    const store = useAppointmentsStore()

    let resolveFirst!: (v: unknown) => void
    mockApiAll.mockImplementationOnce(() => new Promise((r) => { resolveFirst = r }))
    const first = store.fetchAll()
    expect(store.loading).toBe(true)
    resolveFirst([makeAppointment({ id: 1 })])
    await first
    expect(store.loading).toBe(false)

    // A realtime push refetching while the table is on screen.
    let resolveSecond!: (v: unknown) => void
    mockApiAll.mockImplementationOnce(() => new Promise((r) => { resolveSecond = r }))
    const second = store.fetchAll()
    expect(store.loading).toBe(false)
    expect(store.items).toHaveLength(1)
    resolveSecond([makeAppointment({ id: 1 }), makeAppointment({ id: 2 })])
    await second
    expect(store.items).toHaveLength(2)
    expect(store.loading).toBe(false)
  })

  it('populates items and clears loading on success', async () => {
    const data = [makeAppointment({ id: 1 }), makeAppointment({ id: 2 })]
    mockApiAll.mockResolvedValueOnce(data)

    const store = useAppointmentsStore()
    await store.fetchAll()

    expect(store.items).toEqual(data)
    expect(store.loading).toBe(false)
    expect(store.error).toBeNull()
  })

  it('sets error and clears loading on network failure', async () => {
    mockApiAll.mockRejectedValueOnce(new Error('Network error'))

    const store = useAppointmentsStore()
    await store.fetchAll()

    expect(store.error).toBe('Network error')
    expect(store.loading).toBe(false)
    expect(store.items).toEqual([])
  })

  it('reports a 200 that is not a list as an error, keeping the rows it had', async () => {
    // A WAF or CDN challenge page can answer 200 with HTML. Taken as data it
    // either crashed the page or, coerced to [], emptied the table silently.
    const rows = [makeAppointment({ id: 1 })]
    mockApiAll.mockResolvedValueOnce(rows)
    const store = useAppointmentsStore()
    await store.fetchAll()

    mockApiAll.mockResolvedValueOnce('<html>Checking your browser…</html>')
    await store.fetchAll()

    expect(store.error).toBe(NOT_A_LIST_MESSAGE)
    expect(store.items).toEqual(rows)
    expect(store.loading).toBe(false)
  })

  it('lets only the newest of two overlapping fetches write', async () => {
    // Refetched on every hub push, so fetches overlap; the older one used to
    // land last and overwrite the newer data.
    let releaseOld: (rows: unknown) => void = () => {}
    mockApiAll.mockImplementationOnce(() => new Promise((res) => { releaseOld = res }))
    mockApiAll.mockResolvedValueOnce([makeAppointment({ id: 2 })])

    const store = useAppointmentsStore()
    const older = store.fetchAll()
    await store.fetchAll()
    releaseOld([makeAppointment({ id: 1 })])
    await older

    expect(store.items.map((a) => a.id)).toEqual([2])
    expect(store.loading).toBe(false)
  })
})

describe('appointments store — create()', () => {
  it('calls toast.success and returns true on success', async () => {
    mockApiCreate.mockResolvedValueOnce(makeAppointment())

    const store = useAppointmentsStore()
    const result = await store.create({
      workerId: 1,
      customerId: 1,
      serviceId: 1,
      scheduledFor: '2025-01-01T10:00',
      status: AppointmentStatus.Scheduled,
    })

    expect(result).toBe(true)
    expect(mockToastSuccess).toHaveBeenCalledWith('Appointment created')
  })

  it('calls toast.error with API message and returns false on 400', async () => {
    mockApiCreate.mockRejectedValueOnce({ response: { data: 'Slot not available' } })

    const store = useAppointmentsStore()
    const result = await store.create({
      workerId: 1,
      customerId: 1,
      serviceId: 1,
      scheduledFor: '2025-01-01T10:00',
      status: AppointmentStatus.Scheduled,
    })

    expect(result).toBe(false)
    expect(mockToastError).toHaveBeenCalledWith('Slot not available')
  })
})

describe('appointments store — update()', () => {
  it('calls toast.success and returns true on success', async () => {
    mockApiUpdate.mockResolvedValueOnce(makeAppointment())

    const store = useAppointmentsStore()
    const result = await store.update(1, {
      workerId: 1,
      customerId: 1,
      serviceId: 1,
      scheduledFor: '2025-01-01T10:00',
      status: AppointmentStatus.OnGoing,
    })

    expect(result).toBe(true)
    expect(mockToastSuccess).toHaveBeenCalledWith('Appointment updated')
  })
})

describe('appointments store — remove()', () => {
  it('calls toast.success("Appointment cancelled") and returns true', async () => {
    mockApiDelete.mockResolvedValueOnce(null)

    const store = useAppointmentsStore()
    const result = await store.remove(1)

    expect(result).toBe(true)
    expect(mockToastSuccess).toHaveBeenCalledWith('Appointment cancelled')
  })
})

describe('appointments store — delayMany()', () => {
  it('converts minutes to HH:MM:00 and calls the API with the id list', async () => {
    mockApiDelay.mockResolvedValueOnce(null)

    const store = useAppointmentsStore()
    await store.delayMany([1, 2], 30)

    expect(mockApiDelay).toHaveBeenCalledWith([1, 2], '00:30:00')
  })

  it('correctly formats 90 minutes as 01:30:00', async () => {
    mockApiDelay.mockResolvedValueOnce(null)

    const store = useAppointmentsStore()
    await store.delayMany([3], 90)

    expect(mockApiDelay).toHaveBeenCalledWith([3], '01:30:00')
  })

  it('says so when the selected rows are gone, instead of doing nothing', async () => {
    const store = useAppointmentsStore()
    const ok = await store.delayMany([], 30)

    expect(ok).toBe(false)
    expect(mockApiDelay).not.toHaveBeenCalled()
    expect(mockToastError).toHaveBeenCalledWith(expect.stringContaining('no longer in the list'))
  })
})

describe('appointments store — cancelMany()', () => {
  it('calls api.appointments.cancel with the correct id list', async () => {
    mockApiCancel.mockResolvedValueOnce(null)

    const store = useAppointmentsStore()
    await store.cancelMany([1, 2])

    expect(mockApiCancel).toHaveBeenCalledWith([1, 2])
  })

  it('does not send an empty batch, and says why', async () => {
    const store = useAppointmentsStore()
    const ok = await store.cancelMany([])

    expect(ok).toBe(false)
    expect(mockApiCancel).not.toHaveBeenCalled()
    expect(mockToastError).toHaveBeenCalledWith(expect.stringContaining('no longer in the list'))
  })
})

describe('appointments store — computed filters', () => {
  it('scheduled returns only Scheduled items', async () => {
    mockApiAll.mockResolvedValueOnce([
      makeAppointment({ id: 1, status: AppointmentStatus.Scheduled }),
      makeAppointment({ id: 2, status: AppointmentStatus.Completed }),
    ])

    const store = useAppointmentsStore()
    await store.fetchAll()

    expect(store.scheduled).toHaveLength(1)
    expect(store.scheduled[0]!.id).toBe(1)
  })
})
