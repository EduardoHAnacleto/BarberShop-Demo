// Shared CRUD behaviour for the resource stores.
//
// Eight Pinia stores held ~823 lines between them, and roughly the same fifty
// lines were repeated in each: identical items/loading/error refs, an identical
// fetchAll, three identical create/update/remove wrappers differing only in a
// noun, and an identical subscribeRealtime. customers.ts and services.ts were
// byte-for-byte the same file with the word swapped.
//
// Beyond the line count, the duplication meant every fix had to be applied
// eight times: the request guard below, the error reset on mutations, and the
// response-shape check all existed in exactly one store before this.

// The subset of the api map a resource store needs. Widened deliberately —
// callers pass `api.customers` and friends, whose signatures differ slightly in
// their body types.
export interface ResourceApi<T, TBody> {
  all: () => Promise<T[]>
  create?: (body: TBody) => Promise<unknown>
  update?: (id: number, body: TBody) => Promise<unknown>
  delete?: (id: number) => Promise<unknown>
}

export interface ResourceCrudOptions<T, TBody> {
  /** Singular, capitalised noun used in toasts: "Customer created". */
  label: string
  api: ResourceApi<T, TBody>
  /** The typed SignalR shortcut for this resource's hub. */
  onChanged: (cb: () => void) => () => void
}

// Pulls the API's message out of an axios error, falling back to `fallback`.
// The backend returns a bare string for most failures but a
// ValidationProblemDetails object for model-state errors, so the type has to be
// checked rather than assumed.
export function apiErrorMessage(e: unknown, fallback: string): string {
  const data = (e as { response?: { data?: unknown } })?.response?.data
  return typeof data === 'string' && data.trim().length > 0 ? data : fallback
}

export function useResourceCrud<T extends { id: number }, TBody = Partial<T>>(
  opts: ResourceCrudOptions<T, TBody>,
) {
  const toast = useToast()

  const items = ref<T[]>([]) as Ref<T[]>
  const loading = ref(false)
  const error = ref<string | null>(null)

  const noun = opts.label.toLowerCase()

  // Monotonic request id. Only one fetchAll is in flight per store today, but a
  // realtime push can land while a manual refresh is running, and the loser
  // used to win simply by finishing last.
  let requestSeq = 0

  // Loads every record from the API.
  async function fetchAll(): Promise<void> {
    const seq = ++requestSeq
    // Only while there is nothing on screen yet. A refetch over rows already
    // loaded (after every save, on every realtime push) used to set it too,
    // and the admin tables swapped their rows for skeletons until the answer
    // came back: the row an operator was about to click vanished under the
    // pointer, as often as the hub pushed.
    if (items.value.length === 0) loading.value = true
    error.value = null
    try {
      const data = await opts.api.all()
      if (seq !== requestSeq) return
      // Not a list means not data, whatever the status: see expectList.
      items.value = expectList(data)
    } catch (e: unknown) {
      if (seq !== requestSeq) return
      error.value = (e as Error).message
    } finally {
      if (seq === requestSeq) loading.value = false
    }
  }

  // Runs a mutation, reporting success or the API's own error message.
  async function mutate(verb: string, run: () => Promise<unknown>): Promise<boolean> {
    // Cleared here too: a failed fetch used to leave its banner on screen
    // alongside the green toast of a subsequent successful create.
    error.value = null
    try {
      await run()
      toast.success(`${opts.label} ${verb}`)
      return true
    } catch (e: unknown) {
      toast.error(apiErrorMessage(e, `Failed to ${verb === 'removed' ? 'remove' : verb.replace(/d$/, '')} ${noun}`))
      return false
    }
  }

  const create = (body: TBody): Promise<boolean> =>
    mutate('created', () => opts.api.create!(body))

  const update = (id: number, body: TBody): Promise<boolean> =>
    mutate('updated', () => opts.api.update!(id, body))

  const remove = (id: number): Promise<boolean> =>
    mutate('removed', () => opts.api.delete!(id))

  // Subscribes to this resource's SignalR hub.
  function subscribeRealtime(): () => void {
    return opts.onChanged(() => fetchAll())
  }

  return { items, loading, error, fetchAll, create, update, remove, subscribeRealtime }
}
