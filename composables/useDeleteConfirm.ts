// Confirm-then-delete state for the admin tables.
//
// Six pages repeated the same showDialog/target/prompt/confirm quartet, and
// none of them guarded against re-entrancy: the confirm handler is async, so a
// second click before the request settled fired a second DELETE for the same
// row. Centralising it fixes that everywhere at once.

export function useDeleteConfirm<T>(remove: (target: T) => Promise<boolean>) {
  // The row awaiting confirmation; null closes the dialog.
  const target = ref<T | null>(null) as Ref<T | null>
  const deleting = ref(false)

  const isOpen = computed(() => target.value !== null)

  function prompt(row: T): void {
    target.value = row
  }

  function cancel(): void {
    target.value = null
  }

  async function confirm(): Promise<boolean> {
    // Re-entrancy guard — see the note above.
    if (deleting.value || target.value === null) return false

    const row = target.value
    deleting.value = true
    try {
      return await remove(row)
    } finally {
      deleting.value = false
      target.value = null
    }
  }

  return { target, isOpen, deleting, prompt, cancel, confirm }
}
