// Axios HTTP client composable. Exposes a singleton instance with auth
// interceptors and a typed endpoint map for every resource in the API.
// Singleton is created once per runtime (one console.warn in dev confirms this).
// See sprint plan S1.4 for the full endpoint contract.
import axios from 'axios'
import type { AxiosInstance } from 'axios'
import type {
  AuthResponse,
  LoginRequest,
  Appointment,
  AppointmentRequest,
  AppointmentStatus,
  Worker,
  Customer,
  Service,
  User,
  UserRequest,
  BusinessSchedule,
  WorkerSchedule,
  WorkingHours,
  AvailabilityResponse,
  Review,
  ReviewRequest,
  WorkerRatingSummary,
  LoyaltyStatus,
  ReportsSummary,
  RecurringAppointmentRequest,
  RecurringAppointmentResult,
  WaitlistEntry,
  WaitlistRequest,
} from '~/types'

// Module-level singleton — client-side only (see useApi() below). A Nitro
// server process handles many concurrent requests from different users in
// the same JS runtime, so a module-level instance there would leak across
// requests; a browser tab has exactly one user, so caching here is safe.
let _clientAxios: AxiosInstance | null = null

// Reads the auth cookie straight from document.cookie.
//
// Deliberately NOT useCookie(): every useCookie() call registers a listener on
// window.cookieStore (or a BroadcastChannel) plus a watcher, and only registers
// its cleanup when there is an active Vue effect scope. Axios interceptors run
// in a microtask, where the scope has already been restored — so nothing was
// ever cleaned up. A busy admin session issuing a few hundred requests
// accumulated a few hundred permanent listeners, each one re-running on every
// cookie write anywhere in the app, and the tab got slower through the day with
// nothing in the console to explain it.
function readTokenCookie(): string | null {
  if (import.meta.server || typeof document === 'undefined') return null
  const match = document.cookie.match(/(?:^|;\s*)bs_token=([^;]*)/)
  return match?.[1] ? decodeURIComponent(match[1]) : null
}

// True while a 401-triggered redirect is already on its way, so a burst of
// parallel failures produces one navigation instead of one per request.
let _redirectingToLogin = false

// Creates an Axios instance using runtime config and wires both interceptors.
// `serverToken` is only supplied on the server, where the cookie has to be
// captured in a real Nuxt context before the interceptor runs.
function createAxiosInstance(baseURL: string, serverToken?: string | null): AxiosInstance {
  const instance = axios.create({
    baseURL,
    timeout: 15_000,
  })

  // Request interceptor: attach the JWT from the bs_token cookie when present.
  instance.interceptors.request.use((config) => {
    // Reading the cookie on every request so token refresh / logout works
    // without recreating the Axios instance.
    const token = import.meta.server ? serverToken : readTokenCookie()
    if (token) {
      config.headers.Authorization = `Bearer ${token}`
    }
    return config
  })

  // Response interceptor: handle 401 globally (token expired or revoked).
  instance.interceptors.response.use(
    // Pass successful responses through unchanged.
    (response) => response,
    (error) => {
      // Server-side: no cookie to clear and no router to navigate. Let the
      // caller deal with it rather than reaching for client-only composables
      // from a microtask, where the Nuxt instance is unavailable.
      if (error.response?.status !== 401 || !import.meta.client) {
        return Promise.reject(error)
      }

      // Only tear down the session if the token that failed is still the
      // current one. A request in flight when the user signed out — or when a
      // second person signed in on a shared device — comes back 401 carrying
      // the *old* token, and clearing unconditionally wiped the freshly issued
      // one, bouncing the new user straight back to the login screen.
      const sentWith = String(error.config?.headers?.Authorization ?? '').replace('Bearer ', '')
      const current = readTokenCookie()
      if (!sentWith || sentWith !== current) {
        return Promise.reject(error)
      }

      // The cookie and the in-memory state together: clearing only the cookie
      // left the app believing it was signed in. See clearAuthState.
      useCookie('bs_token').value = null
      clearAuthState()

      if (!_redirectingToLogin) {
        _redirectingToLogin = true
        // Preserve where the user was, the same way middleware/auth.ts does —
        // this handler used to drop it, so an expired session on
        // /admin/reviews came back to a generic /admin after signing in again.
        const target = useRoute().fullPath
        const redirect = target && target !== '/login'
          ? `/login?redirect=${encodeURIComponent(target)}`
          : '/login'
        Promise.resolve(navigateTo(redirect)).finally(() => {
          _redirectingToLogin = false
        })
      }

      // Re-throw so calling code can handle non-auth errors itself.
      return Promise.reject(error)
    },
  )

  return instance
}

