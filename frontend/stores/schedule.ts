// Pinia store for business schedule and exceptional closures. Holds the
// weekly schedule (one row per day-of-week) and a list of closures, and
// exposes a checkIsOpen helper that asks the API whether a given timestamp
// falls inside business hours. See sprint plan S3.1 for the full spec.
import type { BusinessSchedule, WorkingHours } from '~/types'

export const useScheduleStore = defineStore('schedule', () => {
  // ── State ──────────────────────────────────────────────────────────────────

  // Standard weekly business hours; one entry per day-of-week.
  const schedules = ref<BusinessSchedule[]>([])

  // Exceptional closures (holidays, refurbishments, etc.).
  const closures = ref<WorkingHours[]>([])

  // Load state is tracked per resource. The two lists are fetched in parallel
  // and used to share one `loading` and one `error`: each fetch reset `error`
  // when it started and cleared `loading` when it finished. A failed closures
  // load was wiped by the next schedule fetch (the page's Retry, or any hub
  // push), and the closures table then said "No closures scheduled" while
  // closures existed. And whichever request finished first switched the
  // weekly table's skeleton off while the other was still loading.
  const schedulesLoading = ref(false)
  const closuresLoading = ref(false)

  // The message of the last failed load of each list; null once it loads.
  const schedulesError = ref<string | null>(null)
  const closuresError = ref<string | null>(null)

  // Combined views, for callers that only need "anything loading / failing".
  const loading = computed(() => schedulesLoading.value || closuresLoading.value)
  const error = computed(() => schedulesError.value ?? closuresError.value)

  // Monotonic request ids, one per list. The page's initial load, its Retry
  // buttons and every ScheduleChanged push can overlap; only the newest
  // request of a list may write its data, error and loading flag, so an older
  // one finishing last cannot undo it.
  let schedulesRequestId = 0
  let closuresRequestId = 0

  // ── Dependencies ───────────────────────────────────────────────────────────

  const { api } = useApi()
  const toast = useToast()
  const signalr = useSignalR()

  // ── Actions ────────────────────────────────────────────────────────────────

  // Loads the weekly schedule from the API.
  //
  // The error is cleared only when the list actually loads, not when a new
  // attempt starts, so the failure stays on screen while a retry is running.
  async function fetchSchedule(): Promise<void> {
    const requestId = ++schedulesRequestId
    schedulesLoading.value = true
    try {
      const rows = await api.schedule.getSchedule()
      if (requestId !== schedulesRequestId) return
      schedules.value = rows
      schedulesError.value = null
    } catch (e: unknown) {
      if (requestId !== schedulesRequestId) return
      schedulesError.value = (e as Error).message
    } finally {
      if (requestId === schedulesRequestId) schedulesLoading.value = false
    }
  }

  // Loads exceptional closures from the API. Same rules as fetchSchedule.
  async function fetchClosures(): Promise<void> {
    const requestId = ++closuresRequestId
    closuresLoading.value = true
    try {
      const rows = await api.schedule.getClosures()
      if (requestId !== closuresRequestId) return
      closures.value = rows
      closuresError.value = null
    } catch (e: unknown) {
      if (requestId !== closuresRequestId) return
      closuresError.value = (e as Error).message
    } finally {
      if (requestId === closuresRequestId) closuresLoading.value = false
    }
  }

  // Updates a single day's schedule entry. Re-fetches on success so the local
  // copy reflects whatever the server actually stored.
  async function updateSchedule(id: number, body: Partial<BusinessSchedule>): Promise<boolean> {
    try {
      await api.schedule.updateSchedule(id, body)
      toast.success('Schedule updated')
      await fetchSchedule()
      return true
    } catch (e: unknown) {
      toast.error(apiErrorMessage(e, 'Failed to update schedule'))
      return false
    }
  }

  // Adds a new exceptional closure.
  async function addClosure(body: Partial<WorkingHours>): Promise<boolean> {
    try {
      await api.schedule.addClosure(body)
      toast.success('Closure added')
      await fetchClosures()
      return true
    } catch (e: unknown) {
      toast.error(apiErrorMessage(e, 'Failed to add closure'))
      return false
    }
  }

  // Removes an existing closure by id.
  async function removeClosure(id: number): Promise<boolean> {
    try {
      await api.schedule.removeClosure(id)
      toast.success('Closure removed')
      await fetchClosures()
      return true
    } catch (e: unknown) {
      toast.error(apiErrorMessage(e, 'Failed to remove closure'))
      return false
    }
  }

  // Asks the API whether the shop is open at the given timestamp. Returns null
  // when the answer is unknown (the call failed), so callers render nothing
  // rather than a verdict. This used to return false on error, which made an
  // API outage read as "Shop Closed" on the admin dashboard: a definite answer
  // the server never gave.
  async function checkIsOpen(dateTime: string): Promise<boolean | null> {
    try {
      const result = await api.schedule.isOpen(dateTime)
      return result.isOpen
    } catch {
      return null
    }
  }

  // Subscribes to the schedule SignalR hub. A single ScheduleChanged event
  // covers both the weekly schedule and exceptional closures, so both are
  // re-fetched — either can change what "shop is open" means.
  function subscribeRealtime(): () => void {
    return signalr.onScheduleChanged(() => {
      fetchSchedule()
      fetchClosures()
    })
  }

  return {
    schedules,
    closures,
    schedulesLoading,
    closuresLoading,
    schedulesError,
    closuresError,
    loading,
    error,
    fetchSchedule,
    fetchClosures,
    updateSchedule,
    addClosure,
    removeClosure,
    checkIsOpen,
    subscribeRealtime,
  }
})
