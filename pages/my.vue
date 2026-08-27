<script setup lang="ts">
// Client portal: profile editor + split-view appointment history.
// Left column: upcoming and ongoing appointments (can be cancelled).
// Right column: past appointments (completed, cancelled, etc.).
import dayjs from 'dayjs'
import type { Customer, Appointment, Review, LoyaltyStatus, WaitlistEntry } from '~/types'
import { AppointmentStatus } from '~/types'
import { isInDateRange, byScheduledTime } from '~/utils/appointmentFilters'
import { toLocalIsoDate } from '~/utils/localDate'
import type { DateFilter } from '~/utils/appointmentFilters'
import { MIN_PASSWORD_LENGTH } from '~/utils/validation'

definePageMeta({ layout: 'default', middleware: 'auth' })

const { api } = useApi()
const toast = useToast()
const { t } = useI18n()

// Reactive "now" (refreshed every 60s) so an appointment crossing its start
// time while the page is open moves from Upcoming to Past without a reload,
// and so the date picker's minimum rolls over at midnight. Declared up here
// because several computeds below depend on it.
const now = useNow({ interval: 60_000 })
const { userId, logout } = useAuth()

// ── Change password ─────────────────────────────────────────────────────────

const showPasswordForm = ref(false)
const passwordForm = reactive({ current: '', next: '', confirm: '' })
const changingPassword = ref(false)

async function changePassword(): Promise<void> {
  if (passwordForm.next.length < MIN_PASSWORD_LENGTH) {
    toast.error(t('myAccount.passwordTooShort', { min: MIN_PASSWORD_LENGTH }))
    return
  }
  if (passwordForm.next !== passwordForm.confirm) {
    toast.error(t('myAccount.passwordsDoNotMatch'))
    return
  }

  changingPassword.value = true
  try {
    await api.auth.changePassword(passwordForm.current, passwordForm.next)
    toast.success(t('myAccount.passwordChanged'))
    // The server revoked every session; send the user back to login.
    await logout()
  } catch (err: unknown) {
    const msg = (err as { response?: { data?: string } }).response?.data ?? t('myAccount.passwordChangeFailed')
    toast.error(typeof msg === 'string' ? msg : t('myAccount.passwordChangeFailed'))
  } finally {
    changingPassword.value = false
  }
}

// ── State ─────────────────────────────────────────────────────────────────────

const customer = ref<Customer | null>(null)
const appointments = ref<Appointment[]>([])
const reviews = ref<Review[]>([])
const loyalty = ref<LoyaltyStatus | null>(null)
const waitlist = ref<WaitlistEntry[]>([])
const pageLoading = ref(true)
const noProfile = ref(false)

// Load failure. Without this the catch below only fired a toast, which fades
// after six seconds: customer stayed null, noProfile stayed false, and none of
// the template's three branches matched — so an authenticated user hitting a
// transient network error was left staring at the page title and nothing else,
// with no error and no way to retry.
const loadError = ref<string | null>(null)

// Percentage of the current reward cycle completed, for the progress bar.
const loyaltyProgressPercent = computed(() => {
  if (!loyalty.value) return 0
  const { visitsForReward, visitsUntilReward } = loyalty.value
  if (visitsForReward <= 0) return 0
  return Math.round(((visitsForReward - visitsUntilReward) / visitsForReward) * 100)
})

// Appointments the caller has already reviewed — drives the "Leave a
// review" affordance on completed appointments.
const reviewByAppointmentId = computed(() => {
  const map = new Map<number, Review>()
  for (const r of reviews.value) map.set(r.appointmentId, r)
  return map
})

// ID of the appointment currently being cancelled (null = none in flight).
const cancellingId = ref<number | null>(null)

// Active date-range filter — 'all' shows every appointment.
const filter = ref<DateFilter>('all')

// ── Reschedule ──────────────────────────────────────────────────────────────

// The appointment currently being rescheduled (null = modal closed).
const reschedulingAppt = ref<Appointment | null>(null)
const rescheduleDate = ref('')
const rescheduleSlots = ref<string[]>([])
const rescheduleTime = ref('')
const rescheduleLoading = ref(false)
const rescheduleSaving = ref(false)

