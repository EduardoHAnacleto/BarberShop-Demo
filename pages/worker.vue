<script setup lang="ts">
// Worker portal: shows all appointments for the logged-in worker, split into
// four status categories and filtered by calendar period.
// Categories are ordered closest-to-now first (upcoming ASC, past DESC).
import type { Appointment } from '~/types'
import { AppointmentStatus } from '~/types'
import { isInDateRange, byScheduledTime } from '~/utils/appointmentFilters'
import type { DateFilter } from '~/utils/appointmentFilters'
import { zonedNowWallClock } from '~/utils/localDate'

definePageMeta({ layout: 'default', middleware: 'auth' })

const { api } = useApi()
const toast = useToast()
const { userId } = useAuth()
const { onAppointmentsChanged } = useSignalR()

// ── State ─────────────────────────────────────────────────────────────────────

const appointments = ref<Appointment[]>([])
const pageLoading = ref(true)
const noProfile = ref(false)

// The schedule has never loaded. Distinct from an empty schedule: the grid is
// only rendered once there is real data behind it. The first load used to
// show a toast on failure (gone after a few seconds) and then an empty grid
// for good, which reads as "no appointments today" to a barber with a full
// book.
const loadError = ref(false)
const hasLoaded = ref(false)

// Monotonic request id for loadAppointments — see the note on the same guard
// in book/index.vue. Only the newest load may write the list, and
// changeStatus bumps it too, to retire refetches that predate its change.
let appointmentsRequestId = 0

// Resolved once from /users/me, then reused by the SignalR refetch below so a
// live update doesn't have to re-resolve the profile.
const workerId = ref<number | null>(null)

// Active date-range filter — 'all' shows every appointment.
const filter = ref<DateFilter>('all')

// ── Derived categories ────────────────────────────────────────────────────────

// Reactive clock so category membership re-evaluates as time passes. A bare
// new Date() inside the computeds below is not a reactive dependency, so an
// appointment never moved between columns on its own — the page only ever
// reclassified when a hub push happened to refetch the list.
const now = useNow({ interval: 30_000 })

// "Now" as read on the shop's clock, "YYYY-MM-DDTHH:mm:ss" — the same format
// as scheduledFor, which is the shop's naive wall-clock, so the two compare
// correctly as plain strings (as on /my). `new Date(scheduledFor)` read it on
// the device's clock instead: on a phone or tablet set to another zone, a
// customer due later in the day showed under "Running late" (ahead of the
// shop), or one already waiting stayed under "Upcoming" (behind it) — and
// "Today" listed the wrong day's bookings for part of every day.
const shopTimeZone = useRuntimeConfig().public.shopTimeZone as string
const shopNow = computed(() => zonedNowWallClock(shopTimeZone, now.value))

// Keeps only appointments whose scheduledFor falls inside the selected period.
const filtered = computed(() =>
  appointments.value.filter((a) => isInDateRange(a.scheduledFor, filter.value, shopNow.value)),
)

// Late: still Scheduled but the start time has passed.
//
// These used to belong to no column at all. The four categories were mutually
// exclusive and "upcoming" required scheduledFor to be in the future, so the
// moment a running-late appointment was reclassified — which any hub push
// triggers, and a busy shop pushes constantly — the card vanished. The
// customer was in the chair and the barber had no Start button and no way to
// mark a no-show; the record stayed Scheduled forever.
const late = computed(() =>
  filtered.value
    .filter(
      (a) =>
        a.status === AppointmentStatus.Scheduled
        && a.scheduledFor <= shopNow.value,
    )
    .sort((a, b) => byScheduledTime(a, b, 'asc')),
)

// Upcoming: Scheduled status with a future scheduledFor. Sorted nearest first.
const upcoming = computed(() =>
  filtered.value
    .filter(
      (a) =>
        a.status === AppointmentStatus.Scheduled && a.scheduledFor > shopNow.value,
    )
    .sort((a, b) => byScheduledTime(a, b, 'asc')),
)

