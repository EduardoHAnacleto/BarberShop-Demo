// Unit tests for utils/calendar.ts — .ics generation and Google Calendar URL.
import { describe, it, expect } from 'vitest'
import { buildIcs, googleCalendarUrl } from '~/utils/calendar'
import type { CalendarEvent } from '~/utils/calendar'

// A fixed zone with a known, stable offset for the date under test.
// Pacific/Auckland is NZST (UTC+12) on 2026-07-15, so 14:00 local is 02:00Z.
const event: CalendarEvent = {
  title: 'Haircut at BarberShop',
  description: 'with James Carter',
  location: '123 Maple Street',
  // Shop wall-clock start; 30-minute service.
  start: '2026-07-15T14:00:00',
  durationMinutes: 30,
  timeZone: 'Pacific/Auckland',
}

// Every test asserts the exact timestamp rather than a `\d{6}` wildcard.
// The previous version matched any six digits, which made the suite pass in
// any runner timezone *and* blind to the bug it was supposed to catch: the
// wall-clock was being converted using the browser's zone instead of the
// shop's, so the .ics pointed at the wrong hour for anyone travelling.
describe('buildIcs()', () => {
  it('produces a VCALENDAR/VEVENT wrapper', () => {
    const ics = buildIcs(event)!
    expect(ics).toContain('BEGIN:VCALENDAR')
    expect(ics).toContain('BEGIN:VEVENT')
    expect(ics).toContain('END:VEVENT')
    expect(ics).toContain('END:VCALENDAR')
  })

  it('converts the shop wall-clock to the correct UTC instant', () => {
    const ics = buildIcs(event)!
    // 14:00 NZST (UTC+12) == 02:00Z, +30min == 02:30Z.
    expect(ics).toContain('DTSTART:20260715T020000Z')
    expect(ics).toContain('DTEND:20260715T023000Z')
  })

  it('uses the event timezone, not the runner timezone', () => {
    // Same wall-clock, different shop zone: São Paulo is UTC-3 in July.
    const ics = buildIcs({ ...event, timeZone: 'America/Sao_Paulo' })!
    expect(ics).toContain('DTSTART:20260715T170000Z')
    expect(ics).toContain('DTEND:20260715T173000Z')
  })

  it('accounts for a daylight-saving offset change', () => {
    // 2026-01-15 is NZDT (UTC+13), so 14:00 local is 01:00Z the same day.
    const ics = buildIcs({ ...event, start: '2026-01-15T14:00:00' })!
    expect(ics).toContain('DTSTART:20260115T010000Z')
  })

  it('rolls the date back when the UTC instant lands on the previous day', () => {
    // 09:00 NZST is 21:00Z on 14 July, not 15 July.
    const ics = buildIcs({ ...event, start: '2026-07-15T09:00:00' })!
    expect(ics).toContain('DTSTART:20260714T210000Z')
  })

  it('includes the summary, description and location', () => {
    const ics = buildIcs(event)!
    expect(ics).toContain('SUMMARY:Haircut at BarberShop')
    expect(ics).toContain('DESCRIPTION:with James Carter')
    expect(ics).toContain('LOCATION:123 Maple Street')
  })

  it('escapes commas and semicolons per RFC 5545', () => {
    const ics = buildIcs({ ...event, location: 'Main St, Suite 3; Floor 2' })!
    expect(ics).toContain('LOCATION:Main St\\, Suite 3\\; Floor 2')
  })

  // `start` and `duration` arrive from the /book/success query string, so they
  // are reachable with arbitrary values. They used to reach toISOString() and
  // throw RangeError inside a computed, blanking the confirmation page.
  it.each([
    ['a non-date string', { start: 'amanha' }],
    ['an empty start', { start: '' }],
    ['a date without a time', { start: '2026-07-15' }],
    ['a NaN duration', { durationMinutes: Number.NaN }],
    ['a zero duration', { durationMinutes: 0 }],
    ['a negative duration', { durationMinutes: -30 }],
  ])('returns null rather than throwing for %s', (_label, patch) => {
    expect(() => buildIcs({ ...event, ...patch })).not.toThrow()
    expect(buildIcs({ ...event, ...patch })).toBeNull()
  })
})

describe('googleCalendarUrl()', () => {
  it('points at the Google Calendar template render endpoint', () => {
    const url = googleCalendarUrl(event)!
    expect(url.startsWith('https://calendar.google.com/calendar/render?action=TEMPLATE')).toBe(true)
  })

  it('encodes the title and the exact start/end range', () => {
    const url = new URL(googleCalendarUrl(event)!)
    expect(url.searchParams.get('text')).toBe('Haircut at BarberShop')
    expect(url.searchParams.get('dates')).toBe('20260715T020000Z/20260715T023000Z')
  })

  it('returns null for unusable event data', () => {
    expect(googleCalendarUrl({ ...event, start: 'nope' })).toBeNull()
  })
})

describe('buildIcs() — text escaping', () => {
  it('keeps a carriage return from starting a property of its own', () => {
    // The service and worker names reach the .ics from the query string. A
    // bare CR used to pass unescaped and break the line, so a crafted link
    // could add properties (an alarm, an attendee) to the downloaded event.
    const ics = buildIcs({ ...event, description: 'with Jo\rATTENDEE:mailto:x@evil.test' })!
    const lines = ics.split(/\r\n|\r|\n/)
    expect(lines.some((l) => l.startsWith('ATTENDEE'))).toBe(false)
    expect(ics).toContain('with Jo\\nATTENDEE:mailto:x@evil.test')
  })
})
