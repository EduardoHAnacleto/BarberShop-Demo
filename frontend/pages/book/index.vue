<script setup lang="ts">
// Booking flow page: 3-step stepper (service → worker/time → confirm).
// Pre-selects a service when `serviceId` is present in the query string.
// Bookable slots come from the server-side availability endpoint, which
// accounts for the day's schedule, closures, existing bookings, the service
// duration and same-day lead time — no client-side slot math and no need to
// download other customers' appointments.
// See sprint plan S5.2 / Sprint070726 §3.1 for the full specification.
import type { Service, Worker, WorkerRatingSummary } from '~/types'
import { AppointmentStatus } from '~/types'

definePageMeta({ layout: 'default' })

const router = useRouter()
const route = useRoute()
const { api } = useApi()
const toast = useToast()
const { isLoggedIn, userId, userEmail } = useAuth()
const { onAppointmentsChanged } = useSignalR()
const { t } = useI18n()

// ── Step management ───────────────────────────────────────────────────────────

const STEP_LABELS = computed(() => [t('booking.stepService'), t('booking.stepWorkerTime'), t('booking.stepConfirm')])
const step = ref(1)

// ── Step 1 state ──────────────────────────────────────────────────────────────

const services = ref<Service[]>([])
const servicesLoading = ref(true)
const selectedService = ref<Service | null>(null)

// ── Step 2 state ──────────────────────────────────────────────────────────────

const workers = ref<Worker[]>([])
const workersLoading = ref(false)
const selectedWorker = ref<Worker | null>(null)

// Aggregate rating per worker id, shown as a star badge on each worker card.
// Fetched once on mount — a handful of workers, so a single bulk call beats
// one request per card.
const ratings = ref<Record<number, WorkerRatingSummary>>({})

const selectedDate = ref('')
const loadingSchedule = ref(false)
const dayIsClosed = ref(false)

// Bookable slots for the selected worker+date+service, as returned by the
// server-side availability endpoint.
const timeSlots = ref<string[]>([])

const selectedTime = ref('')

// True once the selected day's availability has loaded and come back open
// with zero slots — as opposed to closed. Only then does "Join waitlist" make
// sense (a closed day will never free up a slot).
const dayIsFullyBooked = computed(
  () => !dayIsClosed.value && !loadingSchedule.value && selectedDate.value !== '' && timeSlots.value.length === 0,
)
const joiningWaitlist = ref(false)
const joinedWaitlistDates = ref(new Set<string>())

// ── Step 3 state ──────────────────────────────────────────────────────────────

const submitting = ref(false)

// ID of the logged-in user's linked customer record.
// When set, the booking flow skips customer creation and reuses this record —
// and the confirm step shows that record's contact details read-only, because
// anything typed there would not be used (see StepConfirm).
const existingCustomerId = ref<number | null>(null)

// The customer record this page created on an earlier attempt, the contact
// details it was created with, and the booking token the API issued with it.
// Reused only while the details are unchanged.
//
// The token is the API's proof that this visit created that customer: without
// it, an anonymous caller could book (and so mail confirmations and reminders
// to) any existing customer just by sending their id. It travels with the
// record because it belongs to it — a reused record books with its own token,
// a new record with the new one. Null when the API issues none (staff callers,
// who need none).
let createdCustomer: { id: number; contactKey: string; bookingToken: string | null } | null = null

// Whether an error from the appointment POST is the API refusing the booking
// token: missing, expired, or not the one issued for this customer. There is
// no other 403 on that endpoint, so the status says it — the body is the API's
// own English sentence and is not shown.
function isBookingTokenRefusal(err: unknown): boolean {
  return (err as { response?: { status?: number } })?.response?.status === 403
}

// Identity of the contact details as typed, for comparing attempts. Email is
// case-insensitive; surrounding whitespace is not a correction.
function contactKey(payload: { name: string; email: string; phone: string }): string {
  return JSON.stringify([payload.name.trim(), payload.email.trim().toLowerCase(), payload.phone.trim()])
}

// Pre-filled contact values resolved from the logged-in customer's profile.
const prefill = reactive({ name: '', email: '', phone: '' })

// ── Navigation helpers ────────────────────────────────────────────────────────

