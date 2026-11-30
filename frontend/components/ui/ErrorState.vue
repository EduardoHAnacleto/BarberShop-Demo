<script setup lang="ts">
// Failure state for a panel whose data could not be loaded.
//
// Every store exposes an `error` ref, and until now not one of the nine admin
// pages read it. fetchAll() swallowed the exception, loading went back to
// false, and the table fell through to its empty state — so an API outage was
// presented to the operator as "No customers found". They had no way to tell
// an empty database from a broken one, and no way to retry short of reloading.
defineProps<{
  // The message to show. Falsy renders nothing, so this can be bound directly
  // to a store's `error` ref.
  message?: string | null
  // Optional override for the heading.
  title?: string
}>()

defineEmits<{ retry: [] }>()
</script>

<template>
  <div v-if="message" class="card border-red-500/30 text-center py-8" role="alert">
    <p class="font-display text-lg text-primary">
      {{ title ?? $t('common.couldNotLoad') }}
    </p>
    <p class="text-secondary text-sm mt-1.5 max-w-md mx-auto">{{ message }}</p>
    <button type="button" class="btn-outline btn-sm mt-4" @click="$emit('retry')">
      {{ $t('common.tryAgain') }}
    </button>
  </div>
</template>
