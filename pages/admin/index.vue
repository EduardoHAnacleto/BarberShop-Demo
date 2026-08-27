<script setup lang="ts">
// Admin dashboard. KPI cards, shop status badge, two charts and two tables.
// See sprint plan S4.2 for the full spec.
import dayjs from 'dayjs'
import type { Appointment, ReportsSummary } from '~/types'
import { zonedNowWallClock } from '~/utils/localDate'

const { api } = useApi()
const shopTimeZone = useRuntimeConfig().public.shopTimeZone as string
const { onAppointmentsChanged, onScheduleChanged } = useSignalR()

// Async-loaded chart components so Chart.js is not in the initial bundle.
const DashboardAppointmentsByDayChart = defineAsyncComponent(
  () => import('~/components/dashboard/AppointmentsByDayChart.vue'),
)
const DashboardServiceDistributionChart = defineAsyncComponent(
  () => import('~/components/dashboard/ServiceDistributionChart.vue'),
)

definePageMeta({ layout: 'admin', middleware: 'admin' })

// ── Stores ─────────────────────────────────────────────────────────────────

const appointmentsStore = useAppointmentsStore()
const workersStore = useWorkersStore()
const customersStore = useCustomersStore()
const scheduleStore = useScheduleStore()

const { items: appointments, loading: apptLoading, scheduled, ongoing, todayItems } = storeToRefs(appointmentsStore)
const { items: workers, loading: workersLoading } = storeToRefs(workersStore)
const { items: customers, loading: customersLoading } = storeToRefs(customersStore)

// ── Analytics (revenue + top performers) ────────────────────────────────────

const reports = ref<ReportsSummary | null>(null)

function fmtCurrency(value: number): string {
  return `$${value.toFixed(2)}`
}

// Revenue and top-performer analytics live outside any Pinia store, so
// unlike the KPI counts above (computed from appointmentsStore, which
// refetches itself on the hub) this dashboard must refresh them directly.
// Best-effort: the analytics panel simply keeps its last good snapshot on
// a transient failure.
async function refreshReports(): Promise<void> {
  try {
    reports.value = await api.reports.summary()
  } catch {
    // Ignore.
  }
}

// ── Shop open / closed banner ──────────────────────────────────────────────

const isOpen = ref<boolean | null>(null)

async function refreshOpenStatus(): Promise<void> {
  // Shop wall-clock, not an instant — see the note in IsOpenBanner.vue.
  isOpen.value = await scheduleStore.checkIsOpen(zonedNowWallClock(shopTimeZone))
}

// ── Today's appointments — sorted by scheduledFor ASC ──────────────────────

const todaySorted = computed(() =>
  [...todayItems.value].sort(
    (a, b) => new Date(a.scheduledFor).getTime() - new Date(b.scheduledFor).getTime(),
  ),
)

// ── Recent activity — newest 8 by createdAt ────────────────────────────────

const recentActivity = computed(() =>
  [...appointments.value]
    .sort((a, b) => new Date(b.createdAt).getTime() - new Date(a.createdAt).getTime())
    .slice(0, 8),
)

// Aggregate loading flag — drives KPI skeletons. Charts and tables tolerate
// empty arrays already, so they render their own empty states.
const loading = computed(() => apptLoading.value || workersLoading.value || customersLoading.value)

// ── Display helpers ────────────────────────────────────────────────────────

function fmtTime(iso: string): string {
  return dayjs(iso).format('HH:mm')
}

function fmtDate(iso: string): string {
  return dayjs(iso).format('MMM DD, YYYY')
}

// Maps a numeric status to its badge + label, mirroring StatusBadge but inline
// so the dashboard renders without an extra component round-trip.
function statusBadge(status: Appointment['status']): { cls: string; label: string } {
  switch (status) {
    case 0:
      return { cls: 'badge-blue', label: 'Scheduled' }
    case 1:
      return { cls: 'badge-yellow', label: 'On Going' }
    case 2:
      return { cls: 'badge-green', label: 'Completed' }
    case 3:
      return { cls: 'badge-gray', label: 'Cancelled' }
    default:
      return { cls: 'badge-red', label: 'Deleted' }
  }
}

// ── Lifecycle ──────────────────────────────────────────────────────────────

let unsubAppointments: (() => void) | null = null
let unsubWorkers: (() => void) | null = null
let unsubCustomers: (() => void) | null = null
let unsubReports: (() => void) | null = null
let unsubSchedule: (() => void) | null = null

