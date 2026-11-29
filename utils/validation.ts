// Shared validation rules and safe-navigation helpers.

/**
 * Minimum password length, enforced identically everywhere a password is set.
 *
 * The three entry points used to disagree: signup accepted 6 characters while
 * the reset and change-password forms rejected anything under 8. A user who
 * signed up with a 6-character password and later tried to change it was told
 * their new password was too short while their current one — the same length —
 * was evidently fine, which reads as the system being broken. The highest-
 * volume path was also the weakest of the three.
 */
export const MIN_PASSWORD_LENGTH = 8

/**
 * Narrows a `?redirect=` query value to an internal path.
 *
 * Nuxt's navigateTo already refuses absolute and protocol-relative URLs, so the
 * classic open redirect is closed by the framework — but that is an incidental
 * defence, not a stated one, and it can change between versions. Requiring a
 * single leading slash makes the constraint explicit and local.
 *
 * Also rejects backslashes, which some URL parsers normalise to `/`.
 */
export function safeRedirect(raw: unknown, fallback: string): string {
  const value = typeof raw === 'string' ? raw : ''
  // Control characters and backslashes anywhere, not only right after the
  // first slash. Browsers delete tabs and newlines from a URL before parsing
  // it, so "/\t/evil.com" passed the check below and then became
  // "//evil.com", a link to another site.
  // eslint-disable-next-line no-control-regex
  if (/[\u0000-\u001F\u007F\\]/.test(value)) return fallback
  if (!/^\/(?![/\\])/.test(value)) return fallback
  return value
}
