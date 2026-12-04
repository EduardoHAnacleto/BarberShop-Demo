<script setup lang="ts">
// Reschedule dialog for a client's own appointment.
//
// Presentational: the page owns the availability request (including its
// out-of-order guard) and the save. This component only renders the state it
// is given and reports what the customer picked, which keeps the extraction
// from moving any behaviour.
import type { Appointment } from '~/types'

defineProps<{
  // The appointment being rescheduled; null closes the dialog.
  appointment: Appointment | null
  // Currently chosen date ("YYYY-MM-DD") and time ("HH:mm").
  date: string
  time: string
  // Earliest selectable day, in the viewer's local calendar.
  minDate: string
  // Server-computed slots for the chosen day.
  slots: string[]
  loading: boolean
  saving: boolean
}>()

const emit = defineEmits<{
  'update:date': [value: string]
  'update:time': [value: string]
  'date-change': []
  close: []
  confirm: []
}>()
</script>

<template>
  <UiModal
    :model-value="appointment !== null"
    :title="$t('myAccount.rescheduleAppointment')"
    size="sm"
    @update:model-value="(v: boolean) => { if (!v) emit('close') }"
  >
    <div v-if="appointment" class="space-y-4">
      <p class="text-secondary text-sm">
        {{ appointment.serviceName }} —
        {{ $t('appointmentCard.withWorker', { worker: appointment.workerName }) }}
      </p>

      <!-- New date. -->
      <div>
        <label class="label" for="reschedule-date">{{ $t('myAccount.newDate') }}</label>
        <input
          id="reschedule-date"
          :value="date"
          type="date"
          :min="minDate"
          autocomplete="off"
          class="input w-full"
          @input="emit('update:date', ($event.target as HTMLInputElement).value)"
          @change="emit('date-change')"
        >
      </div>

      <!-- Available slots. -->
      <div v-if="loading" class="text-muted text-sm">
        {{ $t('myAccount.loadingAvailability') }}
      </div>
      <div v-else-if="date && slots.length === 0" class="text-muted text-sm">
        {{ $t('myAccount.noTimesAvailable') }}
      </div>
      <div v-else-if="slots.length > 0">
        <span class="label">{{ $t('myAccount.newTime') }}</span>
        <div class="grid grid-cols-4 gap-2 mt-1">
          <button
            v-for="slot in slots"
            :key="slot"
            type="button"
            class="text-sm py-1 rounded border transition-colors"
            :class="time === slot
              ? 'border-gold-500 text-gold-300 bg-gold-500/10'
              : 'border-border text-secondary hover:border-gold-500/50'"
            @click="emit('update:time', slot)"
          >
            {{ slot }}
          </button>
        </div>
      </div>
    </div>

    <template #footer>
      <button type="button" class="btn-ghost" @click="emit('close')">
        {{ $t('common.cancel') }}
      </button>
      <button
        type="button"
        class="btn-primary"
        :disabled="!time || saving"
        @click="emit('confirm')"
      >
        {{ saving ? $t('common.saving') : $t('common.confirm') }}
      </button>
    </template>
  </UiModal>
</template>
