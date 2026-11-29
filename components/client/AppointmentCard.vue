<script setup lang="ts">
// Renders a single appointment in the client portal.
// Shows service, worker, date/time, status badge, and an optional cancel button.
import type { Appointment } from '~/types'
import { AppointmentStatus } from '~/types'
import { formatWallClock } from '~/utils/localDate'

const { t, locale } = useI18n()

defineProps<{
  // The appointment to display.
  appointment: Appointment
  // When true, a "Cancel" button is rendered (active/upcoming appointments only).
  canCancel: boolean
  // True while a cancel request is in-flight for this card.
  cancelling: boolean
}>()

const emit = defineEmits<{
  // Fired when the user confirms they want to cancel this appointment.
  (e: 'cancel', id: number): void
}>()

// "Nov 29, 2026 at 10:00" in English, "29 de nov. de 2026 às 10:00" in
// Portuguese. This was a dayjs format string, which has English month names
// and a literal "at" built in, so a client reading the portal in Portuguese
// still saw every booking dated in English. The clock stays 24-hour in both,
// as it was.
function fmtDateTime(iso: string): string {
  const date = formatWallClock(iso, locale.value, { month: 'short', day: '2-digit', year: 'numeric' })
  const time = formatWallClock(iso, locale.value, { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
  return date && time ? t('appointmentCard.dateAtTime', { date, time }) : iso
}

// Maps a numeric status to the badge CSS class and localised label.
function statusBadge(status: AppointmentStatus): { cls: string; label: string } {
  switch (status) {
    case AppointmentStatus.Scheduled: return { cls: 'badge-blue', label: t('appointmentStatus.scheduled') }
    case AppointmentStatus.OnGoing:   return { cls: 'badge-yellow', label: t('appointmentStatus.onGoing') }
    case AppointmentStatus.Completed: return { cls: 'badge-green', label: t('appointmentStatus.completed') }
    case AppointmentStatus.Cancelled: return { cls: 'badge-gray', label: t('appointmentStatus.cancelled') }
    default:                          return { cls: 'badge-red', label: t('appointmentStatus.deleted') }
  }
}
</script>

<template>
  <div class="card flex flex-col gap-2">
    <!-- Service + status row. -->
    <div class="flex items-start justify-between gap-2">
      <div>
        <p class="text-primary font-medium">{{ appointment.serviceName }}</p>
        <p class="text-secondary text-sm">{{ $t('appointmentCard.withWorker', { worker: appointment.workerName }) }}</p>
      </div>
      <span class="badge shrink-0" :class="statusBadge(appointment.status).cls">
        {{ statusBadge(appointment.status).label }}
      </span>
    </div>

    <!-- Scheduled date and time. -->
    <p class="font-mono text-xs text-muted">{{ fmtDateTime(appointment.scheduledFor) }}</p>

    <!-- Cancel button — only rendered for upcoming Scheduled appointments. -->
    <button
      v-if="canCancel"
      type="button"
      class="self-start text-sm text-red-400 hover:text-red-300 transition-colors mt-1 disabled:opacity-50"
      :disabled="cancelling"
      @click="emit('cancel', appointment.id)"
    >
      {{ cancelling ? $t('appointmentCard.cancelling') : $t('appointmentCard.cancelAppointment') }}
    </button>

    <!-- Optional action bar (e.g. worker start/complete/no-show buttons). -->
    <div v-if="$slots.actions" class="flex flex-wrap gap-2 mt-1">
      <slot name="actions" :appointment="appointment" />
    </div>
  </div>
</template>
