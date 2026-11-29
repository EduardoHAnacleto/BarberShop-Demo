// Unit tests for utils/localDate.ts.
//
// These cover the exact confusions that produced shipped bugs: date-only
// strings being parsed as UTC, UTC slices standing in for the local calendar
// day, and wall-clock strings being converted with the wrong clock.
import { describe, it, expect } from 'vitest'
import {
  parseLocalDate,
  toLocalIsoDate,
  toLocalIsoDateTime,
  zonedWallClockToUtc,
  zonedNowWallClock,
  zonedDayOfWeek,
  shopDate,
} from '~/utils/localDate'

describe('parseLocalDate()', () => {
  it('parses a date-only string as local midnight, not UTC midnight', () => {
    const d = parseLocalDate('2026-09-10')!
    expect(d.getFullYear()).toBe(2026)
    expect(d.getMonth()).toBe(8) // 0-indexed September
    expect(d.getDate()).toBe(10)
    expect(d.getHours()).toBe(0)
  })

  it('renders the same calendar day it was given, in any local zone', () => {
    // The shipped bug: new Date('2026-09-10') is UTC midnight, which formats
    // as 09 September anywhere west of Greenwich. The booking confirmation
    // screen showed the day before the one actually being booked.
    const d = parseLocalDate('2026-09-10')!
    expect(toLocalIsoDate(d)).toBe('2026-09-10')
  })

  it('returns null for malformed input instead of an Invalid Date', () => {
    for (const bad of ['', 'amanha', '2026-9-10', '2026-09-10T14:00:00', 'null']) {
      expect(parseLocalDate(bad)).toBeNull()
    }
  })
})

describe('toLocalIsoDate() / toLocalIsoDateTime()', () => {
  it('reads the local calendar, not the UTC one', () => {
    // 23:30 local on 10 Sept. toISOString().slice(0,10) would return the 11th
    // for any positive UTC offset — which is how "today" disappeared from the
    // reschedule date picker before midnight.
    const d = new Date(2026, 8, 10, 23, 30, 0)
    expect(toLocalIsoDate(d)).toBe('2026-09-10')
    expect(toLocalIsoDateTime(d)).toBe('2026-09-10T23:30:00')
  })

  it('zero-pads single-digit months, days and times', () => {
    expect(toLocalIsoDateTime(new Date(2026, 0, 5, 7, 4, 9))).toBe('2026-01-05T07:04:09')
  })
})

describe('zonedWallClockToUtc()', () => {
  it('interprets the wall-clock in the given zone', () => {
    // 14:00 in Auckland on 15 July 2026 (NZST, UTC+12) is 02:00Z.
    expect(zonedWallClockToUtc('2026-07-15T14:00:00', 'Pacific/Auckland')!.toISOString())
      .toBe('2026-07-15T02:00:00.000Z')
  })

  it('gives a different instant for the same wall-clock in another zone', () => {
    expect(zonedWallClockToUtc('2026-07-15T14:00:00', 'America/Sao_Paulo')!.toISOString())
      .toBe('2026-07-15T17:00:00.000Z')
  })

  it('handles a daylight-saving offset change', () => {
    // January in Auckland is NZDT (UTC+13).
    expect(zonedWallClockToUtc('2026-01-15T14:00:00', 'Pacific/Auckland')!.toISOString())
      .toBe('2026-01-15T01:00:00.000Z')
  })

  it('accepts an optional seconds component', () => {
    expect(zonedWallClockToUtc('2026-07-15T14:00', 'Pacific/Auckland')!.toISOString())
      .toBe('2026-07-15T02:00:00.000Z')
  })

  it('returns null for malformed input rather than an Invalid Date', () => {
    for (const bad of ['', 'amanha', '2026-07-15', 'not-a-date']) {
      expect(zonedWallClockToUtc(bad, 'Pacific/Auckland')).toBeNull()
    }
  })
})

describe('zonedNowWallClock() / zonedDayOfWeek()', () => {
  it('reports the clock in the target zone, not the runner zone', () => {
    // 2026-07-15T23:00Z is 11:00 on the 16th in Auckland (UTC+12).
    const instant = new Date('2026-07-15T23:00:00Z')
    expect(zonedNowWallClock('Pacific/Auckland', instant)).toBe('2026-07-16T11:00:00')
    expect(zonedNowWallClock('America/Sao_Paulo', instant)).toBe('2026-07-15T20:00:00')
  })

  it('reports the weekday in the target zone', () => {
    // Same instant, two zones, two different calendar days -> two weekdays.
    const instant = new Date('2026-07-15T23:00:00Z') // Wed 15th UTC
    expect(zonedDayOfWeek('Pacific/Auckland', instant)).toBe(4) // Thursday
    expect(zonedDayOfWeek('America/Sao_Paulo', instant)).toBe(3) // Wednesday
  })
})

describe('shopDate()', () => {
  it("is the shop's calendar date, whatever the clock of whoever is looking says", () => {
    // 2026-11-28T20:00Z: already Sunday the 29th, 09:00, in Auckland
    // (NZDT, UTC+13); still Saturday the 28th in UTC and in Sao Paulo. The
    // admin dashboard's "Today" used the browser's date, so from Brazil it
    // counted the 28th's bookings while the shop was open on the 29th.
    const instant = new Date('2026-11-28T20:00:00Z')
    expect(shopDate('Pacific/Auckland', instant)).toBe('2026-11-29')
    expect(shopDate('America/Sao_Paulo', instant)).toBe('2026-11-28')
    expect(shopDate('UTC', instant)).toBe('2026-11-28')
  })

  it("turns over at the shop's midnight, not UTC's", () => {
    // 10:59Z and 11:00Z on the 28th straddle midnight in Auckland (UTC+13).
    expect(shopDate('Pacific/Auckland', new Date('2026-11-28T10:59:59Z'))).toBe('2026-11-28')
    expect(shopDate('Pacific/Auckland', new Date('2026-11-28T11:00:00Z'))).toBe('2026-11-29')
  })
})
