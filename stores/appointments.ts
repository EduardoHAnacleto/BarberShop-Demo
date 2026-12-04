// Pinia store for appointments. Manages the full lifecycle of appointment
// records: fetching, filtering, CRUD actions, and batch operations.
// See sprint plan S2.1 for the full spec.
import type { Appointment, AppointmentRequest } from '~/types'
import { AppointmentStatus } from '~/types'

export const useAppointmentsStore = defineStore('appointments', () => {
  // ── State ──────────────────────────────────────────────────────────────────

  // The full list of appointments returned by the last fetchAll / fetchBy* call.
  const items = ref<Appointment[]>([])

  // True while any async operation is in flight.
  const loading = ref(false)

  // Set to the error message when the last operation failed; null otherwise.
  const error = ref<string | null>(null)

  // ── Dependencies ───────────────────────────────────────────────────────────

  const { api } = useApi()
  const toast = useToast()
  const signalr = useSignalR()

  // ── Fetch actions ──────────────────────────────────────────────────────────

  // For a batch action whose rows are gone by the time it is confirmed:
  // another admin cancelled or deleted them, and the hub's push took them off
  // the list. The selection the page passes is then empty. delayMany used to
  // return false without a word, so Confirm did nothing and the dialog stayed
  // open; cancelMany sent an empty list for the API to refuse.
  const SELECTION_GONE = 'The selected appointments are no longer in the list. Select them again.'

  // Each fetchAll takes a ticket; only the newest one may write. This list is
  // refetched on every push from the appointments hub, the busiest one, so two
  // fetches overlap often, and the slower, older response used to land last
  // and overwrite the newer one, along with its loading flag.
  let requestSeq = 0

  // Loads every appointment from the API, replacing the local list.
  async function fetchAll(): Promise<void> {
    const seq = ++requestSeq
    // Only while there is nothing on screen yet. A refetch over rows already
    // loaded (after every save, on every realtime push) used to set it too,
    // and the admin tables swapped their rows for skeletons until the answer
    // came back: the row an operator was about to click vanished under the
    // pointer, as often as the hub pushed.
    if (items.value.length === 0) loading.value = true
    error.value = null
    try {
      // Not a list means not data, whatever the status: see expectList.
      const data = expectList<Appointment>(await api.appointments.all())
      if (seq !== requestSeq) return
      items.value = data
    } catch (e: unknown) {
      if (seq !== requestSeq) return
      error.value = (e as Error).message
    } finally {
      if (seq === requestSeq) loading.value = false
    }
  }

  // ── Mutating actions ───────────────────────────────────────────────────────

  // Creates a new appointment. Returns true on success, false on error.
  async function create(body: AppointmentRequest): Promise<boolean> {
    try {
      await api.appointments.create(body)
      toast.success('Appointment created')
      return true
    } catch (e: unknown) {
      toast.error(apiErrorMessage(e, 'Failed to create appointment'))
      return false
    }
  }

  // Updates an existing appointment. Returns true on success, false on error.
  async function update(id: number, body: AppointmentRequest): Promise<boolean> {
    try {
      await api.appointments.update(id, body)
      toast.success('Appointment updated')
      return true
    } catch (e: unknown) {
      toast.error(apiErrorMessage(e, 'Failed to update appointment'))
      return false
    }
  }

  // Cancels (deletes) a single appointment. Returns true on success.
  async function remove(id: number): Promise<boolean> {
    try {
      await api.appointments.delete(id)
      toast.success('Appointment cancelled')
      return true
    } catch (e: unknown) {
      toast.error(apiErrorMessage(e, 'Failed to cancel appointment'))
      return false
    }
  }

  // Delays a batch of appointments by the given number of minutes.
  // Converts minutes to HH:MM:00 timespan format expected by the API.
  async function delayMany(idList: number[], minutes: number): Promise<boolean> {
    // The modal's min/max attributes are decorative: its Confirm button lives
    // in the dialog footer, outside any <form>, so native validation never
    // runs. Everything below reached the API as a malformed TimeSpan —
    // "-1:-30:00" and "24:00:00" threw server-side, and an emptied input
    // produced "00:00:00", which the API accepted: the operator got
    // "Delayed 3 appointment(s) by  min" (note the missing number) and
    // believed three customers had been pushed back when none had.
    if (!Number.isInteger(minutes) || minutes < 1 || minutes > 1439) {
      toast.error('Delay must be a whole number of minutes between 1 and 1439.')
      return false
    }
    if (idList.length === 0) {
      toast.error(SELECTION_GONE)
      return false
    }

    const hours = String(Math.floor(minutes / 60)).padStart(2, '0')
    const mins = String(minutes % 60).padStart(2, '0')
    const timeSpan = `${hours}:${mins}:00`
    try {
      await api.appointments.delay(idList, timeSpan)
      toast.success(`Delayed ${idList.length} appointment(s) by ${minutes} min`)
      return true
    } catch (e: unknown) {
      toast.error(apiErrorMessage(e, 'Failed to delay appointments'))
      return false
    }
  }

  // Cancels a batch of appointments in one API call.
  async function cancelMany(idList: number[]): Promise<boolean> {
    if (idList.length === 0) {
      toast.error(SELECTION_GONE)
      return false
    }
    try {
      await api.appointments.cancel(idList)
      toast.success(`Cancelled ${idList.length} appointment(s)`)
      return true
    } catch (e: unknown) {
      toast.error(apiErrorMessage(e, 'Failed to cancel appointments'))
      return false
    }
  }

  // ── Computed filters ───────────────────────────────────────────────────────

  // All appointments with status Scheduled.
  const scheduled = computed(() =>
    items.value.filter((a) => a.status === AppointmentStatus.Scheduled),
  )

  // All appointments currently in progress.
  const ongoing = computed(() =>
    items.value.filter((a) => a.status === AppointmentStatus.OnGoing),
  )

  // All appointments that have been completed.
  const completed = computed(() =>
    items.value.filter((a) => a.status === AppointmentStatus.Completed),
  )

  // ── Real-time subscription ─────────────────────────────────────────────────

  // Subscribes to the appointments SignalR hub. Returns an unsubscribe function
  // so the calling page can clean up on unmount.
  function subscribeRealtime(): () => void {
    return signalr.onAppointmentsChanged(() => fetchAll())
  }

  return {
    items,
    loading,
    error,
    fetchAll,
    create,
    update,
    remove,
    delayMany,
    cancelMany,
    scheduled,
    ongoing,
    completed,
    subscribeRealtime,
  }
})
