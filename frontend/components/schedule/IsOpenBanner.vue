<script setup lang="ts">
// Displays real-time shop open/closed status by polling the API every 5 minutes.
// Emits no events — purely presentational with its own data lifecycle.
import type { BusinessSchedule } from '~/types'
import { zonedDayOfWeek, zonedNowWallClock } from '~/utils/localDate'

const { api } = useApi()
const { t } = useI18n()
const shopTimeZone = useRuntimeConfig().public.shopTimeZone as string

// 'loading' until the first check settles (show skeleton). 'unknown' when the
// open-state call failed: the banner then shows nothing at all.
//
// Errors used to be swallowed with the state left as it was. If the very first
// call failed the skeleton spun forever, and a failure on a later poll kept
// showing an answer that may no longer be true. An outage must not be
// presented as "Closed" (or as "Open Now"): it is neither, we just don't know.
const status = ref<'loading' | 'open' | 'closed' | 'unknown'>('loading')
const scheduleToday = ref<BusinessSchedule | null>(null)

// Fetches both the open-state flag and today's schedule for the time text.
async function checkStatus(): Promise<void> {
  // Send the shop's wall-clock time, not an instant. The API compares the
  // value's raw DayOfWeek/TimeOfDay against the business hours without any
  // timezone conversion, so sending `toISOString()` (UTC, with a Z) made it
  // compare UTC hours against local opening hours — the banner read "Closed"
  // at 17:00 in a UTC-3 shop and "Open Now" at 07:00. Deriving both the time
  // and the weekday from the same zone, and the same instant, also stops the
  // badge and the "Opens at" text from disagreeing across midnight.
  const now = new Date()

  // Settled independently: the times are decoration, so a failure fetching
  // them must not throw away a good open/closed answer, or the reverse.
  const [openResult, dayResult] = await Promise.allSettled([
    api.schedule.isOpen(zonedNowWallClock(shopTimeZone, now)),
    api.schedule.getByDay(zonedDayOfWeek(shopTimeZone, now)),
  ])

  if (openResult.status === 'fulfilled') {
    status.value = openResult.value.isOpen ? 'open' : 'closed'
  } else {
    status.value = 'unknown'
  }
  // Dropped on failure rather than kept: yesterday's hours shown under
  // today's badge would be wrong, and no time text is the honest fallback.
  scheduleToday.value = dayResult.status === 'fulfilled' ? dayResult.value : null
}

// Strips the seconds portion from a TimeSpan string (HH:mm:ss → HH:mm).
function fmtTime(t: string | undefined): string {
  return t ? t.slice(0, 5) : ''
}

let intervalId: ReturnType<typeof setInterval> | null = null

onMounted(() => {
  // Initial check immediately, then repeat every 5 minutes.
  checkStatus()
  intervalId = setInterval(checkStatus, 5 * 60 * 1_000)
})

onUnmounted(() => {
  // Always clear the interval to prevent memory leaks.
  if (intervalId !== null) {
    clearInterval(intervalId)
    intervalId = null
  }
})
</script>

<template>
  <!-- Inline flex container — the parent controls layout/alignment. -->
  <div class="flex items-center gap-3">
    <!-- Loading skeleton while the first fetch is in-flight. -->
    <template v-if="status === 'loading'">
      <UiSkeleton height="h-7" class="w-28" />
    </template>

    <!-- Open state: green badge + closing time. -->
    <template v-else-if="status === 'open'">
      <span class="badge badge-green">{{ t('openStatus.openNow') }}</span>
      <span v-if="scheduleToday?.closeTime" class="text-sm text-secondary">
        {{ t('openStatus.closesAt', { time: fmtTime(scheduleToday.closeTime) }) }}
      </span>
    </template>

    <!-- Closed state: red badge + next opening time. -->
    <template v-else-if="status === 'closed'">
      <span class="badge badge-red">{{ t('openStatus.closed') }}</span>
      <span v-if="scheduleToday?.openTime" class="text-sm text-secondary">
        {{ t('openStatus.opensAt', { time: fmtTime(scheduleToday.openTime) }) }}
      </span>
      <span v-else class="text-sm text-secondary">{{ t('openStatus.checkBackLater') }}</span>
    </template>

    <!-- 'unknown' renders nothing: no badge beats a wrong one. -->
  </div>
</template>
