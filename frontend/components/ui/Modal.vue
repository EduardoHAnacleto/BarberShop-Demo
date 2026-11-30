<script setup lang="ts">
// Accessible modal dialog. Controlled via v-model; teleports to <body> to
// avoid z-index issues. Supports three widths, an optional title, and
// named footer slot.
const props = withDefaults(
  defineProps<{
    // Whether the modal is currently visible.
    modelValue: boolean
    // Optional heading shown in the modal header area. Defaults to null (no header).
    title?: string | null
    // Controls the maximum width of the panel.
    size?: 'sm' | 'md' | 'lg'
  }>(),
  { size: 'md', title: null },
)

const emit = defineEmits<{
  // Emitted when the modal should close (X button or click-outside).
  'update:modelValue': [value: boolean]
}>()

// Width class selected by the `size` prop.
const sizeClass = computed(() => {
  const map = { sm: 'max-w-sm', md: 'max-w-lg', lg: 'max-w-2xl' }
  return map[props.size]
})

// Closes the modal by emitting false on the v-model contract.
function close(): void {
  emit('update:modelValue', false)
}

// Unique id so the panel can point aria-labelledby at its own heading.
const titleId = `modal-title-${useId()}`

const panel = ref<HTMLElement | null>(null)
let previouslyFocused: HTMLElement | null = null

const FOCUSABLE = [
  'a[href]',
  'button:not([disabled])',
  'input:not([disabled]):not([type="hidden"])',
  'select:not([disabled])',
  'textarea:not([disabled])',
  '[tabindex]:not([tabindex="-1"])',
].join(',')

function focusableItems(): HTMLElement[] {
  if (!panel.value) return []
  return Array.from(panel.value.querySelectorAll<HTMLElement>(FOCUSABLE))
    .filter((el) => el.offsetParent !== null || el === document.activeElement)
}

// Escape closes; Tab is cycled inside the panel.
//
// Without the trap, opening a dialog left focus on the button behind the
// backdrop and every control underneath stayed reachable by keyboard — a
// keyboard user could reach "Cancel appointment" on a card they could not see,
// and could not reliably reach the dialog's own fields at all.
function onKeydown(event: KeyboardEvent): void {
  if (event.key === 'Escape') {
    // A control inside the dialog that used this Escape itself — a
    // SearchSelect closing its open dropdown — marks it handled. Closing the
    // whole dialog on it as well threw away everything typed into the form,
    // when the user only meant to dismiss the list.
    if (event.defaultPrevented) return
    close()
    return
  }
  if (event.key !== 'Tab') return

  const items = focusableItems()
  if (items.length === 0) {
    event.preventDefault()
    return
  }

  const first = items[0]!
  const last = items[items.length - 1]!
  const active = document.activeElement as HTMLElement | null

  if (event.shiftKey && (active === first || !panel.value?.contains(active))) {
    event.preventDefault()
    last.focus()
  } else if (!event.shiftKey && active === last) {
    event.preventDefault()
    first.focus()
  }
}

// Bound to the open state, not to the component's lifetime. The listener used
// to be attached on mount, and because v-if lives inside the Teleport the
// component stays mounted while closed — so on /my, where two modals coexist,
// a single Escape fired close() on both of them, open or not.
watch(
  () => props.modelValue,
  async (open) => {
    if (!import.meta.client) return

    if (open) {
      previouslyFocused = document.activeElement as HTMLElement | null
      window.addEventListener('keydown', onKeydown)
      await nextTick()
      focusableItems()[0]?.focus()
    } else {
      window.removeEventListener('keydown', onKeydown)
      // Return focus where it came from, so closing does not dump the user
      // back at the top of the document.
      previouslyFocused?.focus()
      previouslyFocused = null
    }
  },
  { immediate: true },
)

onUnmounted(() => {
  if (import.meta.client) window.removeEventListener('keydown', onKeydown)
})
</script>

<template>
  <!-- Teleport prevents the modal from being clipped by a parent overflow:hidden. -->
  <Teleport to="body">
    <!-- Fade the backdrop in/out when modelValue toggles. -->
    <Transition name="modal">
      <div
        v-if="modelValue"
        class="modal-backdrop"
        @click.self="close"
      >
        <!-- Panel width is controlled by the size prop. -->
        <div
          ref="panel"
          class="modal-panel p-6"
          :class="sizeClass"
          role="dialog"
          aria-modal="true"
          :aria-labelledby="title ? titleId : undefined"
        >
          <!-- Header: only rendered when a title is provided. -->
          <div v-if="title" class="flex items-center justify-between mb-5">
            <h2 :id="titleId" class="font-display text-lg text-primary">{{ title }}</h2>
            <!-- Close button in the header corner. -->
            <button class="btn-icon btn-ghost" :aria-label="$t('common.closeDialog')" @click="close">
              <SidebarIcon icon="x" />
            </button>
          </div>

          <!-- Default slot receives the modal body content. -->
          <slot />

          <!-- Footer slot: only rendered when content is provided. -->
          <div v-if="$slots.footer" class="flex justify-end gap-3 mt-6">
            <slot name="footer" />
          </div>
        </div>
      </div>
    </Transition>
  </Teleport>
</template>

<style scoped>
/* Enter/leave transition for the modal backdrop and panel together. */
.modal-enter-active,
.modal-leave-active {
  transition: opacity 200ms ease;
}

.modal-enter-active .modal-panel,
.modal-leave-active .modal-panel {
  transition: transform 200ms ease, opacity 200ms ease;
}

.modal-enter-from,
.modal-leave-to {
  opacity: 0;
}

.modal-enter-from .modal-panel {
  transform: scale(0.95) translateY(-10px);
  opacity: 0;
}
</style>
