// Unit tests for utils/validation.ts — safeRedirect, which decides where
// /login sends a visitor after signing in (the ?redirect= parameter).
import { describe, it, expect } from 'vitest'
import { safeRedirect } from '~/utils/validation'

describe('safeRedirect()', () => {
  it('keeps a path on this site', () => {
    expect(safeRedirect('/admin/reviews?tab=2', '/')).toBe('/admin/reviews?tab=2')
  })

  it('refuses links to other sites', () => {
    expect(safeRedirect('https://evil.test', '/')).toBe('/')
    expect(safeRedirect('//evil.test', '/')).toBe('/')
    expect(safeRedirect('/\\evil.test', '/')).toBe('/')
  })

  it('refuses a path that a browser would turn into another site', () => {
    // Browsers drop tabs and newlines from URLs before parsing, so these
    // become "//evil.test" after they have passed a check that only looked
    // at the character right after the first slash.
    expect(safeRedirect('/\t/evil.test', '/')).toBe('/')
    expect(safeRedirect('/\n/evil.test', '/')).toBe('/')
    expect(safeRedirect('/x\\..\\evil', '/')).toBe('/')
  })

  it('falls back for anything that is not a string', () => {
    expect(safeRedirect(undefined, '/home')).toBe('/home')
    expect(safeRedirect(['/admin'], '/home')).toBe('/home')
  })
})
