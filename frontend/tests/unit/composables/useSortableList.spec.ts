// Unit tests for composables/useSortableList.ts.
//
// Five admin pages now route their ordering through this, so a defect here is
// a defect in all five at once. The null-pinning case in particular is why the
// comparator receives the direction instead of having it applied to its result:
// the first draft multiplied the comparator's return value, which silently
// flipped "nulls last" to "nulls first" the moment an operator reversed a
// column. Nothing in the suite would have caught that.
import { describe, it, expect } from 'vitest'
import { ref, computed, nextTick } from 'vue'
import { useSortableList } from '~/composables/useSortableList'

interface Row { id: number, name: string, when: string | null }

const rows: Row[] = [
  { id: 1, name: 'Carla', when: '2026-03-02' },
  { id: 2, name: 'alice', when: null },
  { id: 3, name: 'Bruno', when: '2026-01-15' },
]

function setup(items = rows, pageSize?: number) {
  const source = ref<Row[]>([...items])
  const search = ref('')
  const list = useSortableList<Row, 'name' | 'when'>(source, {
    defaultKey: 'name',
    pageSize,
    resetOn: [search],
    comparators: {
      name: (a, b, d) => d * a.name.localeCompare(b.name),
      // Nulls pinned last in both directions.
      when: (a, b, d) => {
        if (!a.when && !b.when) return 0
        if (!a.when) return 1
        if (!b.when) return -1
        return d * (new Date(a.when).getTime() - new Date(b.when).getTime())
      },
    },
  })
  return { source, search, list }
}

describe('toggleSort()', () => {
  it('starts a new column ascending', () => {
    const { list } = setup()
    list.toggleSort('when')
    expect(list.sortKey.value).toBe('when')
    expect(list.sortDir.value).toBe('asc')
  })

  it('reverses when the same column is clicked again', () => {
    const { list } = setup()
    list.toggleSort('name')
    expect(list.sortDir.value).toBe('desc')
    list.toggleSort('name')
    expect(list.sortDir.value).toBe('asc')
  })

  it('restarts ascending when switching away and back', () => {
    const { list } = setup()
    list.toggleSort('name') // desc
    list.toggleSort('when') // new column -> asc
    list.toggleSort('name') // back -> asc again, not desc
    expect(list.sortDir.value).toBe('asc')
  })
})

describe('sorted', () => {
  it('orders ascending by the default key', () => {
    const { list } = setup()
    // localeCompare is case-insensitive for letters, so alice sorts first.
    expect(list.sorted.value.map((r) => r.id)).toEqual([2, 3, 1])
  })

  it('reverses on the second toggle', () => {
    const { list } = setup()
    list.toggleSort('name')
    expect(list.sorted.value.map((r) => r.id)).toEqual([1, 3, 2])
  })

  it('keeps pinned nulls last in BOTH directions', () => {
    const { list } = setup()

    list.toggleSort('when')
    expect(list.sorted.value.map((r) => r.id)).toEqual([3, 1, 2])

    list.toggleSort('when')
    // Row 2 (null) stays at the end; only the two real dates swap.
    expect(list.sorted.value.map((r) => r.id)).toEqual([1, 3, 2])
  })

  it('does not mutate the source array', () => {
    const { source, list } = setup()
    const before = source.value.map((r) => r.id)
    list.toggleSort('name')
    void list.sorted.value
    expect(source.value.map((r) => r.id)).toEqual(before)
  })

  it('reacts to the source list changing', async () => {
    const { source, list } = setup()
    source.value = [...source.value, { id: 4, name: 'aaron', when: null }]
    await nextTick()
    expect(list.sorted.value[0]!.id).toBe(4)
  })
})

describe('pagination', () => {
  const many: Row[] = Array.from({ length: 25 }, (_, i) => ({
    id: i + 1,
    name: `row-${String(i + 1).padStart(2, '0')}`,
    when: null,
  }))

  it('renders only the first page until loadMore', () => {
    const { list } = setup(many, 10)
    expect(list.paginated.value).toHaveLength(10)
    expect(list.hasMore.value).toBe(true)

    list.loadMore()
    expect(list.paginated.value).toHaveLength(20)

    list.loadMore()
    expect(list.paginated.value).toHaveLength(25)
    expect(list.hasMore.value).toBe(false)
  })

  it('returns to the first page when the ordering changes', async () => {
    const { list } = setup(many, 10)
    list.loadMore()
    expect(list.paginated.value).toHaveLength(20)

    list.toggleSort('name')
    await nextTick()

    // Otherwise "Load more" leaves the operator paging through a window that
    // no longer corresponds to what they are looking at.
    expect(list.paginated.value).toHaveLength(10)
  })

  it('keeps the window when the data refreshes', async () => {
    // The lists refetch after every save and on every SignalR push. Resetting
    // then collapsed the table under whoever was reading page two.
    const { source, list } = setup(many, 10)
    list.loadMore()
    await nextTick()
    expect(list.paginated.value).toHaveLength(20)

    source.value = [...many]
    await nextTick()
    expect(list.paginated.value).toHaveLength(20)
  })

  it('returns to the first page when a filter changes', async () => {
    const { search, list } = setup(many, 10)
    list.loadMore()
    await nextTick()
    expect(list.paginated.value).toHaveLength(20)

    search.value = 'row'
    await nextTick()
    expect(list.paginated.value).toHaveLength(10)
  })

  it('renders everything when no pageSize is configured', () => {
    // pages/admin/appointments.vue relies on this: batch selection acts on
    // what is visible, so that table must not hide rows.
    const { list } = setup(many)
    expect(list.paginated.value).toHaveLength(25)
    expect(list.hasMore.value).toBe(false)
  })
})

describe('computed sources', () => {
  it('accepts a computed as the item source', () => {
    const raw = ref<Row[]>([...rows])
    const onlyDated = computed(() => raw.value.filter((r) => r.when !== null))
    const list = useSortableList<Row, 'name'>(onlyDated, {
      defaultKey: 'name',
      comparators: { name: (a, b, d) => d * a.name.localeCompare(b.name) },
    })
    expect(list.sorted.value.map((r) => r.id)).toEqual([3, 1])
  })
})
