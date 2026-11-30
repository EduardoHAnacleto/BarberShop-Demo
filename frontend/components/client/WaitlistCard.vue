<script setup lang="ts">
// Waitlist panel of the client portal: the entries this customer is queued on,
// each with a "leave" action.
//
// The card renders nothing when the list is empty, so the page does not need
// its own v-if around it — one less piece of layout logic in a template that
// already carries three top-level branches.
import type { WaitlistEntry } from '~/types'
import { formatWallClock } from '~/utils/localDate'

defineProps<{
  entries: WaitlistEntry[]
  /** Id of the entry whose removal is in flight, or null. */
  leavingId: number | null
}>()

defineEmits<{ leave: [id: number] }>()

const { locale } = useI18n()

// The preferred day in the reader's language. A dayjs format string printed
// English month names whatever language the portal was in.
function fmtDate(isoDate: string): string {
  return formatWallClock(isoDate, locale.value, { month: 'short', day: '2-digit', year: 'numeric' }) ?? isoDate
}
</script>

<template>
  <div v-if="entries.length > 0" class="card">
    <h2 class="font-display text-xl text-primary mb-4">{{ $t('myAccount.myWaitlist') }}</h2>
    <ul class="space-y-3">
      <li
        v-for="entry in entries"
        :key="entry.id"
        class="flex items-center justify-between gap-4 text-sm"
      >
        <div>
          <p class="text-primary">
            {{ $t('myAccount.waitlistEntry', { service: entry.serviceName, worker: entry.workerName }) }}
          </p>
          <p class="text-muted text-xs mt-0.5">
            {{ fmtDate(entry.preferredDate) }}
            <span v-if="entry.notified" class="text-emerald-400 ml-1">· {{ $t('myAccount.waitlistNotified') }}</span>
          </p>
        </div>
        <button
          type="button"
          class="text-xs py-1 px-3 rounded text-gold-400 hover:text-gold-300 shrink-0"
          :disabled="leavingId === entry.id"
          @click="$emit('leave', entry.id)"
        >
          {{ leavingId === entry.id ? $t('myAccount.leavingWaitlist') : $t('myAccount.leaveWaitlist') }}
        </button>
      </li>
    </ul>
  </div>
</template>
