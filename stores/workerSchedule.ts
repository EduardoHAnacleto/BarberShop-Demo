// Pinia store for a single worker's schedule overrides. Scoped to whichever
// worker is currently selected in the admin UI — a day missing from
// `overrides` means that worker follows the shop's shared schedule for it.
// See sprint plan item 5.3 for the full spec.
import type { WorkerSchedule } from '~/types'

export const useWorkerScheduleStore = defineStore('workerSchedule', () => {
  // ── State ──────────────────────────────────────────────────────────────────

  // Override rows for the currently loaded worker (0–7 entries).
  const overrides = ref<WorkerSchedule[]>([])

  // True while any async operation is in flight.
  const loading = ref(false)

  // Set to the error message when the last operation failed; null otherwise.
  const error = ref<string | null>(null)

  // The worker fetchByWorker was last called with — lets subscribeRealtime()
  // re-fetch the right worker without the caller having to pass it again.
  const lastWorkerId = ref<number | null>(null)

  // ── Dependencies ───────────────────────────────────────────────────────────

  const { api } = useApi()
  const toast = useToast()
  const signalr = useSignalR()

  // ── Actions ────────────────────────────────────────────────────────────────

  // Monotonic request counter — the only parameterised fetch in the codebase,
  // and therefore the only one where a late response can describe a different
  // subject than the one on screen.
  let requestSeq = 0

  // A second counter, bumped only by fetchByWorker, because only fetchByWorker
  // shows the skeleton. The two used to share requestSeq, and refetchSilently
  // bumping it stranded the spinner: a hub push and a post-save refetch
  // overlap routinely, so fetchByWorker would find itself superseded, return
  // early, and skip `loading.value = false` — while refetchSilently happily
  // delivered the data behind a skeleton that never went away. Saving an
  // override appeared to empty the table.
  let loadingSeq = 0

  // Loads the override rows for a worker, replacing the local list.
  async function fetchByWorker(workerId: number): Promise<void> {
    const seq = ++requestSeq
    const mySpinner = ++loadingSeq
    lastWorkerId.value = workerId
    // Cleared up front so the table cannot keep showing the previous worker's
    // hours while the new request is in flight. Combined with the page's dead
    // skeleton condition, that was indistinguishable from fresh data — and
    // pressing Save then wrote one barber's hours onto another's record.
    overrides.value = []
    loading.value = true
    error.value = null
    try {
      const data = await api.workerSchedule.getByWorker(workerId)
      if (seq !== requestSeq) return
      overrides.value = data
    } catch (e: unknown) {
      if (seq !== requestSeq) return
      error.value = (e as Error).message
    } finally {
      // Owned by the newest fetchByWorker, not by whatever last touched
      // requestSeq: a silent refetch must not be able to leave this stuck on.
      if (mySpinner === loadingSeq) loading.value = false
    }
  }

  // Refetches without claiming the "currently selected worker" slot. Used by
  // upsert/removeOverride, whose internal refetch would otherwise drag
  // lastWorkerId back to the row just saved — after which every realtime push
  // reloaded that worker over whatever the admin had since selected.
  async function refetchSilently(workerId: number): Promise<void> {
    const seq = ++requestSeq
    try {
      const data = await api.workerSchedule.getByWorker(workerId)
      if (seq === requestSeq && lastWorkerId.value === workerId) {
        overrides.value = data
      }
    } catch {
      // The subsequent render keeps the last good data.
    }
  }

  // Creates or replaces the worker's override for a single weekday.
  // Re-fetches on success so the local copy reflects what the server stored.
  async function upsert(
    workerId: number, dayOfWeek: number, body: Partial<WorkerSchedule>,
  ): Promise<boolean> {
    try {
      await api.workerSchedule.upsert(workerId, dayOfWeek, body)
      toast.success('Worker schedule updated')
      await refetchSilently(workerId)
      return true
    } catch (e: unknown) {
      toast.error(apiErrorMessage(e, 'Failed to update worker schedule'))
      return false
    }
  }

  // Deletes the override, reverting that weekday back to the shop default.
  async function removeOverride(workerId: number, dayOfWeek: number): Promise<boolean> {
    try {
      await api.workerSchedule.removeOverride(workerId, dayOfWeek)
      toast.success('Reverted to shop default')
      await refetchSilently(workerId)
      return true
    } catch (e: unknown) {
      toast.error(apiErrorMessage(e, 'Failed to revert schedule'))
      return false
    }
  }

  // Clears the loaded overrides — used when the admin UI deselects a worker.
  function reset(): void {
    overrides.value = []
    lastWorkerId.value = null
  }

  // Subscribes to the worker-schedules SignalR hub. No-ops until a worker has
  // been selected — there's nothing to refresh before then.
  function subscribeRealtime(): () => void {
    return signalr.onWorkerSchedulesChanged(() => {
      if (lastWorkerId.value !== null) fetchByWorker(lastWorkerId.value)
    })
  }

  return {
    overrides,
    loading,
    error,
    fetchByWorker,
    upsert,
    removeOverride,
    reset,
    subscribeRealtime,
  }
})
