<script setup lang="ts">
// Searchable combobox that replaces a plain <select>.
// Filters the options list as the user types; selects by click or keyboard.
//
// The list used to be plain <li> elements with only a mousedown handler and no
// ARIA roles at all. A keyboard user could focus the field, type to filter,
// watch the list open — and then had no way to choose anything: arrows did
// nothing and Enter submitted the surrounding form. A screen reader saw an
// ordinary text input with an unannounced list beside it. This is now a real
// combobox: roving activedescendant, arrow navigation, Enter to pick, Escape
// to close.

const props = defineProps<{
  modelValue: number
  options: Array<{ id: number; label: string }>
  placeholder?: string
  // Required for the <label for=...> association callers must provide.
  inputId: string
}>()

const emit = defineEmits<{ 'update:modelValue': [value: number] }>()

const { t } = useI18n()

const query = ref('')
const open = ref(false)
const activeIndex = ref(-1)

const listId = `combobox-list-${useId()}`
const optionId = (index: number): string => `${listId}-option-${index}`

// Currently selected option object (null when nothing is selected).
const selected = computed(() => props.options.find((o) => o.id === props.modelValue) ?? null)

// Filter options by the current query string.
const filtered = computed(() => {
  const q = query.value.toLowerCase()
  return q ? props.options.filter((o) => o.label.toLowerCase().includes(q)) : props.options
})

// The text shown in the input: query while open, selected label when closed.
const inputDisplay = computed(() => (open.value ? query.value : (selected.value?.label ?? '')))

// Keep the highlighted row in view as the user arrows through a long list.
function scrollActiveIntoView(): void {
  if (activeIndex.value < 0) return
  nextTick(() => {
    document.getElementById(optionId(activeIndex.value))?.scrollIntoView({ block: 'nearest' })
  })
}

function onFocus(): void {
  query.value = ''
  open.value = true
  // Start on the current selection so Enter without arrowing is a no-op rather
  // than a surprise change.
  activeIndex.value = filtered.value.findIndex((o) => o.id === props.modelValue)
}

function onBlur(): void {
  open.value = false
  query.value = ''
  activeIndex.value = -1
}

function onInput(e: Event): void {
  query.value = (e.target as HTMLInputElement).value
  // Filtering invalidates the old index; highlight the first match instead.
  activeIndex.value = filtered.value.length > 0 ? 0 : -1
}

function move(delta: number): void {
  if (!open.value) {
    open.value = true
    return
  }
  const count = filtered.value.length
  if (count === 0) return
  activeIndex.value = (activeIndex.value + delta + count) % count
  scrollActiveIntoView()
}

function onKeydown(event: KeyboardEvent): void {
  switch (event.key) {
    case 'ArrowDown':
      event.preventDefault()
      move(1)
      break
    case 'ArrowUp':
      event.preventDefault()
      move(-1)
      break
    case 'Home':
      if (!open.value) return
      event.preventDefault()
      activeIndex.value = 0
      scrollActiveIntoView()
      break
    case 'End':
      if (!open.value) return
      event.preventDefault()
      activeIndex.value = filtered.value.length - 1
      scrollActiveIntoView()
      break
    case 'Enter': {
      if (!open.value) return
      const option = filtered.value[activeIndex.value]
      if (!option) return
      // Prevented so choosing an option does not also submit the parent form.
      event.preventDefault()
      pick(option.id)
      break
    }
    case 'Escape':
      if (!open.value) return
      event.preventDefault()
      open.value = false
      query.value = ''
      activeIndex.value = -1
      break
  }
}

// mousedown.prevent keeps the input focused so blur does not fire before selection.
function pick(id: number): void {
  emit('update:modelValue', id)
  open.value = false
  query.value = ''
  activeIndex.value = -1
}
</script>

<template>
  <div class="relative">
    <input
      :id="inputId"
      class="input"
      type="text"
      role="combobox"
      aria-autocomplete="list"
      :aria-expanded="open"
      :aria-controls="listId"
      :aria-activedescendant="open && activeIndex >= 0 ? optionId(activeIndex) : undefined"
      :value="inputDisplay"
      :placeholder="open ? t('common.typeToSearch') : (placeholder ?? t('common.select'))"
      autocomplete="off"
      @focus="onFocus"
      @blur="onBlur"
      @input="onInput"
      @keydown="onKeydown"
    >
    <ul
      v-if="open"
      :id="listId"
      role="listbox"
      class="absolute z-50 w-full mt-1 surface border border-border rounded-lg shadow-lg max-h-48 overflow-y-auto"
    >
      <li v-if="filtered.length === 0" class="px-3 py-2 text-sm text-muted">
        {{ t('common.noResults') }}
      </li>
      <li
        v-for="(o, i) in filtered"
        :id="optionId(i)"
        :key="o.id"
        role="option"
        :aria-selected="o.id === modelValue"
        class="px-3 py-2 text-sm cursor-pointer transition-colors"
        :class="[
          o.id === modelValue ? 'text-primary font-medium' : 'text-secondary',
          i === activeIndex ? 'bg-gold-500/10 text-primary' : '',
        ]"
        @mousedown.prevent="pick(o.id)"
        @mousemove="activeIndex = i"
      >
        {{ o.label }}
      </li>
    </ul>
  </div>
</template>