// Whether the user may advance past the current step.
const canAdvance = computed<boolean>(() => {
  if (step.value === 1) return selectedService.value !== null
  if (step.value === 2) {
    // The worker must still be in the current roster, not merely non-null:
    // the roster is refetched whenever the service changes, and a stale
    // selection would otherwise sail through to the confirmation step.
    return (
      selectedWorker.value !== null
      && workers.value.some((w) => w.id === selectedWorker.value?.id)
      && selectedDate.value !== ''
      && selectedTime.value !== ''
    )
  }
  return false
})

function goNext(): void {
  if (!canAdvance.value) return
  step.value++
}

function goBack(): void {
  if (step.value > 1) step.value--
}

// Mirror the current step into the URL.
//
// Without this the wizard was invisible to history: on step 2 the browser's
// Back gesture — which on mobile is the edge swipe people use constantly —
// left the booking flow entirely and returned to the landing page, discarding
// everything selected so far. router.replace (not push) keeps one history
// entry per visit while still letting the route reflect where the user is.
watch(step, (value) => {
  router.replace({ query: { ...route.query, step: String(value) } })
})

// Restores the step from the URL on load, clamped to what the current
// selections can actually support: a bookmarked or reloaded ?step=3 has no
// service or worker behind it, and dropping the user straight into the
// confirmation screen with empty state would be worse than starting over.
function restoreStepFromQuery(): void {
  const requested = Number(route.query.step)
  if (!Number.isInteger(requested) || requested < 1 || requested > 3) return

  let allowed = 1
  if (selectedService.value) allowed = 2
  if (selectedService.value && selectedWorker.value && selectedDate.value && selectedTime.value) {
    allowed = 3
  }
  step.value = Math.min(requested, allowed)
}

// ── Service selection ─────────────────────────────────────────────────────────

function selectService(serviceId: number): void {
  const next = services.value.find((s) => s.id === serviceId) ?? null
  if (next?.id === selectedService.value?.id) return

  selectedService.value = next

  // Reset everything downstream, exactly as selectWorker does. Without this,
  // going back to step 1 and picking a different service kept the previously
  // chosen worker, date and time — all computed for the old service's duration
  // and its own roster. The worker list is refetched and the old worker drops
  // out of it, but selectedWorker is a separate ref and still pointed at them,
  // so canAdvance stayed true while the step-2 UI rendered neither a date
  // picker nor a time grid. "Continue" was lit on an empty screen, and step 3
  // would then confirm a 2-hour service with a barber who does not perform it,
  // in a slot sized for 30 minutes.
  selectedWorker.value = null
  workers.value = []
  selectedDate.value = ''
  selectedTime.value = ''
  dayIsClosed.value = false
  timeSlots.value = []
}

// ── Worker selection ──────────────────────────────────────────────────────────

// Monotonic request counter for the roster, same idea as the availability
// guard below. Going to step 2, back, picking another service and forward
// again leaves two roster requests in flight; the older one used to win by
// finishing last, listing barbers for the previous service under the current
// one, and whichever finished first switched the spinner off for both.
let workersRequestId = 0

async function fetchWorkersByService(serviceId: number): Promise<void> {
  const requestId = ++workersRequestId
  workersLoading.value = true
  try {
    const roster = await api.workers.workersByService(serviceId)
    // Superseded, or the service changed while we waited: drop it.
    if (requestId !== workersRequestId || selectedService.value?.id !== serviceId) return
    workers.value = roster
  } catch (err: unknown) {
    if (requestId !== workersRequestId) return
    toast.error(apiErrorMessage(err, t('booking.failedToLoadWorkers')))
  } finally {
    if (requestId === workersRequestId) workersLoading.value = false
  }
}

function selectWorker(workerId: number): void {
  selectedWorker.value = workers.value.find((w) => w.id === workerId) ?? null
  // Reset all downstream state when the worker changes.
  selectedDate.value = ''
  selectedTime.value = ''
  dayIsClosed.value = false
  timeSlots.value = []
}

// ── Availability fetching ──────────────────────────────────────────────────────

// Fetches (or re-fetches) the server-computed availability for the current
// worker/date/service selection. Preserves the chosen time if it is still free.
// Monotonic request counter. Availability responses are applied only if they
// belong to the most recent request: the user can change day or barber while a
// slower earlier call is still in flight, and every hub push
// (any other customer booking anything) fires another concurrent call. Without
// this guard a stale response overwrote the grid with another day's slots while
// the picker showed the new date, and loadingSchedule had already gone false —
// so nothing on screen suggested the times were wrong.
let availabilityRequestId = 0

