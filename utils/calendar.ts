// Calendar helpers for the booking success page: build a downloadable .ics
// file and a Google Calendar "add event" URL. Pure functions so they are
// unit-testable and have no DOM/browser dependency.
import { zonedWallClockToUtc } from '~/utils/localDate'

export interface CalendarEvent {
  title: string
  description: string
  location: string
  /** Shop wall-clock start, ISO without timezone (e.g. "2026-07-15T14:00:00"). */
  start: string
  durationMinutes: number
  /**
   * IANA zone the `start` wall-clock belongs to (the shop's zone).
   * Required for a correct UTC conversion: `start` is the time on the *shop's*
   * clock, so interpreting it with the browser's clock — which is what
   * `new Date(start)` does — shifted the calendar entry by the offset between
   * the two. A customer booking from another country got an .ics pointing at
   * the wrong hour entirely.
   */
  timeZone: string
}

// Formats a Date as a UTC basic-format timestamp: YYYYMMDDTHHMMSSZ.
function toUtcBasic(date: Date): string {
  return date.toISOString().replace(/[-:]/g, '').replace(/\.\d{3}/, '')
}

// Escapes the characters RFC 5545 requires escaping in TEXT values.
function escapeText(value: string): string {
  return value
    .replace(/\\/g, '\\\\')
    .replace(/;/g, '\\;')
    .replace(/,/g, '\\,')
    // Every line break, a bare CR included. Escaping only \n let a CR through,
    // and service and worker names come from the query string: a CR there
    // started a new line in the .ics and could inject properties of its own.
    .replace(/\r\n|\r|\n/g, '\\n')
}

// Returns [startUtc, endUtc] as basic-format strings for the event window,
// or null when the event does not describe a usable window.
//
// The null path matters: `start` reaches this module from a query parameter on
// /book/success, so it is attacker- and typo-reachable. The previous version
// fed an Invalid Date straight into toISOString(), which throws RangeError —
// inside a computed bound to an href, that took down the whole booking
// confirmation page instead of just hiding the calendar buttons.
function windowUtc(event: CalendarEvent): [string, string] | null {
  const start = zonedWallClockToUtc(event.start, event.timeZone)
  if (!start) return null
  if (!Number.isFinite(event.durationMinutes) || event.durationMinutes <= 0) return null

  const end = new Date(start.getTime() + event.durationMinutes * 60_000)
  if (Number.isNaN(end.getTime())) return null

  return [toUtcBasic(start), toUtcBasic(end)]
}

// Builds a minimal, valid VCALENDAR document for a single event.
// Returns null when the event data is unusable, so the caller can hide the
// download affordance rather than offering a broken file.
export function buildIcs(event: CalendarEvent): string | null {
  const window = windowUtc(event)
  if (!window) return null
  const [startUtc, endUtc] = window
  const stamp = toUtcBasic(new Date())
  const uid = `${stamp}-${Math.random().toString(36).slice(2)}@barbershop`

  return [
    'BEGIN:VCALENDAR',
    'VERSION:2.0',
    'PRODID:-//BarberShop//Booking//EN',
    'BEGIN:VEVENT',
    `UID:${uid}`,
    `DTSTAMP:${stamp}`,
    `DTSTART:${startUtc}`,
    `DTEND:${endUtc}`,
    `SUMMARY:${escapeText(event.title)}`,
    `DESCRIPTION:${escapeText(event.description)}`,
    `LOCATION:${escapeText(event.location)}`,
    'END:VEVENT',
    'END:VCALENDAR',
  ].join('\r\n')
}

// Builds a Google Calendar "add event" URL from the same event data.
// Returns null on unusable event data, for the same reason as buildIcs.
export function googleCalendarUrl(event: CalendarEvent): string | null {
  const window = windowUtc(event)
  if (!window) return null
  const [startUtc, endUtc] = window

  const params = new URLSearchParams({
    action: 'TEMPLATE',
    text: event.title,
    details: event.description,
    location: event.location,
    dates: `${startUtc}/${endUtc}`,
  })
  return `https://calendar.google.com/calendar/render?${params.toString()}`
}
