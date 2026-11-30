<script setup lang="ts">
// Admin appointments management page.
// Provides a filterable table, batch delay/cancel, and create/edit modal.
// See sprint plan S2.2 for the full spec.
import dayjs from 'dayjs'
import { AppointmentStatus } from '~/types'
// Worker is imported explicitly because the DOM lib declares a global of the
// same name: without this, the annotation below silently resolves to the web
// worker type instead of the domain model.
import type { Appointment, AppointmentRequest, Worker } from '~/types'

definePageMeta({ layout: 'admin', middleware: 'admin' })

// ── Stores ─────────────────────────────────────────────────────────────────

const appointmentsStore = useAppointmentsStore()
const workersStore = useWorkersStore()
const customersStore = useCustomersStore()
const servicesStore = useServicesStore()

const { items, loading, error } = storeToRefs(appointmentsStore)

// ── Filter state ───────────────────────────────────────────────────────────

// Free-text search applied across customerName, workerName, serviceName.
const searchQuery = ref('')

// Status filter; empty string means "show all".
const statusFilter = ref<string>('')

// Worker filter; 0 means "show all".
const workerFilter = ref<number>(0)

// Date range filters; empty string means no boundary.
const dateStart = ref('')
const dateEnd = ref('')

// Computed list after all active filters are applied.
const filtered = computed(() => {
  const q = searchQuery.value.toLowerCase()
  return items.value.filter((a) => {
    // Text match across three name fields.
    if (q && !a.customerName.toLowerCase().includes(q) &&
        !a.workerName.toLowerCase().includes(q) &&
        !a.serviceName.toLowerCase().includes(q)) return false

    // Status match.
    if (statusFilter.value !== '' && a.status !== Number(statusFilter.value)) return false

    // Worker match.
    if (workerFilter.value !== 0 && a.workerId !== workerFilter.value) return false

    // Date range lower bound.
    if (dateStart.value && dayjs(a.scheduledFor).isBefore(dayjs(dateStart.value))) return false

    // Date range upper bound.
    if (dateEnd.value && dayjs(a.scheduledFor).isAfter(dayjs(dateEnd.value).endOf('day'))) return false

    return true
  })
})

// ── Sort + pagination ──────────────────────────────────────────────────────
// Paged like the other admin tables. This one used to render every booking
// the shop ever had, so the page got slower with each one: at 1,650 rows
// every save and every realtime push re-rendered all of them, and the browser
// stalled for seconds at a time. Batch selection follows what is on screen
// (see selectedVisible), so a row hidden behind "Show more" is never acted
// on and the count in the action bar is always the rows that will be.
type ApptSortKey = 'customer' | 'worker' | 'service' | 'scheduled' | 'status'

const PAGE_SIZE = 50

const { sortKey, sortDir, toggleSort, sorted, paginated, loadMore } =
  useSortableList<Appointment, ApptSortKey>(filtered, {
    // workerFilter too: without it, picking another barber kept whatever
    // page depth the previous one had been read to.
    resetOn: [searchQuery, statusFilter, workerFilter, dateStart, dateEnd],
    defaultKey: 'scheduled',
    pageSize: PAGE_SIZE,
    comparators: {
      customer: (a, b, d) => d * a.customerName.localeCompare(b.customerName),
      worker: (a, b, d) => d * a.workerName.localeCompare(b.workerName),
      service: (a, b, d) => d * a.serviceName.localeCompare(b.serviceName),
      scheduled: (a, b, d) =>
        d * (new Date(a.scheduledFor).getTime() - new Date(b.scheduledFor).getTime()),
      status: (a, b, d) => d * (a.status - b.status),
    },
  })
// ── Batch selection ─────────────────────────────────────────────────────────

// IDs of the currently selected rows.
const selected = ref<number[]>([])

// Selection is scoped to what is on screen. Without this the ids survived a
// filter change while the action bar kept showing the old count: select all 12
// of one barber's appointments, switch the filter to another barber, press
// "Cancel all", and the confirmation dialog said "12 appointment(s)" — then
// cancelled the twelve that were no longer visible. Twelve real customers,
// no undo.
watch([searchQuery, statusFilter, workerFilter, dateStart, dateEnd], () => {
  selected.value = []
})

// Defence in depth for the actions themselves: even if a row leaves the
// rows on screen some other way (a filter, a sort that starts the page over,
// a refresh that drops it), only what the operator can currently see is ever
// acted upon.
const visibleIds = computed(() => new Set(paginated.value.map((a) => a.id)))

const selectedVisible = computed(() =>
  selected.value.filter((id) => visibleIds.value.has(id)),
)