async function loadAvailability(): Promise<void> {
  if (!selectedDate.value || !selectedWorker.value || !selectedService.value) return

  const requestId = ++availabilityRequestId
  const forDate = selectedDate.value
  const forWorkerId = selectedWorker.value.id
  const forServiceId = selectedService.value.id

  loadingSchedule.value = true
  try {
    const result = await api.workers.availability(forWorkerId, forDate, forServiceId)

    // Superseded, or the selection moved on while we waited: drop it.
    if (requestId !== availabilityRequestId) return
    if (forDate !== selectedDate.value || forWorkerId !== selectedWorker.value?.id) return

    timeSlots.value = result.slots
    // If someone booked the slot this user had selected, clear it so they
    // cannot submit a now-unavailable time.
    if (selectedTime.value && !result.slots.includes(selectedTime.value)) {
      selectedTime.value = ''
    }
    // An open day with no returned slots reads as "fully booked" rather than
    // "closed"; the server tells us which one this is.
    dayIsClosed.value = !result.isOpen
  } catch (err: unknown) {
    if (requestId !== availabilityRequestId) return
    toast.error(apiErrorMessage(err, t('booking.failedToLoadAvailability')))
    dayIsClosed.value = true
  } finally {
    // Only the newest request owns the loading flag, so an old response
    // resolving late cannot clear the spinner for the one still running.
    if (requestId === availabilityRequestId) loadingSchedule.value = false
  }
}

async function handleDateChange(date: string): Promise<void> {
  selectedDate.value = date
  selectedTime.value = ''
  dayIsClosed.value = false
  timeSlots.value = []
  if (!date) return
  await loadAvailability()
}

// Whether the caller has already joined the waitlist for the worker+date
// currently selected (tracked client-side for this session's UI state).
const isOnWaitlistForSelection = computed(() =>
  selectedWorker.value && selectedDate.value
    ? joinedWaitlistDates.value.has(`${selectedWorker.value.id}:${selectedDate.value}`)
    : false,
)

// Joining requires an account (the entry is tied to the caller's customer
// record so we know who to email) — send anonymous visitors to log in first
// rather than let the request 401.
async function handleJoinWaitlist(): Promise<void> {
  if (!selectedWorker.value || !selectedDate.value || !selectedService.value) return

  if (!isLoggedIn.value) {
    toast.error(t('booking.signInToJoinWaitlist'))
    await router.push({ path: '/login', query: { redirect: route.fullPath } })
    return
  }

  joiningWaitlist.value = true
  try {
    await api.waitlist.join({
      workerId: selectedWorker.value.id,
      serviceId: selectedService.value.id,
      preferredDate: selectedDate.value,
    })
    joinedWaitlistDates.value.add(`${selectedWorker.value.id}:${selectedDate.value}`)
    toast.success(t('booking.joinedWaitlist'))
  } catch (err: unknown) {
    toast.error(apiErrorMessage(err, t('booking.couldNotJoinWaitlist')))
  } finally {
    joiningWaitlist.value = false
  }
}

// Live updates: when any appointment changes on the server, refresh the slots
// for the day being viewed so two users cannot grab the same time.
// useRealtimePage is client-only, which is what makes this safe to call during
// setup — a WebSocket is meaningless, and unsupported by the SignalR client,
// during SSR.
useRealtimePage(() =>
  onAppointmentsChanged(() => {
    if (selectedDate.value) loadAvailability()
  }),
)

// ── Booking submission ────────────────────────────────────────────────────────