// Ongoing: any appointment currently in the OnGoing state. Sorted by start ASC.
const ongoing = computed(() =>
  filtered.value
    .filter((a) => a.status === AppointmentStatus.OnGoing)
    .sort((a, b) => byScheduledTime(a, b, 'asc')),
)

// Completed: finished appointments. Most recent first.
const completed = computed(() =>
  filtered.value
    .filter((a) => a.status === AppointmentStatus.Completed)
    .sort((a, b) => byScheduledTime(a, b, 'desc')),
)

// Cancelled / deleted: dismissed appointments. Most recent first.
const cancelled = computed(() =>
  filtered.value
    .filter(
      (a) =>
        a.status === AppointmentStatus.Cancelled || a.status === AppointmentStatus.Deleted,
    )
    .sort((a, b) => byScheduledTime(a, b, 'desc')),
)

// ── Worker actions (start / complete / no-show) ─────────────────────────────────

// ID of the appointment whose status change is currently in flight.
const updatingId = ref<number | null>(null)

// Transitions an appointment to a new status via the worker-scoped endpoint
// and reflects the change locally so the columns re-sort immediately.
async function changeStatus(id: number, status: AppointmentStatus, label: string): Promise<void> {
  updatingId.value = id
  try {
    await api.appointments.changeStatus(id, status)
    // Any refetch still in flight may carry a snapshot from before this
    // change, and applying it would flip the card straight back (a "Start"
    // that seems to undo itself). Retire those requests. The server broadcasts
    // AppointmentsChanged for this change too, so a fresh refetch follows.
    appointmentsRequestId++
    const appt = appointments.value.find((a) => a.id === id)
    if (appt) appt.status = status
    toast.success(label)
  } catch (err: unknown) {
    toast.error(apiErrorMessage(err, 'Could not update appointment'))
  } finally {
    updatingId.value = null
  }
}

const startAppointment = (id: number) =>
  changeStatus(id, AppointmentStatus.OnGoing, 'Appointment started')
const completeAppointment = (id: number) =>
  changeStatus(id, AppointmentStatus.Completed, 'Appointment completed')
// Appointment awaiting no-show confirmation (null = dialog closed).
const noShowTarget = ref<number | null>(null)

function promptNoShow(id: number): void {
  noShowTarget.value = id
}

// Confirmed no-show. Destructive and one-way from this portal: there is no
// path back from Cancelled to Scheduled in the worker UI, only an admin can
// undo it — and if the backend runs its waitlist flow on cancellation, another
// customer is told a slot has freed up that has not. The button also sits
// directly beside Start on a screen used mostly one-handed on a phone.
async function confirmNoShow(): Promise<void> {
  const id = noShowTarget.value
  noShowTarget.value = null
  if (id !== null) await changeStatus(id, AppointmentStatus.Cancelled, 'Marked as no-show')
}

// ── Data loading ──────────────────────────────────────────────────────────────

// Loads this worker's appointments, resolving the profile first if that has
// not happened yet. Used by the first load, the Retry button and every hub
// push, so a push after a failed first load recovers the page on its own
// (workerId used to stay null and every push returned early, forever).
//
// No skeleton on a refetch, so a live SignalR push doesn't flash the page, and
// a refetch failure with a list already on screen is swallowed rather than
// disrupting the view the worker is already looking at.
async function loadAppointments(): Promise<void> {
  if (!userId.value) { pageLoading.value = false; noProfile.value = true; return }
  // Not a worker: nothing a push could change, so don't re-ask /users/me.
  if (noProfile.value) return

  const requestId = ++appointmentsRequestId
  try {
    if (workerId.value === null) {
      // Resolve the workerId linked to this account via /users/me — the
      // admin-only /users/{id} endpoint 403s for workers.
      const user = await api.users.me()
      if (!user.workerId) {
        noProfile.value = true
        loadError.value = false
        return
      }
      workerId.value = user.workerId
    }

    const list = await api.appointments.byWorker(workerId.value)
    if (requestId !== appointmentsRequestId) return
    appointments.value = list
    hasLoaded.value = true
    loadError.value = false
  } catch {
    if (requestId !== appointmentsRequestId) return
    if (!hasLoaded.value) loadError.value = true
  } finally {
    // Only the newest request owns the skeleton, so an older one finishing
    // first cannot reveal an empty grid while the real data is on its way.
    if (requestId === appointmentsRequestId) pageLoading.value = false
  }
}

