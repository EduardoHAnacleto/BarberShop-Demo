// Pure functions used by the admin dashboard to roll up appointment data.
// Kept isolated so they can be unit-tested without mounting any Vue tree.
// See sprint plan S4.2 for the full spec.
import dayjs from 'dayjs'
import { AppointmentStatus } from '~/types'
import type { Appointment } from '~/types'
import { zonedNowWallClock } from '~/utils/localDate'

// One slot per status — Deleted is intentionally excluded from chart series.
export type StatusCounts = Record<AppointmentStatus, number>

// Returns a fresh counts object with every status initialised to zero.
function emptyCounts(): StatusCounts {
  return {
    [AppointmentStatus.Scheduled]: 0,
    [AppointmentStatus.OnGoing]: 0,
    [AppointmentStatus.Completed]: 0,
    [AppointmentStatus.Cancelled]: 0,
    [AppointmentStatus.Deleted]: 0,
  }
}

// Groups appointments by ISO date (YYYY-MM-DD) and counts each status per day.
// Caller decides which days to render in what order — the function only
// produces a map. Missing days simply do not appear as keys.
export function groupByDayAndStatus(
  appointments: Appointment[],
): Record<string, StatusCounts> {
  // Object.create(null) rather than {}: the keys below come from API data, and
  // an inherited Object.prototype member would collide with them (see
  // groupByService for the case where that silently dropped a whole series).
  const result: Record<string, StatusCounts> = Object.create(null)
  for (const a of appointments) {
    // dayjs(undefined) returns *now*, so a record with a missing scheduledFor
    // would be counted as "today" and silently inflate the current day's bar.
    // dayjs(null) yields the literal key "Invalid Date", which the chart never
    // looks up — the record just disappears. Neither should be guessed at.
    if (!a.scheduledFor) continue
    const parsed = dayjs(a.scheduledFor)
    if (!parsed.isValid()) continue

    const day = parsed.format('YYYY-MM-DD')
    if (!result[day]) result[day] = emptyCounts()
    result[day][a.status] = (result[day][a.status] ?? 0) + 1
  }
  return result
}

// Counts appointments per service name. Services with zero appointments are
// not represented in the result.
export function groupByService(appointments: Appointment[]): Record<string, number> {
  // Service names are free text entered by an admin, so they are untrusted keys.
  // With a plain {}, a service named "__proto__" read back as Object.prototype
  // (never undefined), the ?? 0 never fired, the assignment was swallowed by the
  // setter, and the service vanished from the chart entirely; "constructor"
  // stringified the Object constructor into the value. Object.create(null) has
  // no prototype chain, so every key behaves like data.
  const result: Record<string, number> = Object.create(null)
  for (const a of appointments) {
    result[a.serviceName] = (result[a.serviceName] ?? 0) + 1
  }
  return result
}

// Returns the last N days as YYYY-MM-DD strings, oldest first.
// Used by the chart to enforce a stable x-axis even when some days have
// no appointments at all.
//
// `timeZone` should be the shop's zone. The buckets produced by
// groupByDayAndStatus are keyed by the shop's wall-clock day, so deriving the
// axis from the *viewer's* clock instead put the two on different calendars:
// an owner checking the dashboard from another country could lose an entire
// day's bar, because the axis stopped before the day the bucket was keyed to.
export function lastNDays(n: number, from: Date = new Date(), timeZone?: string): string[] {
  const anchor = timeZone
    ? dayjs(zonedNowWallClock(timeZone, from).slice(0, 10))
    : dayjs(from)

  const days: string[] = []
  for (let i = n - 1; i >= 0; i--) {
    days.push(anchor.subtract(i, 'day').format('YYYY-MM-DD'))
  }
  return days
}