// Earliest selectable day (today) for the date input.
// Computed, and derived from the local calendar rather than from
// toISOString(): the UTC slice returned tomorrow's date for anyone east of the
// prime meridian late in the evening, so "today" silently dropped out of the
// picker before midnight. Being a computed also keeps it correct in a PWA left
// open overnight, where the old const froze on the day the page was opened.
const todayIso = computed(() => toLocalIsoDate(now.value))

function openReschedule(appt: Appointment): void {
  reschedulingAppt.value = appt
  rescheduleDate.value = ''
  rescheduleSlots.value = []
  rescheduleTime.value = ''
}

function closeReschedule(): void {
  reschedulingAppt.value = null
}

// Monotonic request counter — see the note on the same guard in book/index.vue.
// Typing a date by hand fires @change on each edit in some browsers, so three
// requests can be in flight from "1", "10", "10/09"; whichever answered last
// used to win regardless of which date it described.
let rescheduleRequestId = 0

// Loads the worker's server-computed availability for the chosen day/service.
async function onRescheduleDateChange(): Promise<void> {
  rescheduleTime.value = ''
  rescheduleSlots.value = []
  const appt = reschedulingAppt.value
  if (!appt || !rescheduleDate.value) return

  const requestId = ++rescheduleRequestId
  const forDate = rescheduleDate.value

  rescheduleLoading.value = true
  try {
    const result = await api.workers.availability(
      appt.workerId,
      forDate,
      appt.serviceId,
    )
    // Superseded, or the modal moved on (different date, or closed entirely).
    if (requestId !== rescheduleRequestId) return
    if (forDate !== rescheduleDate.value || reschedulingAppt.value?.id !== appt.id) return

    rescheduleSlots.value = result.slots
  } catch (err: unknown) {
    if (requestId !== rescheduleRequestId) return
    const msg = (err as { response?: { data?: string } }).response?.data ?? t('myAccount.availabilityFailed')
    toast.error(typeof msg === 'string' ? msg : t('myAccount.availabilityFailed'))
  } finally {
    if (requestId === rescheduleRequestId) rescheduleLoading.value = false
  }
}

// Persists the new date/time, keeping the same worker, service and customer.
async function confirmReschedule(): Promise<void> {
  const appt = reschedulingAppt.value
  if (!appt || !rescheduleDate.value || !rescheduleTime.value) return

  rescheduleSaving.value = true
  try {
    const scheduledFor = `${rescheduleDate.value}T${rescheduleTime.value}:00`
    const updated = await api.appointments.update(appt.id, {
      workerId: appt.workerId,
      customerId: appt.customerId,
      serviceId: appt.serviceId,
      scheduledFor,
      status: appt.status,
      extraDetails: appt.extraDetails,
    })
    // Reflect the new time locally so the list re-sorts immediately.
    const local = appointments.value.find((a) => a.id === appt.id)
    if (local) local.scheduledFor = updated.scheduledFor
    toast.success(t('myAccount.rescheduled'))
    closeReschedule()
  } catch (err: unknown) {
    const msg = (err as { response?: { data?: string } }).response?.data ?? t('myAccount.rescheduleFailed')
    toast.error(typeof msg === 'string' ? msg : t('myAccount.rescheduleFailed'))
  } finally {
    rescheduleSaving.value = false
  }
}

// ── Leave a review ───────────────────────────────────────────────────────────

// The completed appointment currently being reviewed (null = modal closed).
const reviewingAppt = ref<Appointment | null>(null)
const reviewForm = reactive({ rating: 0, comment: '' })
const submittingReview = ref(false)

function openReview(appt: Appointment): void {
  reviewingAppt.value = appt
  reviewForm.rating = 0
  reviewForm.comment = ''
}

function closeReview(): void {
  reviewingAppt.value = null
}