onMounted(async () => {
  await Promise.all([
    appointmentsStore.fetchAll(),
    workersStore.fetchAll(),
    customersStore.fetchAll(),
    refreshOpenStatus(),
  ])
  // Real-time KPI updates: when appointments/workers/customers change,
  // the stores fetchAll() automatically; computeds refresh.
  unsubAppointments = appointmentsStore.subscribeRealtime()
  unsubWorkers = workersStore.subscribeRealtime()
  unsubCustomers = customersStore.subscribeRealtime()

  await refreshReports()
  // A completed/cancelled appointment changes revenue even when the
  // appointment list's composition doesn't otherwise need reloading, so
  // this subscribes on its own rather than piggybacking on a store.
  unsubReports = onAppointmentsChanged(refreshReports)

  // The Shop Open/Closed badge is derived from a one-off checkIsOpen() call,
  // not store state, so it goes stale the same way revenue did until another
  // admin's schedule/closure edit is reflected here too.
  unsubSchedule = onScheduleChanged(refreshOpenStatus)
})

onUnmounted(() => {
  unsubAppointments?.()
  unsubWorkers?.()
  unsubCustomers?.()
  unsubReports?.()
  unsubSchedule?.()
})
</script>

<template>
  <div class="p-6 space-y-6">
    <!-- Header: title + shop status badge -->
    <div class="flex flex-wrap items-center justify-between gap-3">
      <div>
        <h1 class="font-display text-2xl text-primary">Dashboard</h1>
        <p class="text-secondary text-sm">Snapshot of today's barbershop activity.</p>
      </div>
      <span
        v-if="isOpen !== null"
        class="badge"
        :class="isOpen ? 'badge-green' : 'badge-red'"
      >
        {{ isOpen ? 'Shop Open' : 'Shop Closed' }}
      </span>
    </div>

    <!-- KPI cards -->
    <div class="grid grid-cols-2 md:grid-cols-3 xl:grid-cols-6 gap-3">
      <div class="card">
        <p class="text-xs text-muted font-mono uppercase tracking-wider">Revenue (30d)</p>
        <p v-if="loading" class="mt-2"><UiSkeleton height="h-8" class="w-16" /></p>
        <p v-else-if="reports" class="mt-1 font-display text-3xl text-gold-400">
          {{ fmtCurrency(reports.revenueLast30Days) }}
        </p>
        <p v-else class="mt-1 font-display text-3xl text-muted">—</p>
      </div>

      <div class="card">
        <p class="text-xs text-muted font-mono uppercase tracking-wider">Today</p>
        <p v-if="loading" class="mt-2"><UiSkeleton height="h-8" class="w-10" /></p>
        <p v-else class="mt-1 font-display text-3xl text-gold-400">{{ todayItems.length }}</p>
      </div>

      <div class="card">
        <p class="text-xs text-muted font-mono uppercase tracking-wider">Scheduled</p>
        <p v-if="loading" class="mt-2"><UiSkeleton height="h-8" class="w-10" /></p>
        <p v-else class="mt-1 font-display text-3xl text-blue-400">{{ scheduled.length }}</p>
      </div>

      <div class="card">
        <p class="text-xs text-muted font-mono uppercase tracking-wider">On Going</p>
        <p v-if="loading" class="mt-2"><UiSkeleton height="h-8" class="w-10" /></p>
        <p v-else class="mt-1 font-display text-3xl text-yellow-400">{{ ongoing.length }}</p>
      </div>

      <div class="card">
        <p class="text-xs text-muted font-mono uppercase tracking-wider">Workers</p>
        <p v-if="loading" class="mt-2"><UiSkeleton height="h-8" class="w-10" /></p>
        <p v-else class="mt-1 font-display text-3xl text-emerald-400">{{ workers.length }}</p>
      </div>

      <div class="card">
        <p class="text-xs text-muted font-mono uppercase tracking-wider">Customers</p>
        <p v-if="loading" class="mt-2"><UiSkeleton height="h-8" class="w-10" /></p>
        <p v-else class="mt-1 font-display text-3xl text-violet-400">{{ customers.length }}</p>
      </div>
    </div>

    <!-- Charts row — loaded asynchronously so Chart.js splits into its own chunk. -->
    <div class="grid grid-cols-1 lg:grid-cols-2 gap-4">
      <Suspense>
        <template #default>
          <DashboardAppointmentsByDayChart :appointments="appointments" />
        </template>
        <template #fallback>
          <div class="card"><UiSkeleton height="h-64" /></div>
        </template>
      </Suspense>
      <Suspense>
        <template #default>
          <DashboardServiceDistributionChart :appointments="appointments" />
        </template>
        <template #fallback>
          <div class="card"><UiSkeleton height="h-64" /></div>
        </template>
      </Suspense>
    </div>

    <!-- Analytics: top services / workers by revenue -->
    <div v-if="reports" class="grid grid-cols-1 lg:grid-cols-2 gap-4">
      <div class="card">
        <h3 class="font-display text-lg text-primary mb-3">Top services by revenue</h3>
        <p v-if="reports.topServicesByRevenue.length === 0" class="text-center text-muted py-6 text-sm">
          No completed appointments yet.
        </p>
        <ul v-else class="space-y-2">
          <li
            v-for="(s, i) in reports.topServicesByRevenue"
            :key="s.serviceId"
            class="flex items-center justify-between text-sm"
          >
            <span class="text-secondary"><span class="text-muted font-mono mr-2">{{ i + 1 }}.</span>{{ s.serviceName }}</span>
            <span class="font-mono text-gold-400">{{ fmtCurrency(s.revenue) }}</span>
          </li>
        </ul>
      </div>

      <div class="card">
        <h3 class="font-display text-lg text-primary mb-3">Top workers by revenue</h3>
        <p v-if="reports.topWorkersByRevenue.length === 0" class="text-center text-muted py-6 text-sm">
          No completed appointments yet.
        </p>
        <ul v-else class="space-y-2">
          <li
            v-for="(w, i) in reports.topWorkersByRevenue"
            :key="w.workerId"
            class="flex items-center justify-between text-sm"
          >
            <span class="text-secondary"><span class="text-muted font-mono mr-2">{{ i + 1 }}.</span>{{ w.workerName }}</span>
            <span class="font-mono text-gold-400">{{ fmtCurrency(w.revenue) }}</span>
          </li>
        </ul>
      </div>
    </div>

    <!-- Tables row -->
    <div class="grid grid-cols-1 lg:grid-cols-2 gap-4">
      <!-- Today's appointments -->
      <div class="card">
        <div class="flex items-center justify-between mb-3">
          <h3 class="font-display text-lg text-primary">Today's appointments</h3>
          <NuxtLink to="/admin/appointments" class="text-xs text-gold-400 hover:underline">
            View all →
          </NuxtLink>
        </div>

        <div v-if="todaySorted.length === 0" class="text-center text-muted py-6 text-sm">
          No appointments scheduled for today.
        </div>

        <table v-else class="table">
          <thead>
            <tr>
              <th scope="col" class="w-20">Time</th>
              <th scope="col">Customer</th>
              <th scope="col">Worker</th>
              <th scope="col">Service</th>
              <th scope="col" class="w-28">Status</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="a in todaySorted" :key="a.id">
              <td class="font-mono text-sm text-secondary">{{ fmtTime(a.scheduledFor) }}</td>
              <td class="text-primary">{{ a.customerName }}</td>
              <td class="text-secondary">{{ a.workerName }}</td>
              <td class="text-secondary">{{ a.serviceName }}</td>
              <td><span class="badge" :class="statusBadge(a.status).cls">{{ statusBadge(a.status).label }}</span></td>
            </tr>
          </tbody>
        </table>
      </div>

      <!-- Recent activity -->
      <div class="card">
        <h3 class="font-display text-lg text-primary mb-3">Recent activity</h3>

        <div v-if="recentActivity.length === 0" class="text-center text-muted py-6 text-sm">
          No appointments yet.
        </div>

        <table v-else class="table">
          <thead>
            <tr>
              <th scope="col">Customer</th>
              <th scope="col">Service</th>
              <th scope="col">Date</th>
              <th scope="col" class="w-28">Status</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="a in recentActivity" :key="a.id">
              <td class="text-primary">{{ a.customerName }}</td>
              <td class="text-secondary">{{ a.serviceName }}</td>
              <td class="text-secondary font-mono text-sm">{{ fmtDate(a.createdAt) }}</td>
              <td><span class="badge" :class="statusBadge(a.status).cls">{{ statusBadge(a.status).label }}</span></td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>
  </div>
</template>
