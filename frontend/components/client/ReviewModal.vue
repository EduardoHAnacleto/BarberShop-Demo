<script setup lang="ts">
// "Leave a review" dialog for a completed appointment.
//
// Presentational, like RescheduleModal: the page owns the submit and the
// resulting store update, so extracting this moved no behaviour.
import type { Appointment } from '~/types'

defineProps<{
  // The appointment being reviewed; null closes the dialog.
  appointment: Appointment | null
  // 0 means nothing chosen yet.
  rating: number
  comment: string
  submitting: boolean
}>()

const emit = defineEmits<{
  'update:rating': [value: number]
  'update:comment': [value: string]
  close: []
  submit: []
}>()
</script>

<template>
  <UiModal
    :model-value="appointment !== null"
    :title="$t('myAccount.leaveReview')"
    size="sm"
    @update:model-value="(v: boolean) => { if (!v) emit('close') }"
  >
    <div v-if="appointment" class="space-y-4">
      <p class="text-secondary text-sm">
        {{ appointment.serviceName }} —
        {{ $t('appointmentCard.withWorker', { worker: appointment.workerName }) }}
      </p>

      <!-- Star picker. -->
      <div>
        <span class="label">{{ $t('myAccount.rating') }}</span>
        <div class="flex gap-1 mt-1" role="radiogroup" :aria-label="$t('myAccount.rating')">
          <button
            v-for="n in 5"
            :key="n"
            type="button"
            class="text-2xl leading-none transition-colors"
            :class="n <= rating ? 'text-gold-400' : 'text-muted hover:text-gold-500/50'"
            :aria-pressed="n <= rating"
            :aria-label="$t('myAccount.starsAria', { count: n }, n)"
            @click="emit('update:rating', n)"
          >★</button>
        </div>
      </div>

      <!-- Comment. -->
      <div>
        <label class="label" for="review-comment">{{ $t('myAccount.commentOptional') }}</label>
        <textarea
          id="review-comment"
          :value="comment"
          rows="3"
          maxlength="1000"
          class="input w-full"
          :placeholder="$t('myAccount.howWasVisit')"
          @input="emit('update:comment', ($event.target as HTMLTextAreaElement).value)"
        />
      </div>
    </div>

    <template #footer>
      <button type="button" class="btn-ghost" @click="emit('close')">
        {{ $t('common.cancel') }}
      </button>
      <button
        type="button"
        class="btn-primary"
        :disabled="rating < 1 || submitting"
        @click="emit('submit')"
      >
        {{ submitting ? $t('common.submitting') : $t('myAccount.submitReview') }}
      </button>
    </template>
  </UiModal>
</template>