function retryLoad(): void {
  pageLoading.value = true
  void loadAppointments()
}

// Live-update the schedule when the appointments hub pushes a change — a
// client booking, rescheduling or cancelling a slot with this worker.
// (The backend broadcasts AppointmentsChanged on every appointment mutation.)
useRealtimePage(() => onAppointmentsChanged(loadAppointments))

onMounted(loadAppointments)
</script>

<template>
  <div class="min-h-screen">
    <LayoutPublicNavbar />

    <div class="max-w-5xl mx-auto px-4 py-10 space-y-6">
      <!-- Page header + filter bar. -->
      <div class="flex flex-wrap items-start justify-between gap-4">
        <div>
          <h1 class="font-display text-3xl text-primary">My Schedule</h1>
          <p class="text-secondary text-sm mt-1">Your appointments across all statuses.</p>
        </div>
        <SharedDateRangeFilter v-if="!pageLoading && !noProfile && !loadError" v-model="filter" />
      </div>

      <!-- Loading skeleton. -->
      <div v-if="pageLoading" class="space-y-4">
        <UiSkeleton height="h-24" />
        <UiSkeleton height="h-24" />
        <UiSkeleton height="h-24" />
      </div>

      <!-- Load failure — checked before the grid so a failed load is never
           presented as an empty schedule. -->
      <UiErrorState
        v-else-if="loadError"
        :message="$t('common.somethingWentWrong')"
        @retry="retryLoad"
      />

      <!-- Not a worker. -->
      <div v-else-if="noProfile" class="card text-center py-12">
        <p class="text-muted">No worker profile is linked to your account.</p>
        <NuxtLink to="/" class="btn-ghost mt-4 inline-block">Back to home</NuxtLink>
      </div>

      <!-- Appointment grid: left column = active, right column = history. -->
      <template v-else>
        <div class="grid grid-cols-1 lg:grid-cols-2 gap-6">
          <!-- Left: Late + Upcoming + Ongoing. -->
          <div class="space-y-6">
            <!--
              Running late — Scheduled, but the start time has passed. Shown
              first and highlighted: these are the customers physically waiting,
              and before this section existed they belonged to no column and
              disappeared from the barber's screen entirely.
            -->
            <section v-if="late.length > 0">
              <div class="flex items-center gap-2 mb-3">
                <h2 class="font-display text-lg text-primary">Running late</h2>
                <span class="badge badge-red text-xs">{{ late.length }}</span>
              </div>
              <div class="space-y-3">
                <ClientAppointmentCard
                  v-for="appt in late"
                  :key="appt.id"
                  :appointment="appt"
                  :can-cancel="false"
                  :cancelling="false"
                >
                  <template #actions>
                    <button
                      type="button"
                      class="btn-primary text-xs py-1 px-3 disabled:opacity-50"
                      :disabled="updatingId === appt.id"
                      @click="startAppointment(appt.id)"
                    >
                      Start
                    </button>
                    <button
                      type="button"
                      class="text-xs py-1 px-3 rounded text-red-400 hover:text-red-300 disabled:opacity-50"
                      :disabled="updatingId === appt.id"
                      @click="promptNoShow(appt.id)"
                    >
                      No-show
                    </button>
                  </template>
                </ClientAppointmentCard>
              </div>
            </section>

            <!-- Upcoming section. -->
            <section>
              <div class="flex items-center gap-2 mb-3">
                <h2 class="font-display text-lg text-primary">Upcoming</h2>
                <span class="badge badge-blue text-xs">{{ upcoming.length }}</span>
              </div>
              <p v-if="upcoming.length === 0" class="text-muted text-sm">No upcoming appointments.</p>
              <div v-else class="space-y-3">
                <ClientAppointmentCard
                  v-for="appt in upcoming"
                  :key="appt.id"
                  :appointment="appt"
                  :can-cancel="false"
                  :cancelling="false"
                >
                  <template #actions>
                    <button
                      type="button"
                      class="btn-primary text-xs py-1 px-3 disabled:opacity-50"
                      :disabled="updatingId === appt.id"
                      @click="startAppointment(appt.id)"
                    >
                      Start
                    </button>
                    <button
                      type="button"
                      class="text-xs py-1 px-3 rounded text-red-400 hover:text-red-300 disabled:opacity-50"
                      :disabled="updatingId === appt.id"
                      @click="promptNoShow(appt.id)"
                    >
                      No-show
                    </button>
                  </template>
                </ClientAppointmentCard>
              </div>
            </section>

            <!-- Ongoing section. -->
            <section>
              <div class="flex items-center gap-2 mb-3">
                <h2 class="font-display text-lg text-primary">Ongoing</h2>
                <span class="badge badge-yellow text-xs">{{ ongoing.length }}</span>
              </div>
              <p v-if="ongoing.length === 0" class="text-muted text-sm">Nothing in progress right now.</p>
              <div v-else class="space-y-3">
                <ClientAppointmentCard
                  v-for="appt in ongoing"
                  :key="appt.id"
                  :appointment="appt"
                  :can-cancel="false"
                  :cancelling="false"
                >
                  <template #actions>
                    <button
                      type="button"
                      class="btn-primary text-xs py-1 px-3 disabled:opacity-50"
                      :disabled="updatingId === appt.id"
                      @click="completeAppointment(appt.id)"
                    >
                      Complete
                    </button>
                  </template>
                </ClientAppointmentCard>
              </div>
            </section>
          </div>

          <!-- Right: Completed + Cancelled. -->
          <div class="space-y-6">
            <!-- Completed section. -->
            <section>
              <div class="flex items-center gap-2 mb-3">
                <h2 class="font-display text-lg text-primary">Completed</h2>
                <span class="badge badge-green text-xs">{{ completed.length }}</span>
              </div>
              <p v-if="completed.length === 0" class="text-muted text-sm">No completed appointments.</p>
              <div v-else class="space-y-3">
                <ClientAppointmentCard
                  v-for="appt in completed"
                  :key="appt.id"
                  :appointment="appt"
                  :can-cancel="false"
                  :cancelling="false"
                />
              </div>
            </section>

            <!-- Cancelled section. -->
            <section>
              <div class="flex items-center gap-2 mb-3">
                <h2 class="font-display text-lg text-primary">Cancelled</h2>
                <span class="badge badge-gray text-xs">{{ cancelled.length }}</span>
              </div>
              <p v-if="cancelled.length === 0" class="text-muted text-sm">No cancelled appointments.</p>
              <div v-else class="space-y-3">
                <ClientAppointmentCard
                  v-for="appt in cancelled"
                  :key="appt.id"
                  :appointment="appt"
                  :can-cancel="false"
                  :cancelling="false"
                />
              </div>
            </section>
          </div>
        </div>
      </template>
    </div>

    <UiConfirmDialog
      :model-value="noShowTarget !== null"
      title="Mark as no-show?"
      message="This cancels the appointment. You cannot undo it from this screen — only an admin can restore a cancelled booking."
      confirm-label="Mark no-show"
      dangerous
      @update:model-value="(v: boolean) => { if (!v) noShowTarget = null }"
      @confirm="confirmNoShow"
    />
  </div>
</template>