// Returns an Axios instance (cached client-side, fresh per call on the
// server — see the comment on _clientAxios) and the typed api map.
export function useApi() {
  const config = useRuntimeConfig()

  let ax: AxiosInstance
  if (import.meta.server) {
    // SSR data fetching: a relative apiBase (the client-side default, proxied
    // through nginx) can't be resolved without a browser location, so use the
    // internal Docker service URL instead. Never cached across requests.
    //
    // The token is read here, in the composable body where a Nuxt instance is
    // guaranteed, and captured for the interceptor. Calling useCookie() from
    // inside the interceptor would run it in a microtask, where useNuxtApp()
    // throws "nuxt instance unavailable" — an error that would only surface
    // the first time someone added a server-rendered API call.
    ax = createAxiosInstance(
      config.apiBaseInternal || (config.public.apiBase as string),
      useCookie<string | null>('bs_token').value,
    )
  } else {
    if (!_clientAxios) {
      _clientAxios = createAxiosInstance(config.public.apiBase as string)
    }
    ax = _clientAxios
  }

  // ── Generic typed HTTP helpers ──────────────────────────────────────────

  // Sends a GET request and returns the typed response body.
  async function get<T>(url: string, params?: Record<string, unknown>): Promise<T> {
    const response = await ax.get<T>(url, { params })
    return response.data
  }

  // Sends a POST request and returns the typed response body.
  async function post<T>(url: string, body?: unknown): Promise<T> {
    const response = await ax.post<T>(url, body)
    return response.data
  }

  // Sends a PUT request and returns the typed response body.
  async function put<T>(url: string, body?: unknown): Promise<T> {
    const response = await ax.put<T>(url, body)
    return response.data
  }

  // Sends a PATCH request and returns the typed response body.
  async function patch<T>(url: string, body?: unknown): Promise<T> {
    const response = await ax.patch<T>(url, body)
    return response.data
  }

  // Sends a DELETE request and returns the typed response body.
  async function del<T>(url: string): Promise<T> {
    const response = await ax.delete<T>(url)
    return response.data
  }

  // ── Endpoint maps ────────────────────────────────────────────────────────

  const api = {
    // Authentication endpoints.
    auth: {
      login: (body: LoginRequest) => post<AuthResponse>('/api/auth/login', body),
      // rememberMe controls how long the frontend persists the auth cookie;
      // the JWT itself stays valid until logout or a credential change.
      google: (idToken: string, rememberMe: boolean = false) =>
        post<AuthResponse>('/api/auth/google', { idToken, rememberMe }),
      register: (body: { name: string; email: string; password: string; phoneNumber: string; dateOfBirth: string | null }) =>
        post<AuthResponse>('/api/auth/register', body),
      unlock: (userId: number) => post<string>(`/api/auth/unlock/${userId}`),
      // Rotates the server-side SecurityStamp, revoking every JWT previously
      // issued for the calling user.
      logout: () => post<string>('/api/auth/logout'),
      // Self-service password change; on success the server revokes all
      // sessions so the user must sign in again with the new password.
      changePassword: (currentPassword: string, newPassword: string) =>
        post<string>('/api/auth/change-password', { currentPassword, newPassword }),
      // Always resolves with a generic message, whether or not the email is
      // registered — the API never reveals which emails have accounts.
      forgotPassword: (email: string) => post<string>('/api/auth/forgot-password', { email }),
      resetPassword: (token: string, newPassword: string) =>
        post<string>('/api/auth/reset-password', { token, newPassword }),
    },

    // Appointment CRUD and query endpoints.
    appointments: {
      all: () => get<Appointment[]>('/api/appointments/all'),
      byId: (id: number) => get<Appointment>(`/api/appointments/${id}`),
      create: (body: AppointmentRequest) => post<Appointment>('/api/appointments', body),
      // Books up to repeatWeeks occurrences 7 days apart in one request;
      // conflicting weeks are skipped rather than failing the whole series.
      createRecurring: (body: RecurringAppointmentRequest) =>
        post<RecurringAppointmentResult>('/api/appointments/recurring', body),
      update: (id: number, body: AppointmentRequest) =>
        put<Appointment>(`/api/appointments/${id}`, body),
      // Worker portal status transition (start / complete / no-show).
      changeStatus: (id: number, status: AppointmentStatus) =>
        patch<Appointment>(`/api/appointments/${id}/status`, { status }),
      delete: (id: number) => del<null>(`/api/appointments/${id}`),
      byRange: (start: string, end: string) =>
        get<Appointment[]>('/api/appointments/range', { dateStart: start, dateEnd: end }),
      byWorker: (workerId: number) =>
        get<Appointment[]>(`/api/appointments/worker/${workerId}`),
      byCustomer: (customerId: number) =>
        get<Appointment[]>(`/api/appointments/customer/${customerId}`),
      byService: (serviceId: number) =>
        get<Appointment[]>(`/api/appointments/service/${serviceId}`),
      byStatus: (status: AppointmentStatus) =>
        get<Appointment[]>(`/api/appointments/status/${status}`),
      // Shifts a batch of appointments by the given HH:MM:SS timespan.
      delay: (idList: number[], timeSpan: string) =>
        post<null>('/api/appointments/delay', { idList, timeSpan }),
      // Cancels a batch of appointments in one request.
      cancel: (idList: number[]) => post<null>('/api/appointments/cancel', { idList }),
    },

    // Worker CRUD and service-filter endpoints.
    workers: {
      all: () => get<Worker[]>('/api/workers/all'),
      byId: (id: number) => get<Worker>(`/api/workers/${id}`),
      create: (body: Partial<Worker>) => post<Worker>('/api/workers', body),
      update: (id: number, body: Partial<Worker>) => put<Worker>(`/api/workers/${id}`, body),
      delete: (id: number) => del<null>(`/api/workers/${id}`),
      servicesByWorker: (id: number) => get<Service[]>(`/api/workers/by-worker/${id}`),
      workersByService: (id: number) => get<Worker[]>(`/api/workers/by-service/${id}`),
      // Server-computed bookable "HH:mm" slots for a worker+date+service.
      // Replaces the old client-side slot math (which required downloading
      // every appointment of the worker).
      availability: (id: number, date: string, serviceId: number) =>
        get<AvailabilityResponse>(
          `/api/workers/${id}/availability?date=${date}&serviceId=${serviceId}`,
        ),
    },

    // Customer CRUD endpoints.
    customers: {
      all: () => get<Customer[]>('/api/customers/all'),
      byId: (id: number) => get<Customer>(`/api/customers/${id}`),
      // Own record / update — the only customer endpoints usable by a client
      // (the id-based ones are Admin-only).
      me: () => get<Customer>('/api/customers/me'),
      updateMe: (body: Partial<Customer>) => put<Customer>('/api/customers/me', body),
      // Completed-visit progress toward the next configurable reward.
      myLoyalty: () => get<LoyaltyStatus>('/api/customers/me/loyalty'),
      create: (body: Partial<Customer>) => post<Customer>('/api/customers', body),
      update: (id: number, body: Partial<Customer>) =>
        put<Customer>(`/api/customers/${id}`, body),
      delete: (id: number) => del<null>(`/api/customers/${id}`),
    },

    // Service CRUD endpoints.
    services: {
      all: () => get<Service[]>('/api/services/all'),
      byId: (id: number) => get<Service>(`/api/services/${id}`),
      create: (body: Partial<Service>) => post<Service>('/api/services', body),
      update: (id: number, body: Partial<Service>) => put<Service>(`/api/services/${id}`, body),
      delete: (id: number) => del<null>(`/api/services/${id}`),
    },

    // User account management endpoints (note: no /api prefix per the spec).
    users: {
      all: () => get<User[]>('/users/all'),
      // Own record of the authenticated user — the only /users endpoint that
      // does not require the Admin role. Used by /my and /worker to resolve
      // the linked customerId/workerId.
      me: () => get<User>('/users/me'),
      byId: (id: number) => get<User>(`/users/${id}`),
      create: (body: UserRequest) => post<User>('/users', body),
      update: (id: number, body: UserRequest) => put<User>(`/users/${id}`, body),
      delete: (id: number) => del<null>(`/users/${id}`),
    },

    // Business schedule and closure endpoints.
    schedule: {
      getSchedule: () => get<BusinessSchedule[]>('/api/working-hours/schedule'),
      getByDay: (day: number) => get<BusinessSchedule>(`/api/working-hours/schedule/${day}`),
      updateSchedule: (id: number, body: Partial<BusinessSchedule>) =>
        put<BusinessSchedule>(`/api/working-hours/schedule/${id}`, body),
      getClosures: () => get<WorkingHours[]>('/api/working-hours/closures'),
      addClosure: (body: Partial<WorkingHours>) =>
        post<WorkingHours>('/api/working-hours/closures', body),
      removeClosure: (id: number) => del<null>(`/api/working-hours/closures/${id}`),
      isOpen: (dateTime: string) =>
        get<{ isOpen: boolean }>('/api/working-hours/is-open', { dateTime }),
    },

    // Per-worker schedule overrides — a day missing here falls back to the
    // shop's shared schedule (see api.schedule above).
    workerSchedule: {
      getByWorker: (workerId: number) =>
        get<WorkerSchedule[]>(`/api/workers/${workerId}/schedule`),
      upsert: (workerId: number, dayOfWeek: number, body: Partial<WorkerSchedule>) =>
        put<WorkerSchedule>(`/api/workers/${workerId}/schedule/${dayOfWeek}`, body),
      removeOverride: (workerId: number, dayOfWeek: number) =>
        del<null>(`/api/workers/${workerId}/schedule/${dayOfWeek}`),
    },

    // Post-appointment review endpoints.
    reviews: {
      create: (body: ReviewRequest) => post<Review>('/api/reviews', body),
      byWorker: (workerId: number) => get<Review[]>(`/api/reviews/worker/${workerId}`),
      // Bulk average+count per worker — avoids one request per worker card
      // when rendering ratings in the booking flow.
      summary: () => get<WorkerRatingSummary[]>('/api/reviews/summary'),
      // The caller's own reviews — used to hide "Leave a review" once an
      // appointment already has one.
      mine: () => get<Review[]>('/api/reviews/mine'),
      all: () => get<Review[]>('/api/reviews/all'),
      delete: (id: number) => del<null>(`/api/reviews/${id}`),
    },

    // Admin analytics.
    reports: {
      summary: () => get<ReportsSummary>('/api/reports/summary'),
    },

    // Waitlist for fully-booked days.
    waitlist: {
      join: (body: WaitlistRequest) => post<WaitlistEntry>('/api/waitlist', body),
      mine: () => get<WaitlistEntry[]>('/api/waitlist/mine'),
      all: () => get<WaitlistEntry[]>('/api/waitlist/all'),
      // Removes the caller's own entry (or, for an Admin, any entry).
      remove: (id: number) => del<null>(`/api/waitlist/${id}`),
    },
  }

  return { api }
}