async function submitReview(): Promise<void> {
  const appt = reviewingAppt.value
  if (!appt || reviewForm.rating < 1) return

  submittingReview.value = true
  try {
    const created = await api.reviews.create({
      appointmentId: appt.id,
      rating: reviewForm.rating,
      comment: reviewForm.comment.trim(),
    })
    reviews.value.push(created)
    toast.success(t('myAccount.reviewThanks'))
    closeReview()
  } catch (err: unknown) {
    const msg = (err as { response?: { data?: string } }).response?.data ?? t('myAccount.reviewFailed')
    toast.error(typeof msg === 'string' ? msg : t('myAccount.reviewFailed'))
  } finally {
    submittingReview.value = false
  }
}

// ── Profile edit ──────────────────────────────────────────────────────────────

const editMode = ref(false)

// Edit form state — mirrors the customer fields.
const editForm = reactive({ name: '', email: '', phoneNumber: '' })

function openEdit(): void {
  if (!customer.value) return
  editForm.name = customer.value.name
  editForm.email = customer.value.email
  editForm.phoneNumber = customer.value.phoneNumber
  editMode.value = true
}

function cancelEdit(): void {
  editMode.value = false
}

const saving = ref(false)

async function saveProfile(): Promise<void> {
  if (!customer.value) return
  saving.value = true
  try {
    const updated = await api.customers.updateMe({
      name: editForm.name.trim(),
      email: editForm.email.trim(),
      phoneNumber: editForm.phoneNumber.trim(),
    })
    customer.value = updated
    editMode.value = false
    toast.success(t('myAccount.profileUpdated'))
  } catch (err: unknown) {
    const msg = (err as { response?: { data?: string } }).response?.data ?? 'Update failed'
    toast.error(typeof msg === 'string' ? msg : 'Update failed')
  } finally {
    saving.value = false
  }
}

// ── Appointment classification ────────────────────────────────────────────────

// Keeps only appointments whose scheduledFor falls inside the selected period.
const filtered = computed(() =>
  appointments.value.filter((a) => isInDateRange(a.scheduledFor, filter.value, now.value)),
)

// Upcoming: Scheduled status with a future date, OR currently OnGoing.
const activeAppointments = computed(() =>
  filtered.value
    .filter(
      (a) =>
        a.status === AppointmentStatus.OnGoing ||
        (a.status === AppointmentStatus.Scheduled && new Date(a.scheduledFor) > now.value),
    )
    .sort((a, b) => byScheduledTime(a, b, 'asc')),
)

// Past: completed, cancelled, deleted, or scheduled but date already passed.
const pastAppointments = computed(() =>
  filtered.value
    .filter(
      (a) =>
        a.status === AppointmentStatus.Completed ||
        a.status === AppointmentStatus.Cancelled ||
        a.status === AppointmentStatus.Deleted ||
        (a.status === AppointmentStatus.Scheduled && new Date(a.scheduledFor) <= now.value),
    )
    .sort((a, b) => byScheduledTime(a, b, 'desc')),
)

// ── Cancel ────────────────────────────────────────────────────────────────────

async function cancelAppointment(id: number): Promise<void> {
  cancellingId.value = id
  try {
    await api.appointments.cancel([id])
    // Update the local appointment status so the UI reacts immediately.
    const appt = appointments.value.find((a) => a.id === id)
    if (appt) appt.status = AppointmentStatus.Cancelled
    toast.success(t('myAccount.appointmentCancelled'))
  } catch (err: unknown) {
    const msg = (err as { response?: { data?: string } }).response?.data ?? 'Could not cancel appointment'
    toast.error(typeof msg === 'string' ? msg : 'Could not cancel appointment')
  } finally {
    cancellingId.value = null
  }
}

// ── Waitlist ──────────────────────────────────────────────────────────────────

// ID of the waitlist entry currently being left (null = none in flight).
const leavingWaitlistId = ref<number | null>(null)