async function handleConfirm(
  payload: { name: string; email: string; phone: string; repeatWeeks?: number },
): Promise<void> {
  if (!selectedService.value || !selectedWorker.value || !selectedDate.value || !selectedTime.value) {
    return
  }

  submitting.value = true
  // Set once the customer is settled, so a 403 is read as a refused token only
  // when it answered the appointment POST for a record this page created.
  let bookingForCreatedCustomer = false
  try {
    // 1. Reuse the logged-in customer's record when available; otherwise create one.
    //    A client booking for their own linked record needs no booking token;
    //    a record this page created books with the token issued for it.
    let customerId: number
    let bookingToken: string | null = null
    const key = contactKey(payload)
    if (existingCustomerId.value !== null) {
      customerId = existingCustomerId.value
    } else if (createdCustomer && createdCustomer.contactKey === key) {
      customerId = createdCustomer.id
      bookingToken = createdCustomer.bookingToken
    } else {
      const customer = await api.customers.create({
        name: payload.name,
        email: payload.email,
        phoneNumber: payload.phone,
      })
      customerId = customer.id
      bookingToken = customer.bookingToken ?? null
      // Remember it. The appointment POST below can still fail — most commonly
      // a 409 when someone takes the slot first — and the customer record has
      // already been written by then. Without this, every retry created
      // another duplicate: four attempts at four different times left four
      // Customer rows for one person, three of them orphaned with no
      // appointment, skewing the new-customer report and duplicating marketing.
      //
      // Keyed by the contact details it was created with. It used to be reused
      // unconditionally, so a retry with a corrected email or phone (a typo
      // noticed after the 409) silently booked under the first, wrong record:
      // the confirmation and reminders went to the address the customer had
      // just fixed. A visitor cannot edit a customer record, so changed
      // details get a fresh one.
      createdCustomer = { id: customer.id, contactKey: key, bookingToken }
    }

    // Sent only when there is one: the linked-record and staff cases have none.
    const proof = bookingToken ? { bookingToken } : {}
    bookingForCreatedCustomer = existingCustomerId.value === null

    // 2. Build the ISO scheduledFor string from the selected date + time.
    const scheduledFor = `${selectedDate.value}T${selectedTime.value}:00`

    // 3. Create the appointment(s). The backend validates worker+customer
    //    conflicts as a final guard; the frontend already filters worker slot
    //    conflicts. A "repeat weekly" request books a whole series in one call.
    let firstAppointmentId: number
    let recurringSummary: { createdCount: number; skippedCount: number } | null = null

    if (payload.repeatWeeks && payload.repeatWeeks > 1) {
      const result = await api.appointments.createRecurring({
        customerId,
        workerId: selectedWorker.value.id,
        serviceId: selectedService.value.id,
        scheduledFor,
        repeatWeeks: payload.repeatWeeks,
        ...proof,
      })
      // Every week conflicted: nothing was booked. Sending the user to the
      // success page anyway showed "Appointment #0" (the `?? 0` stringified to
      // "0", which is truthy in the template's v-if) with no explanation of the
      // skipped dates, so they left believing they had a booking.
      if (result.created.length === 0) {
        toast.error(t('booking.recurringAllSkipped'))
        submitting.value = false
        return
      }
      firstAppointmentId = result.created[0]!.id
      recurringSummary = { createdCount: result.created.length, skippedCount: result.skippedDates.length }
    } else {
      const appointment = await api.appointments.create({
        customerId,
        workerId: selectedWorker.value.id,
        serviceId: selectedService.value.id,
        scheduledFor,
        status: AppointmentStatus.Scheduled,
        ...proof,
      })
      firstAppointmentId = appointment.id
    }

    // Pass the essentials so the success page can offer an "add to calendar"
    // action without an extra fetch.
    await router.push({
      path: '/book/success',
      query: {
        appointmentId: String(firstAppointmentId),
        service: selectedService.value.name,
        worker: selectedWorker.value.name,
        scheduledFor,
        duration: String(selectedService.value.duration),
        ...(recurringSummary
          ? {
              createdCount: String(recurringSummary.createdCount),
              skippedCount: String(recurringSummary.skippedCount),
            }
          : {}),
      },
    })
  } catch (err: unknown) {
    if (bookingForCreatedCustomer && isBookingTokenRefusal(err)) {
      // The API no longer accepts the token this page holds for the record —
      // most likely it expired while the visitor sat on a failed attempt.
      // Forget the record, so the next Confirm creates a fresh one and gets a
      // fresh token; reusing it would only be refused again, every time.
      createdCustomer = null
      toast.error(t('booking.contactDetailsNotConfirmed'))
    } else {
      toast.error(apiErrorMessage(err, t('booking.bookingFailed')))
    }
  } finally {
    submitting.value = false
  }
}

// ── Watch step transitions ────────────────────────────────────────────────────

// When step advances to 2, load workers for the selected service.
watch(step, async (newStep) => {
  if (newStep === 2 && selectedService.value) {
    await fetchWorkersByService(selectedService.value.id)
  }
})

