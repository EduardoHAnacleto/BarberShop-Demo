// Sorting + pagination state for the admin tables.
//
// Five admin pages carried a byte-identical toggleSort, and four carried the
// same pageSize/reset/loadMore trio. The comparator map is the only genuinely
// per-page part, so that is all a caller supplies now.

export type SortDirection = 'asc' | 'desc'

export interface SortableListOptions<T, K extends string> {
  /**
   * Comparator per sort key. Each receives the active direction as `dir`
   * (1 ascending, -1 descending) and applies it itself.
   *
   * The composable deliberately does not multiply the result: some columns
   * need rows pinned regardless of direction — customers sorted by date of
   * birth keep the null dates last either way — and a blanket negation would
   * flip those to the top when the operator reversed the column.
   */
  comparators: Record<K, (a: T, b: T, dir: 1 | -1) => number>
  defaultKey: K
  /** Rows rendered before "Load more"; omit to disable pagination. */
  pageSize?: number
}

export function useSortableList<T, K extends string>(
  items: Ref<T[]> | ComputedRef<T[]>,
  opts: SortableListOptions<T, K>,
) {
  const sortKey = ref(opts.defaultKey) as Ref<K>
  const sortDir = ref<SortDirection>('asc')
  const visibleCount = ref(opts.pageSize ?? Number.POSITIVE_INFINITY)

  // Toggles direction when the same column is clicked again, otherwise
  // switches column and restarts ascending.
  function toggleSort(key: K): void {
    if (sortKey.value === key) {
      sortDir.value = sortDir.value === 'asc' ? 'desc' : 'asc'
    } else {
      sortKey.value = key
      sortDir.value = 'asc'
    }
  }

  // Copied before sorting: sorting in place would mutate the store's array.
  const sorted = computed(() => {
    const comparator = opts.comparators[sortKey.value]
    const direction: 1 | -1 = sortDir.value === 'asc' ? 1 : -1
    return [...items.value].sort((a, b) => comparator(a, b, direction))
  })

  const paginated = computed(() => sorted.value.slice(0, visibleCount.value))

  function loadMore(): void {
    visibleCount.value += opts.pageSize ?? 0
  }

  function resetPagination(): void {
    visibleCount.value = opts.pageSize ?? Number.POSITIVE_INFINITY
  }

  // Any change to the source list or the ordering starts the page over, so
  // "Load more" cannot leave the operator paging through a stale window.
  watch([items, sortKey, sortDir], resetPagination)

  return {
    sortKey,
    sortDir,
    toggleSort,
    sorted,
    paginated,
    loadMore,
    resetPagination,
    visibleCount,
    hasMore: computed(() => sorted.value.length > visibleCount.value),
  }
}