async function leaveWaitlist(id: number): Promise<void> {
  leavingWaitlistId.value = id
  try {
    await api.waitlist.remove(id)
    waitlist.value = waitlist.value.filter((w) => w.id !== id)
    toast.success(t('myAccount.waitlistRemoved'))
  } catch (err: unknown) {
    const msg = (err as { response?: { data?: string } }).response?.data ?? 'Could not leave the waitlist'
    toast.error(typeof msg === 'string' ? msg : 'Could not leave the waitlist')
  } finally {
    leavingWaitlistId.value = null
  }
}

// ── Data loading ──────────────────────────────────────────────────────────────

async function loadData(): Promise<void> {
  loadError.value = null
  if (!userId.value) { pageLoading.value = false; noProfile.value = true; return }

  try {
    // Resolve the customerId linked to this account via /users/me — the
    // admin-only /users/{id} endpoint 403s for clients.
    const user = await api.users.me()
    if (!user.customerId) { noProfile.value = true; return }

    // Fetch profile and appointments in parallel. Both use self-service
    // endpoints that a client is authorized to call.
    const [cust, appts] = await Promise.all([
      api.customers.me(),
      api.appointments.byCustomer(user.customerId),
    ])
    customer.value = cust
    appointments.value = appts
  } catch {
    loadError.value = t('myAccount.loadFailed')
  } finally {
    pageLoading.value = false
  }

  // Best-effort: only gates the "Leave a review" affordance, never the
  // profile itself.
  try {
    reviews.value = await api.reviews.mine()
  } catch {
    // Ignore — completed appointments simply keep showing "Leave a review".
  }

  // Best-effort: the loyalty card simply stays hidden on failure.
  try {
    loyalty.value = await api.customers.myLoyalty()
  } catch {
    // Ignore.
  }

  // Best-effort: the waitlist card simply stays hidden on failure.
  try {
    waitlist.value = await api.waitlist.mine()
  } catch {
    // Ignore.
  }
}

onMounted(loadData)
</script>

