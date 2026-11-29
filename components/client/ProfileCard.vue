<script setup lang="ts">
// Profile panel of the client portal: loyalty progress, the read-only detail
// list, and the inline edit form.
//
// Edit state lives here rather than in pages/my.vue because nothing outside
// this card reads it — the page only needs to know that a save was requested,
// and to close the form once its request succeeded. That last step is why
// `exitEdit` is exposed: the page owns the API call, so only the page knows
// whether the save actually landed. Closing optimistically on submit would
// discard the operator's input on a failed request.
//
// The change-password form is passed in as a slot instead of being rendered
// here. A successful change revokes every session server-side, so the handler
// has to end in the page's logout, and the page keeps its own ref to reset the
// fields. Routing that through this component would buy nothing and add two
// layers of forwarding.
import type { Customer, LoyaltyStatus } from '~/types'

const props = defineProps<{
  customer: Customer
  loyalty: LoyaltyStatus | null
  loyaltyProgressPercent: number
  saving: boolean
}>()

const emit = defineEmits<{
  save: [values: { name: string; email: string; phoneNumber: string }]
}>()

const editMode = ref(false)

// Edit form state — mirrors the customer fields.
const editForm = reactive({ name: '', email: '', phoneNumber: '' })

function openEdit(): void {
  editForm.name = props.customer.name
  editForm.email = props.customer.email
  editForm.phoneNumber = props.customer.phoneNumber
  editMode.value = true
}

function cancelEdit(): void {
  editMode.value = false
}

function submit(): void {
  emit('save', {
    name: editForm.name.trim(),
    email: editForm.email.trim(),
    phoneNumber: editForm.phoneNumber.trim(),
  })
}

// Called by the page once the update request has succeeded.
defineExpose({ exitEdit: cancelEdit })
</script>

<template>
  <div class="card">
    <div class="flex items-center justify-between mb-4">
      <h2 class="font-display text-xl text-primary">{{ $t('myAccount.profile') }}</h2>
      <button v-if="!editMode" type="button" class="btn-ghost text-sm" @click="openEdit">
        {{ $t('myAccount.edit') }}
      </button>
    </div>

    <!-- ── Loyalty progress ── -->
    <div v-if="loyalty" class="mb-4 p-3 rounded-lg border border-gold-500/20 bg-gold-500/5">
      <div class="flex items-center justify-between text-sm">
        <span class="text-secondary">{{ $t('myAccount.loyaltyProgress') }}</span>
        <span class="font-mono text-xs text-muted">{{ $t('myAccount.completedVisits', { count: loyalty.completedVisits }, loyalty.completedVisits) }}</span>
      </div>
      <div class="mt-2 h-2 rounded-full bg-raised overflow-hidden">
        <div
          class="h-full bg-gold-400 transition-all"
          :style="{ width: `${loyaltyProgressPercent}%` }"
        />
      </div>
      <p v-if="loyalty.rewardReady" class="mt-2 text-sm text-gold-400 font-medium">
        {{ $t('myAccount.rewardReady') }}
      </p>
      <p v-else class="mt-2 text-xs text-muted">
        {{ $t('myAccount.visitsUntilReward', { count: loyalty.visitsUntilReward }, loyalty.visitsUntilReward) }}
      </p>
    </div>

    <!--
      View mode / edit mode.

      Keep comments inside these branches, never between them: a comment node
      between a v-if and its v-else leaves a stray placeholder that Vue's patch
      walks with nextSibling, and toggling back out of edit mode threw
      "Cannot read properties of null (reading 'nextSibling')", wiping both
      branches and removing the whole profile body after a successful save.
    -->
    <dl v-if="!editMode" class="grid grid-cols-1 sm:grid-cols-2 gap-3 text-sm">
      <div>
        <dt class="text-muted font-mono text-xs uppercase tracking-wider">{{ $t('myAccount.name') }}</dt>
        <dd class="text-primary mt-0.5">{{ customer.name }}</dd>
      </div>
      <div>
        <dt class="text-muted font-mono text-xs uppercase tracking-wider">{{ $t('myAccount.email') }}</dt>
        <dd class="text-primary mt-0.5">{{ customer.email }}</dd>
      </div>
      <div>
        <dt class="text-muted font-mono text-xs uppercase tracking-wider">{{ $t('myAccount.phone') }}</dt>
        <dd class="text-primary mt-0.5">{{ customer.phoneNumber || '—' }}</dd>
      </div>
    </dl>
    <form v-else class="space-y-4" @submit.prevent="submit">
      <div class="grid grid-cols-1 sm:grid-cols-2 gap-4">
        <div>
          <label class="label" for="edit-name">{{ $t('myAccount.fullName') }}</label>
          <input id="edit-name" v-model="editForm.name" type="text" required autocomplete="name" class="input w-full">
        </div>
        <div>
          <label class="label" for="edit-email">{{ $t('myAccount.email') }}</label>
          <input id="edit-email" v-model="editForm.email" type="email" required autocomplete="email" class="input w-full">
        </div>
        <div>
          <label class="label" for="edit-phone">{{ $t('myAccount.phone') }}</label>
          <input id="edit-phone" v-model="editForm.phoneNumber" type="tel" autocomplete="tel" class="input w-full">
        </div>
      </div>
      <div class="flex gap-3">
        <button type="submit" class="btn-primary" :disabled="saving">
          {{ saving ? $t('common.saving') : $t('myAccount.saveChanges') }}
        </button>
        <button type="button" class="btn-ghost" @click="cancelEdit">{{ $t('common.cancel') }}</button>
      </div>
    </form>

    <slot name="password" />
  </div>
</template>
