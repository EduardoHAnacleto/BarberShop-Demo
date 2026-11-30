<script setup lang="ts">
// Change-password form for the client portal.
//
// Owns only its own field state — validation and the API call stay on the
// page, because a successful change revokes every session and has to trigger
// the page's logout. Collapsed by default; expands in place.
import { MIN_PASSWORD_LENGTH } from '~/utils/validation'

defineProps<{
  // True while the change request is in flight.
  submitting: boolean
}>()

const emit = defineEmits<{
  submit: [payload: { current: string; next: string; confirm: string }]
}>()

const open = ref(false)
const form = reactive({ current: '', next: '', confirm: '' })

function reset(): void {
  form.current = ''
  form.next = ''
  form.confirm = ''
}

function cancel(): void {
  open.value = false
  reset()
}

function onSubmit(): void {
  emit('submit', { ...form })
}

// Clears the fields once the page reports the request finished, so a reopened
// form never shows a previously typed password.
defineExpose({ reset: cancel })
</script>

<template>
  <div class="mt-5 pt-5 border-t border-subtle">
    <button
      v-if="!open"
      type="button"
      class="btn-ghost text-sm"
      @click="open = true"
    >
      {{ $t('myAccount.changePassword') }}
    </button>

    <form v-else class="space-y-3 max-w-sm" @submit.prevent="onSubmit">
      <div>
        <label class="label" for="pw-current">{{ $t('myAccount.currentPassword') }}</label>
        <input
          id="pw-current"
          v-model="form.current"
          type="password"
          required
          autocomplete="current-password"
          class="input w-full"
        >
      </div>
      <div>
        <label class="label" for="pw-next">{{ $t('myAccount.newPassword') }}</label>
        <input
          id="pw-next"
          v-model="form.next"
          type="password"
          required
          :minlength="MIN_PASSWORD_LENGTH"
          autocomplete="new-password"
          class="input w-full"
        >
      </div>
      <div>
        <label class="label" for="pw-confirm">{{ $t('myAccount.confirmNewPassword') }}</label>
        <input
          id="pw-confirm"
          v-model="form.confirm"
          type="password"
          required
          :minlength="MIN_PASSWORD_LENGTH"
          autocomplete="new-password"
          class="input w-full"
        >
      </div>
      <div class="flex gap-3">
        <button type="submit" class="btn-primary" :disabled="submitting">
          {{ submitting ? $t('myAccount.changingPassword') : $t('myAccount.updatePassword') }}
        </button>
        <button type="button" class="btn-ghost" @click="cancel">
          {{ $t('common.cancel') }}
        </button>
      </div>
    </form>
  </div>
</template>
