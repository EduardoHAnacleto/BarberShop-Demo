<script setup lang="ts">
// Booking confirmation page — shown after a successful booking submission.
// Reads the appointment essentials from the query string for display and for
// the "add to calendar" actions.
import { buildIcs, googleCalendarUrl } from '~/utils/calendar'
import type { CalendarEvent } from '~/utils/calendar'

definePageMeta({ layout: 'default' })

const route = useRoute()
const config = useRuntimeConfig()
const { t } = useI18n()

// White-label shop name for the calendar-event copy (sprint12072026license §4).
const { shopName } = useShopIdentity()

// appointmentId is passed as a query param from the booking flow.
const appointmentId = computed(() => route.query.appointmentId ?? null)

// Present only when the booking flow submitted a "repeat weekly" series.
const recurringSummary = computed(() => {
  const created = Number(route.query.createdCount)
  const skipped = Number(route.query.skippedCount)
  if (!created) return null
  return { created, skipped }
})

// Full details are present when arriving from the booking flow; when absent
// (e.g. a shared link) the calendar actions are hidden.
const calendarEvent = computed<CalendarEvent | null>(() => {
  const service = route.query.service as string | undefined
  const worker = route.query.worker as string | undefined
  const scheduledFor = route.query.scheduledFor as string | undefined
  const duration = Number(route.query.duration)

  if (!service || !scheduledFor || !duration) return null

  return {
    title: t('bookingSuccess.calendarTitle', { service, shop: shopName.value }),
    description: worker
      ? t('bookingSuccess.calendarWithWorker', { worker })
      : t('bookingSuccess.calendarDescription', { shop: shopName.value }),
    location: (config.public.shopAddress as string) ?? '',
    start: scheduledFor,
    durationMinutes: duration,
    timeZone: config.public.shopTimeZone as string,
  }
})

// null when the query data does not describe a usable event (a malformed
// scheduledFor, a non-numeric duration). The template hides both calendar
// actions in that case instead of offering a link that cannot work.
const googleUrl = computed(() =>
  calendarEvent.value ? googleCalendarUrl(calendarEvent.value) : null,
)

// Downloads the appointment as an .ics file (reusing the blob-download helper).
function downloadIcs(): void {
  if (!calendarEvent.value) return
  const ics = buildIcs(calendarEvent.value)
  if (!ics) return
  if (typeof document === 'undefined') return

  const blob = new Blob([ics], { type: 'text/calendar;charset=utf-8;' })
  const url = URL.createObjectURL(blob)
  const link = document.createElement('a')
  link.href = url
  link.download = 'appointment.ics'
  // Appended to the DOM before clicking: a detached anchor works in Chromium
  // but has historically been ignored by Firefox.
  document.body.appendChild(link)
  link.click()
  document.body.removeChild(link)
  // Deferred revoke — revoking synchronously can cancel a download that the
  // browser has not started reading yet.
  setTimeout(() => URL.revokeObjectURL(url), 0)
}
</script>

<template>
  <div class="min-h-screen">
    <!-- Sticky navigation. -->
    <LayoutPublicNavbar />

    <!-- Centred confirmation panel. -->
    <div class="flex flex-col items-center justify-center px-4 py-24 text-center">
      <!-- Large animated checkmark circle. -->
      <div
        class="w-20 h-20 rounded-full bg-emerald-500/20 border-2 border-emerald-500
               flex items-center justify-center mb-6 animate-fade-in"
      >
        <svg class="w-10 h-10 text-emerald-400" viewBox="0 0 20 20" fill="currentColor" aria-hidden="true">
          <path
            fill-rule="evenodd"
            d="M16.707 5.293a1 1 0 010 1.414l-8 8a1 1 0 01-1.414
               0l-4-4a1 1 0 011.414-1.414L8 12.586l7.293-7.293a1 1 0 011.414 0z"
            clip-rule="evenodd"
          />
        </svg>
      </div>

      <h1 class="font-display text-4xl text-primary mb-2">{{ $t('bookingSuccess.title') }}</h1>
      <p class="text-secondary text-lg mb-4">{{ $t('bookingSuccess.subtitle') }}</p>

      <!-- Recurring series summary — only present for "repeat weekly" bookings. -->
      <p v-if="recurringSummary" class="text-secondary text-sm mb-4">
        {{ recurringSummary.created === 1
          ? $t('bookingSuccess.bookedOne')
          : $t('bookingSuccess.bookedMany', { count: recurringSummary.created }) }}
        <span v-if="recurringSummary.skipped > 0">
          {{ recurringSummary.skipped === 1
            ? $t('bookingSuccess.skippedOne')
            : $t('bookingSuccess.skippedMany', { count: recurringSummary.skipped }) }}
        </span>
      </p>

      <!-- Appointment reference number. -->
      <div v-if="appointmentId" class="card inline-block px-6 py-3 mb-8">
        <p class="text-xs text-muted uppercase tracking-wider font-mono mb-1">{{ $t('bookingSuccess.appointmentNumber') }}</p>
        <p class="font-mono text-2xl text-gold-400 font-bold">{{ appointmentId }}</p>
      </div>

      <!-- Add to calendar — only when the query data yields a usable event. -->
      <div v-if="googleUrl" class="flex flex-wrap items-center justify-center gap-3 mb-6">
        <button type="button" class="btn-outline text-sm" @click="downloadIcs">
          {{ $t('bookingSuccess.downloadIcs') }}
        </button>
        <a :href="googleUrl" target="_blank" rel="noopener" class="btn-outline text-sm">
          {{ $t('bookingSuccess.addToGoogleCalendar') }}
        </a>
      </div>

      <!-- Navigation CTAs. -->
      <div class="flex flex-wrap items-center justify-center gap-4">
        <NuxtLink to="/book" class="btn-primary">{{ $t('bookingSuccess.bookAnother') }}</NuxtLink>
        <NuxtLink to="/" class="btn-outline">{{ $t('bookingSuccess.backToHome') }}</NuxtLink>
      </div>

      <!-- Shop location — compact map so the customer knows where to go. -->
      <div class="w-full max-w-md mt-10">
        <ShopLocationCard :compact="true" />
      </div>
    </div>
  </div>
</template>