<template>
  <div class="min-h-screen">
    <LayoutPublicNavbar />

    <div class="max-w-5xl mx-auto px-4 py-10 space-y-8">
      <!-- Page title. -->
      <div>
        <h1 class="font-display text-3xl text-primary">{{ $t('myAccount.title') }}</h1>
        <p class="text-secondary text-sm mt-1">{{ $t('myAccount.subtitle') }}</p>
      </div>

      <!-- Loading skeleton. -->
      <div v-if="pageLoading" class="space-y-4">
        <UiSkeleton height="h-32" />
        <UiSkeleton height="h-64" />
      </div>

      <!-- Load failure — checked before the empty/no-profile states so a
           network error is never presented as "you have no profile". -->
      <UiErrorState v-else-if="loadError" :message="loadError" @retry="loadData" />

      <!-- No customer profile linked to this account. -->
      <div v-else-if="noProfile" class="card text-center py-12">
        <p class="text-muted">{{ $t('myAccount.noProfile') }}</p>
        <NuxtLink to="/book" class="btn-primary mt-4 inline-block">{{ $t('myAccount.bookFirst') }}</NuxtLink>
      </div>

      <template v-else-if="customer">
        <!-- ── Profile card ── -->
        <div class="card">
          <div class="flex items-center justify-between mb-4">
            <h2 class="font-display text-xl text-primary">{{ $t('myAccount.profile') }}</h2>
            <button v-if="!editMode" type="button" class="btn-ghost text-sm" @click="openEdit">
              {{ $t('myAccount.edit') }}
            </button>
          </div>

          <!-- ── Loyalty progress ── -->
          <div v-if="loyalty" class="mb-4 p-3 rounded-lg border border-gold-500/20 bg-gold-500/5">
            <div class="flex items-center justify-between text-sm">
              <span class="text-secondary">{{ $t('myAccount.loyaltyProgress') }}</span>
              <span class="font-mono text-xs text-muted">{{ loyalty.completedVisits }} completed visits</span>
            </div>
            <div class="mt-2 h-2 rounded-full bg-raised overflow-hidden">
              <div
                class="h-full bg-gold-400 transition-all"
                :style="{ width: `${loyaltyProgressPercent}%` }"
              />
            </div>
            <p v-if="loyalty.rewardReady" class="mt-2 text-sm text-gold-400 font-medium">
              {{ $t('myAccount.rewardReady') }}
            </p>
            <p v-else class="mt-2 text-xs text-muted">
              {{ $t('myAccount.visitsUntilReward', { count: loyalty.visitsUntilReward }, loyalty.visitsUntilReward) }}
            </p>
          </div>

          <!-- View mode. -->
          <dl v-if="!editMode" class="grid grid-cols-1 sm:grid-cols-2 gap-3 text-sm">
            <div>
              <dt class="text-muted font-mono text-xs uppercase tracking-wider">{{ $t('myAccount.name') }}</dt>
              <dd class="text-primary mt-0.5">{{ customer.name }}</dd>
            </div>
            <div>
              <dt class="text-muted font-mono text-xs uppercase tracking-wider">{{ $t('myAccount.email') }}</dt>
              <dd class="text-primary mt-0.5">{{ customer.email }}</dd>
            </div>
            <div>
              <dt class="text-muted font-mono text-xs uppercase tracking-wider">{{ $t('myAccount.phone') }}</dt>
              <dd class="text-primary mt-0.5">{{ customer.phoneNumber || '—' }}</dd>
            </div>
          </dl>

          <!-- Edit mode. -->
          <form v-else class="space-y-4" @submit.prevent="saveProfile">
            <div class="grid grid-cols-1 sm:grid-cols-2 gap-4">
              <div>
                <label class="label" for="edit-name">{{ $t('myAccount.fullName') }}</label>
                <input id="edit-name" v-model="editForm.name" type="text" required autocomplete="name" class="input w-full">
              </div>
              <div>
                <label class="label" for="edit-email">{{ $t('myAccount.email') }}</label>
                <input id="edit-email" v-model="editForm.email" type="email" required autocomplete="email" class="input w-full">
              </div>
              <div>
                <label class="label" for="edit-phone">{{ $t('myAccount.phone') }}</label>
                <input id="edit-phone" v-model="editForm.phoneNumber" type="tel" autocomplete="tel" class="input w-full">
              </div>
            </div>
            <div class="flex gap-3">
              <button type="submit" class="btn-primary" :disabled="saving">
                {{ saving ? 'Saving…' : 'Save changes' }}
              </button>
              <button type="button" class="btn-ghost" @click="cancelEdit">{{ $t('common.cancel') }}</button>
            </div>
          </form>

          <!-- ── Change password ── -->
          <div class="mt-5 pt-5 border-t border-subtle">
            <button
              v-if="!showPasswordForm"
              type="button"
              class="btn-ghost text-sm"
              @click="showPasswordForm = true"
            >
              {{ $t('myAccount.changePassword') }}
            </button>

            <form v-else class="space-y-3 max-w-sm" @submit.prevent="changePassword">
              <div>
                <label class="label" for="pw-current">{{ $t('myAccount.currentPassword') }}</label>
                <input id="pw-current" v-model="passwordForm.current" type="password" required autocomplete="current-password" class="input w-full">
              </div>
              <div>
                <label class="label" for="pw-next">{{ $t('myAccount.newPassword') }}</label>
                <input id="pw-next" v-model="passwordForm.next" type="password" required autocomplete="new-password" class="input w-full">
              </div>
              <div>
                <label class="label" for="pw-confirm">{{ $t('myAccount.confirmNewPassword') }}</label>
                <input id="pw-confirm" v-model="passwordForm.confirm" type="password" required autocomplete="new-password" class="input w-full">
              </div>
              <div class="flex gap-3">
                <button type="submit" class="btn-primary" :disabled="changingPassword">
                  {{ changingPassword ? 'Changing…' : 'Update password' }}
                </button>
                <button type="button" class="btn-ghost" @click="showPasswordForm = false">{{ $t('common.cancel') }}</button>
              </div>
            </form>
          </div>
        </div>

        <!-- ── My waitlist ── -->
        <div v-if="waitlist.length > 0" class="card">
          <h2 class="font-display text-xl text-primary mb-4">{{ $t('myAccount.myWaitlist') }}</h2>
          <ul class="space-y-3">
            <li
              v-for="entry in waitlist"
              :key="entry.id"
              class="flex items-center justify-between gap-4 text-sm"
            >
              <div>
                <p class="text-primary">{{ entry.serviceName }} with {{ entry.workerName }}</p>
                <p class="text-muted text-xs mt-0.5">
                  {{ dayjs(entry.preferredDate).format('MMM DD, YYYY') }}
                  <span v-if="entry.notified" class="text-emerald-400 ml-1">· Notified</span>
                </p>
              </div>
              <button
                type="button"
                class="text-xs py-1 px-3 rounded text-gold-400 hover:text-gold-300 shrink-0"
                :disabled="leavingWaitlistId === entry.id"
                @click="leaveWaitlist(entry.id)"
              >
                {{ leavingWaitlistId === entry.id ? 'Leaving…' : 'Leave waitlist' }}
              </button>
            </li>
          </ul>
        </div>

        <!-- ── Appointments split view ── -->
        <div class="space-y-4">
          <!-- Filter bar header row. -->
          <div class="flex flex-wrap items-center justify-between gap-4">
            <h2 class="font-display text-xl text-primary">{{ $t('myAccount.appointments') }}</h2>
            <SharedDateRangeFilter v-model="filter" />
          </div>

          <div class="grid grid-cols-1 lg:grid-cols-2 gap-6">
          <!-- Left: upcoming and ongoing. -->
          <div>
            <h3 class="font-display text-lg text-primary mb-3">{{ $t('myAccount.upcomingAndOngoing') }}</h3>
            <p v-if="activeAppointments.length === 0" class="text-muted text-sm py-4">
              {{ $t('myAccount.noUpcoming') }}
              <NuxtLink to="/book" class="text-gold-400 hover:underline ml-1">{{ $t('myAccount.bookOneNow') }}</NuxtLink>
            </p>
            <div v-else class="space-y-3">
              <ClientAppointmentCard
                v-for="appt in activeAppointments"
                :key="appt.id"
                :appointment="appt"
                :can-cancel="appt.status === AppointmentStatus.Scheduled"
                :cancelling="cancellingId === appt.id"
                @cancel="cancelAppointment"
              >
                <template v-if="appt.status === AppointmentStatus.Scheduled" #actions>
                  <button
                    type="button"
                    class="text-xs py-1 px-3 rounded text-gold-400 hover:text-gold-300"
                    @click="openReschedule(appt)"
                  >
                    {{ $t('myAccount.reschedule') }}
                  </button>
                </template>
              </ClientAppointmentCard>
            </div>
          </div>

          <!-- Right: past appointments. -->
          <div>
            <h3 class="font-display text-lg text-primary mb-3">{{ $t('myAccount.pastAppointments') }}</h3>
            <p v-if="pastAppointments.length === 0" class="text-muted text-sm py-4">
              {{ $t('myAccount.noPast') }}
            </p>
            <div v-else class="space-y-3">
              <ClientAppointmentCard
                v-for="appt in pastAppointments"
                :key="appt.id"
                :appointment="appt"
                :can-cancel="false"
                :cancelling="false"
              >
                <template v-if="appt.status === AppointmentStatus.Completed" #actions>
                  <SharedStarRating
                    v-if="reviewByAppointmentId.has(appt.id)"
                    :rating="reviewByAppointmentId.get(appt.id)!.rating"
                    :count="1"
                  />
                  <button
                    v-else
                    type="button"
                    class="text-xs py-1 px-3 rounded text-gold-400 hover:text-gold-300"
                    @click="openReview(appt)"
                  >
                    {{ $t('myAccount.leaveReview') }}
                  </button>
                </template>
              </ClientAppointmentCard>
            </div>
          </div>
        </div>
        </div>
      </template>
    </div>

    <!-- ── Reschedule modal ── -->
    <UiModal
      :model-value="reschedulingAppt !== null"
      :title="$t('myAccount.rescheduleAppointment')"
      size="sm"
      @update:model-value="(v) => { if (!v) closeReschedule() }"
    >
      <div v-if="reschedulingAppt" class="space-y-4">
        <p class="text-secondary text-sm">
          {{ reschedulingAppt.serviceName }} with {{ reschedulingAppt.workerName }}
        </p>

        <!-- New date. -->
        <div>
          <label class="label" for="reschedule-date">{{ $t('myAccount.newDate') }}</label>
          <input
            id="reschedule-date"
            v-model="rescheduleDate"
            type="date"
            :min="todayIso"
            autocomplete="off"
            class="input w-full"
            @change="onRescheduleDateChange"
          >
        </div>

        <!-- Available slots. -->
        <div v-if="rescheduleLoading" class="text-muted text-sm">{{ $t('myAccount.loadingAvailability') }}</div>
        <div v-else-if="rescheduleDate && rescheduleSlots.length === 0" class="text-muted text-sm">
          {{ $t('myAccount.noTimesAvailable') }}
        </div>
        <div v-else-if="rescheduleSlots.length > 0">
          <span class="label">{{ $t('myAccount.newTime') }}</span>
          <div class="grid grid-cols-4 gap-2 mt-1">
            <button
              v-for="slot in rescheduleSlots"
              :key="slot"
              type="button"
              class="text-sm py-1 rounded border transition-colors"
              :class="rescheduleTime === slot
                ? 'border-gold-500 text-gold-300 bg-gold-500/10'
                : 'border-border text-secondary hover:border-gold-500/50'"
              @click="rescheduleTime = slot"
            >
              {{ slot }}
            </button>
          </div>
        </div>
      </div>

      <template #footer>
        <button type="button" class="btn-ghost" @click="closeReschedule">{{ $t('common.cancel') }}</button>
        <button
          type="button"
          class="btn-primary"
          :disabled="!rescheduleTime || rescheduleSaving"
          @click="confirmReschedule"
        >
          {{ rescheduleSaving ? 'Saving…' : 'Confirm' }}
        </button>
      </template>
    </UiModal>

    <!-- ── Leave a review modal ── -->
    <UiModal
      :model-value="reviewingAppt !== null"
      :title="$t('myAccount.leaveReview')"
      size="sm"
      @update:model-value="(v) => { if (!v) closeReview() }"
    >
      <div v-if="reviewingAppt" class="space-y-4">
        <p class="text-secondary text-sm">
          {{ reviewingAppt.serviceName }} with {{ reviewingAppt.workerName }}
        </p>

        <!-- Star picker. -->
        <div>
          <span class="label">{{ $t('myAccount.rating') }}</span>
          <div class="flex gap-1 mt-1" role="radiogroup" :aria-label="$t('myAccount.rating')">
            <button
              v-for="n in 5"
              :key="n"
              type="button"
              class="text-2xl leading-none transition-colors"
              :class="n <= reviewForm.rating ? 'text-gold-400' : 'text-muted hover:text-gold-500/50'"
              :aria-pressed="n <= reviewForm.rating"
              :aria-label="$t('myAccount.starsAria', { count: n }, n)"
              @click="reviewForm.rating = n"
            >★</button>
          </div>
        </div>

        <!-- Comment. -->
        <div>
          <label class="label" for="review-comment">{{ $t('myAccount.commentOptional') }}</label>
          <textarea
            id="review-comment"
            v-model="reviewForm.comment"
            rows="3"
            maxlength="1000"
            class="input w-full"
            :placeholder="$t('myAccount.howWasVisit')"
          />
        </div>
      </div>

      <template #footer>
        <button type="button" class="btn-ghost" @click="closeReview">{{ $t('common.cancel') }}</button>
        <button
          type="button"
          class="btn-primary"
          :disabled="reviewForm.rating < 1 || submittingReview"
          @click="submitReview"
        >
          {{ submittingReview ? 'Submitting…' : 'Submit review' }}
        </button>
      </template>
    </UiModal>
  </div>
</template>
