/** Shown when a list endpoint answers 200 with something that is not a list. */
export const NOT_A_LIST_MESSAGE = 'The server sent an unexpected response. Try again in a moment.'

/**
 * The body of a list endpoint, or an error if it is not a list.
 *
 * A gateway, a WAF or a CDN challenge page can answer 200 with HTML or an
 * error envelope instead of the JSON array. Coercing that to [] rendered an
 * empty table ("No services found") with no error anywhere, which is the very
 * thing the error state exists to prevent; assigning it as-is crashed the page
 * on the first `.filter`. Throwing sends it down the path a failed request
 * already takes: the error banner shows, and the rows already on screen stay.
 */
export function expectList<T>(data: unknown): T[] {
  if (!Array.isArray(data)) throw new Error(NOT_A_LIST_MESSAGE)
  return data as T[]
}