// True when every row on screen is selected.
const allSelected = computed(() =>
  paginated.value.length > 0 && paginated.value.every((a) => selected.value.includes(a.id)),
)

// Selects every row on screen, or clears the selection. Not the rows behind
// "Show more": those are not on screen, so they are not the operator's
// selection to act on.
function toggleAll(): void {
  if (allSelected.value) {
    selected.value = []
  } else {
    selected.value = paginated.value.map((a) => a.id)
  }
}

function toggleRow(id: number): void {
  if (selected.value.includes(id)) {
    selected.value = selected.value.filter((x) => x !== id)
  } else {
    selected.value = [...selected.value, id]
  }
}

// ── Create / Edit modal ────────────────────────────────────────────────────

const showModal = ref(false)

// The appointment being edited; null when creating a new one.
const editing = ref<Appointment | null>(null)

// Reactive form bound to the modal inputs.
const form = reactive<AppointmentRequest>({
  workerId: 0,
  customerId: 0,
  serviceId: 0,
  scheduledFor: '',
  status: AppointmentStatus.Scheduled,
  extraDetails: '',
})

const saving = ref(false)

// Opens the modal in create mode with a blank form.
function openCreate(): void {
  editing.value = null
  Object.assign(form, {
    workerId: 0,
    customerId: 0,
    serviceId: 0,
    scheduledFor: '',
    status: AppointmentStatus.Scheduled,
    extraDetails: '',
  })
  showModal.value = true
}

// Opens the modal pre-filled with the given appointment's data.
function openEdit(a: Appointment): void {
  editing.value = a
  Object.assign(form, {
    workerId: a.workerId,
    customerId: a.customerId,
    serviceId: a.serviceId,
    scheduledFor: a.scheduledFor.slice(0, 16),
    status: a.status,
    extraDetails: a.extraDetails ?? '',
  })
  showModal.value = true
}

// Validates required fields before submitting.
const formValid = computed(
  () => form.workerId > 0 && form.customerId > 0 && form.serviceId > 0 && form.scheduledFor !== '',
)

async function saveAppointment(): Promise<void> {
  if (!formValid.value) return
  saving.value = true
  const ok = editing.value
    ? await appointmentsStore.update(editing.value.id, { ...form })
    : await appointmentsStore.create({ ...form })
  saving.value = false
  if (ok) {
    showModal.value = false
    await appointmentsStore.fetchAll()
  }
}

// ── Delay modal ─────────────────────────────────────────────────────────────

const showDelayModal = ref(false)
const delayMinutes = ref(30)
const delaying = ref(false)

async function confirmDelay(): Promise<void> {
  delaying.value = true
  const ok = await appointmentsStore.delayMany([...selectedVisible.value], delayMinutes.value)
  delaying.value = false
  if (ok) {
    showDelayModal.value = false
    selected.value = []
    await appointmentsStore.fetchAll()
  }
}

// ── Cancel confirmation ────────────────────────────────────────────────────

const showCancelDialog = ref(false)
const cancelTarget = ref<Appointment | null>(null)

function promptCancel(a: Appointment): void {
  cancelTarget.value = a
  showCancelDialog.value = true
}

async function confirmCancel(): Promise<void> {
  if (!cancelTarget.value) return
  const ok = await appointmentsStore.remove(cancelTarget.value.id)
  if (ok) {
    showCancelDialog.value = false
    cancelTarget.value = null
    await appointmentsStore.fetchAll()
  }
}

// ── Batch cancel ────────────────────────────────────────────────────────────

const showBatchCancelDialog = ref(false)
const cancelling = ref(false)

async function confirmBatchCancel(): Promise<void> {
  cancelling.value = true
  const ok = await appointmentsStore.cancelMany([...selectedVisible.value])
  cancelling.value = false
  if (ok) {
    showBatchCancelDialog.value = false
    selected.value = []
    await appointmentsStore.fetchAll()
  }
}

// ── Modal select options ───────────────────────────────────────────────────

const customerOptions = computed(() =>
  customersStore.items.map((c) => ({ id: c.id, label: c.name })),
)

// When a service is already selected, only show workers that perform it.
// Service ids a worker performs, read from the field the API actually fills.
//
// `servicesId` is write-only: the admin form posts it when saving a worker,
// but every read of /workers returns the selection as `providedServices` and
// leaves `servicesId` an empty array. Filtering on `servicesId` therefore
// matched nothing — picking a worker emptied the service list, and no
// appointment could be created from this page at all. pages/admin/workers.vue
// already derived its form state from `providedServices`; this page did not.
function serviceIdsOf(worker: Worker): number[] {
  return worker.providedServices.map((s) => s.id)
}

