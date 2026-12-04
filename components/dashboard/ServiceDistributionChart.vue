<script setup lang="ts">
// Doughnut chart showing the distribution of appointments across services.
// Registers the Chart.js pieces this chart draws with. See utils/chartSetup.ts
// for why that is here and not in a plugin.
import '~/utils/chartSetup'
import { Doughnut } from 'vue-chartjs'
import type { Appointment } from '~/types'
import { groupByService } from '~/utils/dashboardAggregations'

const props = defineProps<{ appointments: Appointment[] }>()

// Gold + accent palette used across the design system; cycled per service.
const PALETTE = [
  '#f5c14b',
  '#d4a017',
  '#8b6914',
  '#60a5fa',
  '#34d399',
  '#fbbf24',
  '#a78bfa',
  '#f87171',
]

// Returns a stable colour for the nth slice: the curated palette first, then
// evenly spaced hues so the sequence never repeats a colour.
function colourFor(index: number): string {
  const curated = PALETTE[index]
  if (curated) return curated
  const golden = 137.508 // degrees; spreads successive hues far apart
  const hue = Math.round((index - PALETTE.length + 1) * golden) % 360
  return `hsl(${hue}, 62%, 58%)`
}

const grouped = computed(() => groupByService(props.appointments))

const chartData = computed(() => {
  const entries = Object.entries(grouped.value)
  return {
    labels: entries.map(([name]) => name),
    datasets: [
      {
        data: entries.map(([, count]) => count),
        // Modulo wrap-around gave the 9th service the same colour as the
        // first, making two slices indistinguishable in both the doughnut and
        // the legend. Beyond the palette, hues are generated on the fly so
        // every service stays visually distinct however long the catalogue gets.
        backgroundColor: entries.map((_, i) => colourFor(i)),
        borderColor: 'rgba(0,0,0,0)',
        borderWidth: 0,
      },
    ],
  }
})

// Chart.js draws to canvas, so it can't pick up CSS variables — the legend
// color is recomputed on theme change.
const colorMode = useColorMode()
const isDark = computed(() => colorMode.value === 'dark')

// Text alternative for the canvas — the slice values, in order, since the
// shape itself conveys nothing without sight of it.
const chartSummary = computed(() => {
  const entries = Object.entries(grouped.value)
  if (entries.length === 0) return 'Doughnut chart of appointments per service. No data yet.'
  const parts = entries.map(([name, count]) => `${name} ${count}`)
  return `Doughnut chart of appointments per service: ${parts.join(', ')}.`
})

const chartOptions = computed(() => ({
  responsive: true,
  maintainAspectRatio: false,
  plugins: {
    legend: {
      position: 'bottom' as const,
      labels: { color: isDark.value ? 'rgba(255,255,255,0.9)' : 'rgba(0,0,0,0.75)', boxWidth: 12 },
    },
    tooltip: {
      callbacks: {
        label: (ctx: { label: string; raw: unknown }) => `${ctx.label}: ${ctx.raw}`,
      },
    },
  },
}))

const isEmpty = computed(() => Object.keys(grouped.value).length === 0)
</script>

<template>
  <div class="card">
    <h3 class="font-display text-lg text-primary mb-3">Services distribution</h3>
    <div v-if="isEmpty" class="h-64 flex items-center justify-center text-muted">
      No appointments yet
    </div>
    <div v-else class="h-64">
      <ClientOnly>
        <!--
          vue-chartjs renders a <canvas role="img">; without a name that role
          announces as nothing, so the chart simply did not exist for a screen
          reader. The label carries the per-service counts the canvas cannot.
        -->
        <Doughnut :data="chartData" :options="chartOptions" :aria-label="chartSummary" />
      </ClientOnly>
    </div>
  </div>
</template>
