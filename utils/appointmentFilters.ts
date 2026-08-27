// Shared filtering utilities for the client and worker appointment portals.
//
// Every function is pure: the current moment is an explicit `now` parameter
// rather than a `new Date()` read inside the body. That is not only about
// testability — a clock read inside a function called from a Vue `computed`
// is invisible to the reactivity system, so the computed never re-evaluates
// when the clock crosses a boundary. A worker portal left open with the
// "Today" filter kept listing yesterday's appointments past midnight because
// of exactly that. Callers should pass a reactive clock (`useNow()`).

// The five date range options available in the UI filter bar.
export type DateFilter = 'all' | 'day' | 'week' | 'month' | 'year'

// Returns true when the given ISO date-time string falls within the selected
// calendar period relative to the current moment.
// 'all' is a no-op and always returns true.
export function isInDateRange(
  isoDate: string,
  filter: DateFilter,
  now: Date = new Date(),
): boolean {
  if (filter === 'all') return true

  const d = new Date(isoDate)
  const n = now

  switch (filter) {
    case 'day':
      // Same calendar day in local time.
      return d.toDateString() === n.toDateString()

    case 'week': {
      // Week starts on Sunday; end is exclusive (start + 7 days).
      const start = new Date(n)
      start.setDate(n.getDate() - n.getDay())
      start.setHours(0, 0, 0, 0)
      const end = new Date(start)
      end.setDate(start.getDate() + 7)
      return d >= start && d < end
    }

    case 'month':
      // Same calendar month and year.
      return d.getMonth() === n.getMonth() && d.getFullYear() === n.getFullYear()

    case 'year':
      // Same calendar year.
      return d.getFullYear() === n.getFullYear()

    default:
      // Unreachable for a well-typed DateFilter, but an implicit `undefined`
      // return here reads as `false` inside Array.filter and would blank the
      // whole list without an error. Any future source of filter values (a
      // query param, a persisted preference) fails open instead.
      return true
  }
}

// Sorts appointments chronologically.
// direction 'asc' is oldest-first; 'desc' is newest-first.
//
// Named byProximityToNow historically, but it never read the clock — every
// caller pre-filters to purely past or purely future items first, which is the
// only reason the old name described the observed behaviour. Kept as an alias
// below so existing imports keep working.
export function byScheduledTime(
  a: { scheduledFor: string },
  b: { scheduledFor: string },
  direction: 'asc' | 'desc',
): number {
  const ta = new Date(a.scheduledFor).getTime()
  const tb = new Date(b.scheduledFor).getTime()
  // A comparator returning NaN leaves the order unspecified, so invalid dates
  // are pushed to the end deterministically instead of shuffling the list.
  if (Number.isNaN(ta) && Number.isNaN(tb)) return 0
  if (Number.isNaN(ta)) return 1
  if (Number.isNaN(tb)) return -1

  const diff = ta - tb
  return direction === 'asc' ? diff : -diff
}

/** @deprecated Misleading name — use byScheduledTime. Kept for existing imports. */
export const byProximityToNow = byScheduledTime