const workerOptions = computed(() => {
  const base = workersStore.items
  if (form.serviceId > 0) {
    return base
      .filter((w) => serviceIdsOf(w).includes(form.serviceId))
      .map((w) => ({ id: w.id, label: w.name }))
  }
  return base.map((w) => ({ id: w.id, label: w.name }))
})

// When a worker is already selected, only show services that worker performs.
const serviceOptions = computed(() => {
  const base = servicesStore.items
  if (form.workerId > 0) {
    const worker = workersStore.items.find((w) => w.id === form.workerId)
    if (worker) {
      return base
        .filter((s) => serviceIdsOf(worker).includes(s.id))
        .map((s) => ({ id: s.id, label: s.name }))
    }
  }
  return base.map((s) => ({ id: s.id, label: s.name }))
})

// When worker changes, reset service if the current one is no longer available.
watch(() => form.workerId, (newId) => {
  if (newId === 0) return
  const worker = workersStore.items.find((w) => w.id === newId)
  if (worker && form.serviceId > 0 && !serviceIdsOf(worker).includes(form.serviceId)) {
    form.serviceId = 0
  }
})

// When service changes, reset worker if the current one doesn't perform it.
watch(() => form.serviceId, (newId) => {
  if (newId === 0) return
  if (form.workerId > 0) {
    const worker = workersStore.items.find((w) => w.id === form.workerId)
    if (worker && !serviceIdsOf(worker).includes(newId)) {
      form.workerId = 0
    }
  }
})

// ── Lifecycle ───────────────────────────────────────────────────────────────

// Load all data in parallel on mount; subscribe to real-time updates.
// Subscribed during setup, before any await, so navigating away mid-load
// cannot leave an unremovable listener behind. See useRealtimePage.
useRealtimePage(() => appointmentsStore.subscribeRealtime())

onMounted(() => {
  void Promise.all([
    appointmentsStore.fetchAll(),
    workersStore.fetchAll(),
    customersStore.fetchAll(),
    servicesStore.fetchAll(),
  ])
})
</script>

