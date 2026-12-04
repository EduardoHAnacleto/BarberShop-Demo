// Create/edit modal state for the admin tables.
//
// Four pages (services, users, workers, customers) carried the same quartet:
// a `showModal` flag, an `editing` row that doubles as the create/update
// discriminator, a reactive `form`, and a `saving` flag — plus openCreate,
// openEdit and a save handler that differed only in which store method it
// called and which fields it copied.
//
// Like useDeleteConfirm, the copies shared a defect none of them guarded: the
// save handler is async and the Save button stays enabled while it runs, so a
// second click before the first request settled fired a second POST and
// created the row twice. `submit` here refuses to re-enter.

export interface CrudModalOptions<T, F extends object> {
  /** Field values for a fresh row. Called on every openCreate. */
  blank: () => F
  /** Field values for an existing row. Called on every openEdit. */
  toForm: (row: T) => F
  /**
   * Persists the form. Receives the row being edited, or null when creating,
   * so the caller picks between store.update and store.create. Returning
   * false keeps the modal open so the operator does not lose their input —
   * the store has already surfaced the error.
   */
  persist: (editing: T | null, form: F) => Promise<boolean>
  /** Runs after a successful persist, typically the store refetch. */
  onSaved?: () => Promise<void> | void
}

export function useCrudModal<T, F extends object>(opts: CrudModalOptions<T, F>) {
  const open = ref(false)
  // null means "creating"; a row means "editing that row".
  const editing = ref<T | null>(null) as Ref<T | null>
  const saving = ref(false)

  // `isOpen` is bound with v-model, so the modal can also close via its own
  // Cancel button, the Escape key or a backdrop click — none of which run
  // close(). Routing every write through this setter means `editing` is
  // dropped on all of those paths, and synchronously: a `watch` would defer
  // the reset to the next flush, and Vue collapses an open-then-close within
  // one tick into no change at all, so the callback would never run.
  const isOpen = computed({
    get: () => open.value,
    set: (next: boolean) => {
      open.value = next
      if (!next) editing.value = null
    },
  })

  // Seeded with a blank so the shape is fixed from the start: adding keys to a
  // reactive object later works, but any template reading a key before it
  // exists renders undefined on first paint.
  const form = reactive(opts.blank()) as F

  function fill(values: F): void {
    Object.assign(form, values)
  }

  function openCreate(): void {
    editing.value = null
    fill(opts.blank())
    isOpen.value = true
  }

  function openEdit(row: T): void {
    editing.value = row
    fill(opts.toForm(row))
    isOpen.value = true
  }

  // Clearing `editing` is left to the watch above, so that every way the
  // modal can close behaves identically.
  function close(): void {
    isOpen.value = false
  }

  async function submit(): Promise<boolean> {
    // Re-entrancy guard — see the note above.
    if (saving.value) return false

    saving.value = true
    try {
      const ok = await opts.persist(editing.value, form)
      if (!ok) return false

      close()
      await opts.onSaved?.()
      return true
    } finally {
      saving.value = false
    }
  }

  return { isOpen, editing, form, saving, openCreate, openEdit, close, submit }
}
