// Shared filtering utilities for the client and worker appointment portals.
//
// Every function is pure: the current moment is an explicit `shopNow`
// parameter rather than a `new Date()` read inside the body. That is not only
// about testability — a clock read inside a function called from a Vue
// `computed` is invisible to the reactivity system, so the computed never
// re-evaluates when the clock crosses a boundary. A worker portal left open
// with the "Today" filter kept listing yesterday's appointments past midnight
// because of exactly that. Callers should derive it from a reactive clock
// (`useNow()`).

// The five date range options available in the UI filter bar.
export type DateFilter = 'all' | 'day' | 'week' | 'month' | 'year'

const pad = (n: number): string => String(n).padStart(2, '0')

// The calendar day `days` after a "YYYY-MM-DD" day. Done in UTC purely as
// arithmetic on the calendar, so no zone's daylight-saving change can make a
// day 23 or 25 hours long and land the result on the wrong date.
function addDays(isoDate: string, days: number): string {
  const [y = 0, m = 1, d = 1] = isoDate.split('-').map(Number)
  const t = new Date(Date.UTC(y, m - 1, d + days))
  return `${t.getUTCFullYear()}-${pad(t.getUTCMonth() + 1)}-${pad(t.getUTCDate())}`
}

// Day of the week (0 = Sunday) of a "YYYY-MM-DD" day, wherever the reader is.
function dayOfWeek(isoDate: string): number {
  const [y = 0, m = 1, d = 1] = isoDate.split('-').map(Number)
  return new Date(Date.UTC(y, m - 1, d)).getUTCDay()
}

// Returns true when the given appointment time falls within the selected
// calendar period of the shop's current day.
// 'all' is a no-op and always returns true.
//
// Both arguments are the shop's naive wall-clock, "YYYY-MM-DDTHH:mm:ss":
// `scheduledFor` as the API stores it, and `shopNow` as read on the shop's
// clock (zonedNowWallClock). This used to take a Date and read both sides on
// the browser's clock — `new Date(scheduledFor)` and `now.getDate()` — so for
// a client or barber whose device was set to another zone, "Today" was the
// wrong day for some hours of every day: past midnight in the shop it still
// listed yesterday's bookings and hid the ones about to start. Being the same
// calendar on both sides, the periods compare as plain date strings.
export function isInDateRange(
  scheduledFor: string,
  filter: DateFilter,
  shopNow: string,
): boolean {
  if (filter === 'all') return true

  const day = scheduledFor.slice(0, 10)
  const today = shopNow.slice(0, 10)

  switch (filter) {
    case 'day':
      // Same calendar day in the shop.
      return day === today

    case 'week': {
      // Week starts on Sunday; end is exclusive (start + 7 days).
      const start = addDays(today, -dayOfWeek(today))
      const end = addDays(start, 7)
      return day >= start && day < end
    }

    case 'month':
      // Same calendar month and year.
      return day.slice(0, 7) === today.slice(0, 7)

    case 'year':
      // Same calendar year.
      return day.slice(0, 4) === today.slice(0, 4)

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
