<script setup lang="ts">
// Displays a coloured badge for a given AppointmentStatus value.
import { AppointmentStatus } from '~/types'

// The numeric status value from the Appointment record.
const props = defineProps<{ status: AppointmentStatus }>()

const { t } = useI18n()

// Badge class and translation key, keyed by status value.
const config: Record<AppointmentStatus, { cls: string; key: string }> = {
  [AppointmentStatus.Scheduled]: { cls: 'badge-blue', key: 'appointmentStatus.scheduled' },
  [AppointmentStatus.OnGoing]: { cls: 'badge-yellow', key: 'appointmentStatus.onGoing' },
  [AppointmentStatus.Completed]: { cls: 'badge-green', key: 'appointmentStatus.completed' },
  [AppointmentStatus.Cancelled]: { cls: 'badge-gray', key: 'appointmentStatus.cancelled' },
  [AppointmentStatus.Deleted]: { cls: 'badge-red', key: 'appointmentStatus.deleted' },
}

// Resolves the config entry; falls back gracefully for unknown values.
const current = computed(() => {
  const entry = config[props.status]
  return entry
    ? { cls: entry.cls, label: t(entry.key) }
    : { cls: 'badge-gray', label: t('appointmentStatus.unknown') }
})
</script>

<template>
  <span class="badge" :class="current.cls">{{ current.label }}</span>
</template>
