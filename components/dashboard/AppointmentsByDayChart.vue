<script setup lang="ts">
// Stacked bar chart showing appointment counts per status across the last
// 7 days. Pure presentational component: takes raw appointments and renders.
// Registers the Chart.js pieces this chart draws with. See utils/chartSetup.ts
// for why that is here and not in a plugin.
import '~/utils/chartSetup'
import { Bar } from 'vue-chartjs'
import dayjs from 'dayjs'
import { AppointmentStatus } from '~/types'
import type { Appointment } from '~/types'
import { groupByDayAndStatus, lastNDays } from '~/utils/dashboardAggregations'

const props = defineProps<{ appointments: Appointment[] }>()

const shopTimeZone = useRuntimeConfig().public.shopTimeZone as string

// Reactive clock so the 7-day window rolls over at midnight. A bare
// `new Date()` inside the computed below is not a reactive dependency, so a
// dashboard left open overnight kept rendering yesterday's window while the
// header's date (which does tick) disagreed with it.
const now = useNow({ interval: 60_000 })

// Status → display config for the bar chart series.
const STATUS_SERIES: Array<{ status: AppointmentStatus; label: string; color: string }> = [
  { status: AppointmentStatus.Scheduled, label: 'Scheduled', color: '#60a5fa' },
  { status: AppointmentStatus.OnGoing, label: 'On Going', color: '#fbbf24' },
  { status: AppointmentStatus.Completed, label: 'Completed', color: '#34d399' },
  { status: AppointmentStatus.Cancelled, label: 'Cancelled', color: '#9ca3af' },
]

// Build the chart data once per prop change. Days are always the last 7
// regardless of whether they contain any appointments.
const chartData = computed(() => {
  const days = lastNDays(7, now.value, shopTimeZone)
  const grouped = groupByDayAndStatus(props.appointments)
  return {
    labels: days.map((d) => dayjs(d).format('ddd DD')),
    datasets: STATUS_SERIES.map((s) => ({
      label: s.label,
      backgroundColor: s.color,
      borderRadius: 4,
      data: days.map((d) => grouped[d]?.[s.status] ?? 0),
    })),
  }
})

// Text alternative for the canvas. Totals per status rather than the full
// 7×4 grid: a screen reader reads the label as one uninterrupted sentence,
// and twenty-eight numbers in a row convey less than four.
const chartSummary = computed(() => {
  const totals = chartData.value.datasets.map(
    (d) => `${d.label} ${d.data.reduce((a, b) => a + b, 0)}`,
  )
  return `Bar chart of appointments over the last 7 days. Totals: ${totals.join(', ')}.`
})

// Chart.js options: stacked, transparent background, colors follow the
// active color mode (Chart.js draws to canvas, so it can't pick up CSS
// variables — the grid/tick/legend colors are recomputed on theme change).
const colorMode = useColorMode()
const isDark = computed(() => colorMode.value === 'dark')

const chartOptions = computed(() => ({
  responsive: true,
  maintainAspectRatio: false,
  scales: {
    x: {
      stacked: true,
      grid: { color: isDark.value ? 'rgba(255,255,255,0.05)' : 'rgba(0,0,0,0.06)' },
      ticks: { color: isDark.value ? 'rgba(255,255,255,0.7)' : 'rgba(0,0,0,0.6)' },
    },
    y: {
      stacked: true,
      beginAtZero: true,
      grid: { color: isDark.value ? 'rgba(255,255,255,0.05)' : 'rgba(0,0,0,0.06)' },
      ticks: { color: isDark.value ? 'rgba(255,255,255,0.7)' : 'rgba(0,0,0,0.6)', precision: 0 },
    },
  },
  plugins: {
    legend: { labels: { color: isDark.value ? 'rgba(255,255,255,0.9)' : 'rgba(0,0,0,0.75)' } },
    tooltip: { mode: 'index' as const, intersect: false },
  },
}))
</script>

<template>
  <div class="card">
    <h3 class="font-display text-lg text-primary mb-3">Appointments — last 7 days</h3>
    <div class="h-64">
      <ClientOnly>
        <!--
          vue-chartjs renders a <canvas role="img">, and a role="img" with no
          accessible name is invisible to a screen reader: the whole chart
          announced as nothing at all. The label carries the actual figures,
          since the canvas itself conveys none of them.
        -->
        <Bar :data="chartData" :options="chartOptions" :aria-label="chartSummary" />
      </ClientOnly>
    </div>
  </div>
</template>