<template>
  <div class="p-6 space-y-6">

    <!--
      Load failure, surfaced instead of falling through to the empty state.
      Without this an API outage read as "no records", which the operator has
      no way to distinguish from a genuinely empty table.
    -->
    <UiErrorState :message="error" @retry="appointmentsStore.fetchAll()" />
    <!-- Page header -->
    <div class="flex items-center justify-between">
      <h1 class="font-display text-2xl text-primary">Appointments</h1>
      <button class="btn-primary btn-sm" @click="openCreate">
        <SidebarIcon icon="plus" class="w-4 h-4" />
        New appointment
      </button>
    </div>

    <!-- Filter bar -->
    <div class="card flex flex-wrap gap-3">
      <!-- Text search -->
      <div class="relative flex-1 min-w-[180px]">
        <SidebarIcon icon="search" class="absolute left-3 top-1/2 -translate-y-1/2 w-4 h-4 text-muted" />
        <input
          v-model="searchQuery"
          class="input pl-9"
          type="search"
          aria-label="Search appointments"
          placeholder="Search customer, worker, service…"
          autocomplete="off"
        >
      </div>

      <!--
        Status filter. The filter bar is laid out without visible labels, so
        each control carries its own accessible name: a screen reader
        otherwise announces these two selects as just "combo box", with the
        current option as the only clue to what they filter.
      -->
      <select v-model="statusFilter" class="input w-40" aria-label="Filter by status">
        <option value="">All statuses</option>
        <option value="0">Scheduled</option>
        <option value="1">On Going</option>
        <option value="2">Completed</option>
        <option value="3">Cancelled</option>
        <option value="4">Deleted</option>
      </select>

      <!-- Worker filter -->
      <select v-model="workerFilter" class="input w-44" aria-label="Filter by worker">
        <option :value="0">All workers</option>
        <option v-for="w in workersStore.items" :key="w.id" :value="w.id">{{ w.name }}</option>
      </select>

      <!-- Date range -->
      <div class="flex items-center gap-2">
        <label class="label whitespace-nowrap" for="filter-date-from">From</label>
        <input id="filter-date-from" v-model="dateStart" class="input w-36" type="date">
        <label class="label whitespace-nowrap" for="filter-date-to">To</label>
        <input id="filter-date-to" v-model="dateEnd" class="input w-36" type="date">
      </div>
    </div>

    <!-- Batch action bar (slides in when rows are selected) -->
    <Transition name="slide-up">
      <div v-if="selectedVisible.length > 0" class="surface raised rounded-lg px-4 py-3 flex items-center gap-4">
        <span class="text-sm text-secondary font-mono">{{ selectedVisible.length }} selected</span>
        <button class="btn-outline btn-sm" @click="showDelayModal = true">
          <SidebarIcon icon="clock" class="w-4 h-4" />
          Delay
        </button>
        <button class="btn-danger btn-sm" @click="showBatchCancelDialog = true">
          <SidebarIcon icon="x" class="w-4 h-4" />
          Cancel all
        </button>
        <button class="btn-ghost btn-sm ml-auto" @click="selected = []">Clear</button>
      </div>
    </Transition>

    <!-- Appointments table -->
    <div class="table-wrapper">
      <table class="table">
        <thead>
          <tr>
            <!-- Select-all checkbox -->
            <th scope="col" class="w-10">
              <!--
                Named explicitly: a bare checkbox in a table cell has no
                accessible name at all, so every row announced as just
                "checkbox" and the batch bar was unusable without sight of
                the grid. The row ones borrow the customer's name, which is
                the only thing distinguishing one row from the next.
              -->
              <input
                type="checkbox"
                :checked="allSelected"
                :indeterminate="selectedVisible.length > 0 && !allSelected"
                class="accent-gold-500 w-4 h-4 cursor-pointer"
                aria-label="Select all appointments"
                @change="toggleAll"
              >
            </th>
            <th scope="col">
              <button type="button" class="flex items-center gap-1.5 hover:text-primary transition-colors" @click="toggleSort('customer')">
                Customer <UiSortIcon :active="sortKey === 'customer'" :dir="sortDir" />
              </button>
            </th>
            <th scope="col">
              <button type="button" class="flex items-center gap-1.5 hover:text-primary transition-colors" @click="toggleSort('worker')">
                Worker <UiSortIcon :active="sortKey === 'worker'" :dir="sortDir" />
              </button>
            </th>
            <th scope="col">
              <button type="button" class="flex items-center gap-1.5 hover:text-primary transition-colors" @click="toggleSort('service')">
                Service <UiSortIcon :active="sortKey === 'service'" :dir="sortDir" />
              </button>
            </th>
            <th scope="col">
              <button type="button" class="flex items-center gap-1.5 hover:text-primary transition-colors" @click="toggleSort('scheduled')">
                Scheduled <UiSortIcon :active="sortKey === 'scheduled'" :dir="sortDir" />
              </button>
            </th>
            <th scope="col">
              <button type="button" class="flex items-center gap-1.5 hover:text-primary transition-colors" @click="toggleSort('status')">
                Status <UiSortIcon :active="sortKey === 'status'" :dir="sortDir" />
              </button>
            </th>
            <th scope="col" class="w-20">Actions</th>
          </tr>
        </thead>
        <tbody>
          <!-- Skeleton rows while loading -->
          <template v-if="loading">
            <tr v-for="i in 6" :key="i">
              <td colspan="7"><UiSkeleton height="h-12" /></td>
            </tr>
          </template>

          <!-- Empty state -->
          <tr v-else-if="sorted.length === 0">
            <td colspan="7" class="text-center text-muted py-12">No appointments found</td>
          </tr>

          <!-- Data rows -->
          <tr v-for="a in paginated" v-else :key="a.id">
            <td>
              <input
                type="checkbox"
                :checked="selected.includes(a.id)"
                class="accent-gold-500 w-4 h-4 cursor-pointer"
                :aria-label="`Select appointment for ${a.customerName}`"
                @change="toggleRow(a.id)"
              >
            </td>
            <td>{{ a.customerName }}</td>
            <td>{{ a.workerName }}</td>
            <td>{{ a.serviceName }}</td>
            <td class="font-mono text-sm">{{ dayjs(a.scheduledFor).format('MMM DD, HH:mm') }}</td>
            <td><AppointmentsStatusBadge :status="a.status" /></td>
            <td>
              <div class="flex gap-1">
                <button class="btn-icon btn-ghost" aria-label="Edit appointment" @click="openEdit(a)">
                  <SidebarIcon icon="edit" class="w-4 h-4" />
                </button>
                <button class="btn-icon btn-ghost text-red-400" aria-label="Cancel appointment" @click="promptCancel(a)">
                  <SidebarIcon icon="trash" class="w-4 h-4" />
                </button>
              </div>
            </td>
          </tr>
        </tbody>
      </table>
    </div>

    <!-- Pagination footer -->
    <div v-if="sorted.length > 0" class="flex items-center justify-between px-1">
      <span class="text-xs text-muted font-mono">
        Showing {{ paginated.length }} of {{ sorted.length }}
      </span>
      <button
        v-if="paginated.length < sorted.length"
        type="button"
        class="btn-ghost btn-sm"
        @click="loadMore"
      >
        Show {{ PAGE_SIZE }} more
      </button>
    </div>

    <!-- Create / Edit modal -->
    <UiModal v-model="showModal" :title="editing ? 'Edit appointment' : 'New appointment'" size="md">
      <form class="space-y-4" @submit.prevent="saveAppointment">
        <!-- Customer searchable select -->
        <div class="form-group">
          <label class="label" for="appt-customer">Customer</label>
          <UiSearchSelect
            v-model="form.customerId"
            :options="customerOptions"
            placeholder="Select customer…"
            input-id="appt-customer"
          />
        </div>

        <!-- Worker searchable select -->
        <div class="form-group">
          <label class="label" for="appt-worker">Worker</label>
          <UiSearchSelect
            v-model="form.workerId"
            :options="workerOptions"
            placeholder="Select worker…"
            input-id="appt-worker"
          />
        </div>

        <!-- Service searchable select -->
        <div class="form-group">
          <label class="label" for="appt-service">Service</label>
          <UiSearchSelect
            v-model="form.serviceId"
            :options="serviceOptions"
            placeholder="Select service…"
            input-id="appt-service"
          />
        </div>

        <!-- Date & time -->
        <div class="form-group">
          <label class="label" for="appt-date">Date & time</label>
          <input id="appt-date" v-model="form.scheduledFor" class="input" type="datetime-local" autocomplete="off" required>
        </div>

        <!-- Status (edit only) -->
        <div v-if="editing" class="form-group">
          <label class="label" for="appt-status">Status</label>
          <select id="appt-status" v-model="form.status" class="input" autocomplete="off">
            <option :value="AppointmentStatus.Scheduled">Scheduled</option>
            <option :value="AppointmentStatus.OnGoing">On Going</option>
            <option :value="AppointmentStatus.Completed">Completed</option>
            <option :value="AppointmentStatus.Cancelled">Cancelled</option>
          </select>
        </div>

        <!-- Extra details -->
        <div class="form-group">
          <label class="label" for="appt-details">Extra details</label>
          <textarea id="appt-details" v-model="form.extraDetails" class="input" rows="3" autocomplete="off" />
        </div>
      </form>

      <template #footer>
        <button class="btn-ghost btn-sm" @click="showModal = false">Cancel</button>
        <button
          class="btn-primary btn-sm"
          :disabled="!formValid || saving"
          @click="saveAppointment"
        >
          <span v-if="saving" class="w-4 h-4 border-2 border-obsidian-950/40 border-t-obsidian-950 rounded-full animate-spin" />
          {{ saving ? 'Saving…' : 'Save' }}
        </button>
      </template>
    </UiModal>

    <!-- Delay modal -->
    <UiModal v-model="showDelayModal" title="Delay appointments" size="sm">
      <div class="space-y-4">
        <p class="text-sm text-secondary">
          Shift {{ selectedVisible.length }} selected appointment(s) forward by:
        </p>
        <div class="form-group">
          <label class="label" for="delay-minutes">Minutes (5–480)</label>
          <input
            id="delay-minutes"
            v-model.number="delayMinutes"
            class="input"
            type="number"
            min="5"
            max="480"
            autocomplete="off"
          >
        </div>
      </div>

      <template #footer>
        <button class="btn-ghost btn-sm" @click="showDelayModal = false">Cancel</button>
        <button class="btn-primary btn-sm" :disabled="delaying" @click="confirmDelay">
          <span v-if="delaying" class="w-4 h-4 border-2 border-obsidian-950/40 border-t-obsidian-950 rounded-full animate-spin" />
          {{ delaying ? 'Delaying…' : 'Confirm' }}
        </button>
      </template>
    </UiModal>

    <!-- Single cancel confirmation -->
    <UiConfirmDialog
      v-model="showCancelDialog"
      title="Cancel appointment"
      :message="cancelTarget
        ? `This will cancel ${cancelTarget.customerName}'s appointment with ${cancelTarget.workerName}.`
        : ''"
      confirm-label="Cancel appointment"
      :dangerous="true"
      @confirm="confirmCancel"
    />

    <!-- Batch cancel confirmation -->
    <UiConfirmDialog
      v-model="showBatchCancelDialog"
      title="Cancel all selected"
      :message="`This will cancel ${selectedVisible.length} appointment(s). This action cannot be undone.`"
      confirm-label="Cancel all"
      :dangerous="true"
      @confirm="confirmBatchCancel"
    />
  </div>
</template>
