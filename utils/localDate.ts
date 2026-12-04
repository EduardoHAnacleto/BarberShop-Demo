// Date helpers that keep wall-clock and instant-in-time strictly separate.
//
// The app has two distinct kinds of date string and they must never be parsed
// with the same function:
//
//   * "2026-09-10"            — a calendar day, no time, no zone.
//   * "2026-09-10T14:00:00"   — a wall-clock moment at the SHOP, no zone.
//                               This is what the API stores in ScheduledFor
//                               (a .NET DateTime with Kind=Unspecified).
//
// `new Date(...)` handles these inconsistently: per the ECMAScript spec a
// date-only string is parsed as UTC while a date-time string without an offset
// is parsed as local. That single inconsistency caused the booking confirmation
// screen to display the day before the one being booked for every user west of
// UTC. Everything here is explicit about which interpretation it applies.
//
// Pure and dependency-free so it stays unit-testable without a DOM.

const pad = (n: number): string => String(n).padStart(2, '0')

/** "YYYY-MM-DD" for the given Date, read in the *local* zone. */
export function toLocalIsoDate(d: Date = new Date()): string {
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`
}

/** "YYYY-MM-DDTHH:mm:ss" for the given Date, read in the *local* zone. */
export function toLocalIsoDateTime(d: Date = new Date()): string {
  return `${toLocalIsoDate(d)}T${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`
}

/**
 * Parses a date-only string ("YYYY-MM-DD") as local midnight.
 *
 * Use this instead of `new Date(iso)` whenever the string has no time part:
 * the built-in parser would treat it as UTC midnight, which renders as the
 * previous calendar day everywhere with a negative UTC offset.
 *
 * Returns null for anything that is not a well-formed date-only string.
 */
export function parseLocalDate(iso: string): Date | null {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(iso.trim())
  if (!m) return null
  const d = new Date(Number(m[1]), Number(m[2]) - 1, Number(m[3]))
  return Number.isNaN(d.getTime()) ? null : d
}

/**
 * Offset, in milliseconds, between the given instant as rendered in `timeZone`
 * and the same instant in UTC. Positive east of Greenwich.
 */
function zoneOffsetMs(instant: Date, timeZone: string): number {
  const parts = new Intl.DateTimeFormat('en-US', {
    timeZone,
    hour12: false,
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    second: '2-digit',
  }).formatToParts(instant)

  const get = (type: string): number => Number(parts.find((p) => p.type === type)?.value ?? 0)
  // Some engines render midnight as hour 24; normalise before reassembling.
  const asIfUtc = Date.UTC(
    get('year'), get('month') - 1, get('day'),
    get('hour') % 24, get('minute'), get('second'),
  )
  return asIfUtc - instant.getTime()
}

/**
 * Converts a shop wall-clock string ("YYYY-MM-DDTHH:mm[:ss]") into the real
 * instant it denotes in `timeZone`.
 *
 * Two passes so the result is right across a DST transition: the first pass
 * picks an offset from an approximate instant, the second re-reads the offset
 * at the corrected instant.
 *
 * Returns null when the input is not a well-formed wall-clock string — callers
 * must handle that rather than letting an Invalid Date reach `toISOString()`,
 * which throws RangeError.
 */
export function zonedWallClockToUtc(iso: string, timeZone: string): Date | null {
  const m = /^(\d{4})-(\d{2})-(\d{2})[T ](\d{2}):(\d{2})(?::(\d{2}))?$/.exec(iso.trim())
  if (!m) return null

  const naiveUtc = Date.UTC(
    Number(m[1]), Number(m[2]) - 1, Number(m[3]),
    Number(m[4]), Number(m[5]), Number(m[6] ?? 0),
  )
  if (Number.isNaN(naiveUtc)) return null

  let instant = naiveUtc - zoneOffsetMs(new Date(naiveUtc), timeZone)
  instant = naiveUtc - zoneOffsetMs(new Date(instant), timeZone)

  const result = new Date(instant)
  return Number.isNaN(result.getTime()) ? null : result
}

/** "YYYY-MM-DDTHH:mm:ss" for *now*, as read on the clock in `timeZone`. */
export function zonedNowWallClock(timeZone: string, now: Date = new Date()): string {
  const parts = new Intl.DateTimeFormat('en-US', {
    timeZone,
    hour12: false,
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    second: '2-digit',
  }).formatToParts(now)

  const get = (type: string): string => parts.find((p) => p.type === type)?.value ?? '00'
  const hour = pad(Number(get('hour')) % 24)
  return `${get('year')}-${get('month')}-${get('day')}T${hour}:${get('minute')}:${get('second')}`
}

/**
 * The calendar date ("YYYY-MM-DD") it is at `now` in `timeZone`: the shop's
 * "today". Appointment times are naive shop wall-clock, so the date to compare
 * them with is this one — not the date on the clock of whoever is looking.
 */
export function shopDate(timeZone: string, now: Date = new Date()): string {
  return zonedNowWallClock(timeZone, now).slice(0, 10)
}

/**
 * Formats a shop wall-clock string ("YYYY-MM-DDTHH:mm[:ss]") or a calendar day
 * ("YYYY-MM-DD") in `locale`, showing exactly the date and time it holds.
 *
 * The digits are read as UTC and rendered in UTC, so no time zone touches them
 * on the way: what the shop booked is what the reader sees, whatever zone the
 * browser is in. `new Date(iso).toLocaleString()` reads the string in the
 * browser's zone instead, which shifts a date-only value to the day before west
 * of UTC, and moves a time that does not exist on the browser's clock (the hour
 * skipped when daylight saving starts) by an hour.
 *
 * Returns null for anything that is neither shape, so the caller can fall back
 * to the raw string rather than render "Invalid Date".
 */
export function formatWallClock(
  iso: string,
  locale: string,
  options: Intl.DateTimeFormatOptions,
): string | null {
  const m = /^(\d{4})-(\d{2})-(\d{2})(?:[T ](\d{2}):(\d{2})(?::(\d{2})(?:\.\d+)?)?)?$/.exec(iso.trim())
  if (!m) return null

  const asUtc = new Date(Date.UTC(
    Number(m[1]), Number(m[2]) - 1, Number(m[3]),
    Number(m[4] ?? 0), Number(m[5] ?? 0), Number(m[6] ?? 0),
  ))
  if (Number.isNaN(asUtc.getTime())) return null

  return new Intl.DateTimeFormat(locale, { ...options, timeZone: 'UTC' }).format(asUtc)
}

/** Day of week (0 = Sunday) for *now*, as read on the clock in `timeZone`. */
export function zonedDayOfWeek(timeZone: string, now: Date = new Date()): number {
  const name = new Intl.DateTimeFormat('en-US', { timeZone, weekday: 'short' }).format(now)
  return ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'].indexOf(name)
}