// ── Lifecycle ─────────────────────────────────────────────────────────────────

onMounted(async () => {
  try {
    services.value = await api.services.all()
  } catch (err: unknown) {
    toast.error(apiErrorMessage(err, t('booking.failedToLoadServices')))
  } finally {
    servicesLoading.value = false
  }

  // Best-effort: star badges are a nice-to-have, never block booking on them.
  try {
    const summary = await api.reviews.summary()
    ratings.value = Object.fromEntries(summary.map((r) => [r.workerId, r]))
  } catch {
    // Ignore — worker cards simply render "No reviews".
  }

  // Pre-select service from query param (e.g. /book?serviceId=3).
  const qId = Number(route.query.serviceId)
  if (qId) {
    const match = services.value.find((s) => s.id === qId)
    if (match) selectedService.value = match
  }

  // Now that the service is known, honour ?step= if it is reachable.
  restoreStepFromQuery()

  // Resolve the logged-in customer's profile to pre-fill step 3.
  // Non-fatal: if this fails the form is left empty for manual input.
  if (isLoggedIn.value && userId.value) {
    try {
      const user = await api.users.me()
      if (user.customerId) {
        existingCustomerId.value = user.customerId
        const customer = await api.customers.me()
        prefill.name = customer.name
        prefill.email = customer.email
        prefill.phone = customer.phoneNumber
      } else {
        // No linked customer yet — at least pre-fill the email from the JWT.
        prefill.email = userEmail.value ?? ''
      }
    } catch {
      // Silently ignore; the user can fill in the form manually.
    }
  }
})
</script>

<template>
  <div class="min-h-screen">
    <!-- Sticky navigation. -->
    <LayoutPublicNavbar />

    <div class="max-w-2xl mx-auto px-4 py-12">
      <!-- Page header. -->
      <div class="mb-8">
        <h1 class="font-display text-3xl text-primary mb-1">{{ $t('booking.pageTitle') }}</h1>
        <p class="text-secondary text-sm">{{ $t('booking.pageSubtitle') }}</p>
      </div>

      <!-- Step indicator. -->
      <div class="mb-10">
        <BookingStepper :current-step="step" :steps="STEP_LABELS" />
      </div>

      <!-- Step panels. -->
      <BookingStepService
        v-if="step === 1"
        :services="services"
        :selected-id="selectedService?.id ?? null"
        :loading="servicesLoading"
        @select="selectService"
      />

      <BookingStepWorkerTime
        v-else-if="step === 2"
        :workers="workers"
        :loading-workers="workersLoading"
        :ratings="ratings"
        :selected-worker-id="selectedWorker?.id ?? null"
        :selected-date="selectedDate"
        :day-is-closed="dayIsClosed"
        :day-is-fully-booked="dayIsFullyBooked"
        :loading-schedule="loadingSchedule"
        :time-slots="timeSlots"
        :selected-time="selectedTime"
        :on-waitlist="isOnWaitlistForSelection"
        :joining-waitlist="joiningWaitlist"
        @select-worker="selectWorker"
        @select-date="handleDateChange"
        @select-time="(t) => (selectedTime = t)"
        @join-waitlist="handleJoinWaitlist"
      />

      <BookingStepConfirm
        v-else-if="step === 3 && selectedService && selectedWorker"
        :service="selectedService"
        :worker="selectedWorker"
        :selected-date="selectedDate"
        :selected-time="selectedTime"
        :submitting="submitting"
        :prefill="prefill"
        :contact-locked="existingCustomerId !== null"
        @confirm="handleConfirm"
      />

      <!-- Navigation buttons (not shown on step 3 — the form has its own submit). -->
      <div v-if="step < 3" class="flex items-center justify-between mt-8">
        <button v-if="step > 1" type="button" class="btn-ghost" @click="goBack">
          ← {{ $t('booking.back') }}
        </button>
        <span v-else />
        <button type="button" class="btn-primary" :disabled="!canAdvance" @click="goNext">
          {{ $t('booking.continue') }} →
        </button>
      </div>

      <!-- Back button on step 3 (sits above the form's own Confirm submit). -->
      <div v-if="step === 3" class="mt-4">
        <button type="button" class="btn-ghost text-sm" @click="goBack">← {{ $t('booking.back') }}</button>
      </div>
    </div>
  </div>
</template>
