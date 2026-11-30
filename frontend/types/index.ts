// Central type definitions for the BarberShop frontend.
// Every interface mirrors the corresponding DTO in the ASP.NET Core 10 API.
// Numeric enum values MUST stay in sync with the backend — never renumber them.
// See sprint plan S1.3 for the full spec.

// ─── Enums ────────────────────────────────────────────────────────────────────

// Lifecycle states of an appointment as defined by the API.
export enum AppointmentStatus {
  Scheduled = 0,
  OnGoing = 1,
  Completed = 2,
  Cancelled = 3,
  Deleted = 4,
}

// Access-level roles attached to a user account.
// Note: 2 is intentionally absent — the backend skips that value.
export enum UserRole {
  Client = 0,
  User = 1,
  Admin = 3,
}

// How long a business closure lasts.
export enum ClosureType {
  UntilNextOpening = 0,
  UntilSpecificDate = 1,
}

// ─── Domain interfaces ────────────────────────────────────────────────────────

// A client who can book appointments. dateOfBirth is optional because the
// field may not be collected at registration time.
export interface Customer {
  id: number
  name: string
  dateOfBirth?: string | null
  email: string
  phoneNumber: string
}

// What POST /api/customers answers with: the new record, plus proof that this
// visit created it.
export interface CreatedCustomer extends Customer {
  /**
   * Short-lived proof that the caller created this customer. A booking for a
   * customer that is not the caller's own linked record must send it back
   * (see AppointmentRequest.bookingToken). Null when the caller is staff
   * (Admin/Worker), who book for anyone without one.
   */
  bookingToken: string | null
}

// A service offered by the barbershop (e.g. Haircut, Beard Trim).
export interface Service {
  id: number
  name: string
  description: string
  /** Duration in minutes. */
  duration: number
  /** Price in the shop's currency unit. */
  price: number
}

// A staff member who performs services. servicesId is the list of service IDs
// the worker is qualified for; providedServices is the expanded view.
export interface Worker {
  id: number
  name: string
  email: string
  phoneNumber: string
  address: string
  position: string
  wagePerHour: number
  /** Null when it was never given. */
  dateOfBirth: string | null
  /**
   * Write-only. Sent when creating or updating a worker to set which services
   * they perform; every read of /workers returns it as an empty array and puts
   * the real selection in `providedServices`. Read from that instead — code
   * that filtered on this field silently matched nothing.
   */
  servicesId: number[]
  /** The worker's services as returned by the API. Authoritative on read. */
  providedServices: Service[]
}

// A scheduled appointment joining one worker, one customer, and one service.
export interface Appointment {
  id: number
  workerName: string
  workerId: number
  customerName: string
  customerId: number
  serviceName: string
  serviceId: number
  /** ISO 8601 date-time string. */
  scheduledFor: string
  status: AppointmentStatus
  /** Set when status transitions to Completed. */
  completedAt?: string
  extraDetails: string
  /** ISO 8601 date-time string when the record was created. */
  createdAt: string
  /** Shared by every occurrence of a recurring booking; absent for one-off appointments. */
  recurrenceId?: string
}

// Payload sent to the API when creating or updating an appointment.
export interface AppointmentRequest {
  workerId: number
  customerId: number
  serviceId: number
  /** ISO 8601 date-time string. */
  scheduledFor: string
  status: AppointmentStatus
  extraDetails?: string
  /**
   * The bookingToken from creating this customer (see CreatedCustomer).
   * Required when the caller is anonymous, or signed in and booking for a
   * customer other than their own linked one; the API answers 403 without it.
   * Staff, and a client booking for their own record, leave it out.
   */
  bookingToken?: string
}

// Payload for booking a weekly-recurring series in one request.
export interface RecurringAppointmentRequest {
  workerId: number
  customerId: number
  serviceId: number
  /** ISO 8601 date-time string of the first occurrence. */
  scheduledFor: string
  extraDetails?: string
  /** Total number of occurrences to attempt, including the first (1–12). */
  repeatWeeks: number
  /** Same rule as AppointmentRequest.bookingToken. */
  bookingToken?: string
}

// Outcome of a recurring booking: what was actually created vs. skipped
// because that week's slot was already taken.
export interface RecurringAppointmentResult {
  recurrenceId: string
  created: Appointment[]
  /** ISO 8601 date-time strings of occurrences that conflicted and were skipped. */
  skippedDates: string[]
}

// A user account that can authenticate and optionally be linked to a customer
// or worker record via the optional foreign keys.
export interface User {
  id: number
  customerId?: number
  workerId?: number
  email: string
  userRole: UserRole
  isActive: boolean
  /** ISO 8601 date-time string. */
  createdAt: string
  /** ISO 8601 date-time string; present only when the account is locked out. */
  lockoutEnd?: string
}

// Payload for creating or updating a user account.
export interface UserRequest {
  customerId?: number
  workerId?: number
  email: string
  /**
   * The plain-text password, despite the name — this field is sent on the way
   * *in* and hashed server-side. Named after the column rather than the
   * payload, which invites a future reader to assume it is already hashed and
   * skip the strength check, or to log it as if it were harmless.
   */
  passwordHash: string
  userRole: UserRole
  isActive: boolean
}

// Opening hours for a single day of the week.
// All time fields arrive as "HH:mm:ss" (24-hour), not "HH:mm": the API models
// them as TimeSpan, which System.Text.Json serialises with seconds. The admin
// pages convert with toInputTime/toApiTime, so the seconds are real and any new
// consumer comparing against a bare "HH:mm" literal will silently never match.
// Break fields are optional — not every day has a break period.
export interface BusinessSchedule {
  id: number
  /** 0 = Sunday … 6 = Saturday, matching JavaScript's Date.getDay(). */
  dayOfWeek: number
  isOpen: boolean
  openTime?: string
  closeTime?: string
  breakStart?: string
  breakEnd?: string
}

// A worker's own override of the shop's shared BusinessSchedule for one day
// of the week. A day missing from the worker's override list means they
// follow the shop default for that day.
export interface WorkerSchedule {
  id: number
  workerId: number
  /** 0 = Sunday … 6 = Saturday, matching JavaScript's Date.getDay(). */
  dayOfWeek: number
  isOpen: boolean
  openTime?: string
  closeTime?: string
  breakStart?: string
  breakEnd?: string
}

// A closure period during which the shop is shut regardless of the regular
// weekly schedule (e.g. public holidays, refurbishments).
export interface WorkingHours {
  id: number
  /** ISO 8601 date-time string for the start of the closure. */
  closedFrom: string
  /** Present only when closureType is UntilSpecificDate. */
  closedUntil?: string
  reason: string
  closureType: ClosureType
}

// Server-computed booking availability for a worker on a given day.
export interface AvailabilityResponse {
  workerId: number
  serviceId: number
  /** Requested day, yyyy-MM-dd. */
  date: string
  /** Bookable start times ("HH:mm"), already filtered server-side. */
  slots: string[]
  /** False when the day is outside the shop's schedule (or already past) —
   *  as opposed to open with every slot taken. */
  isOpen: boolean
}

// A customer's rating of a completed appointment.
export interface Review {
  id: number
  appointmentId: number
  customerId: number
  customerName: string
  workerId: number
  workerName: string
  serviceName: string
  /** 1–5. */
  rating: number
  comment: string
  /** ISO 8601 date-time string. */
  createdAt: string
}

// Payload sent to POST /api/reviews.
export interface ReviewRequest {
  appointmentId: number
  rating: number
  comment?: string
}

// Aggregate rating for one worker, used to render star badges in bulk.
export interface WorkerRatingSummary {
  workerId: number
  averageRating: number
  reviewCount: number
}

// A customer's progress toward their next loyalty reward.
export interface LoyaltyStatus {
  completedVisits: number
  visitsForReward: number
  visitsUntilReward: number
  rewardReady: boolean
}

// Revenue earned by a single service, part of ReportsSummary.
export interface ServiceRevenue {
  serviceId: number
  serviceName: string
  revenue: number
  completedCount: number
}

// Revenue earned by a single worker, part of ReportsSummary.
export interface WorkerRevenue {
  workerId: number
  workerName: string
  revenue: number
  completedCount: number
}

// Revenue and volume rollup for the admin dashboard's analytics panel.
export interface ReportsSummary {
  totalRevenue: number
  revenueLast30Days: number
  completedCount: number
  cancelledCount: number
  /** 0–1 fraction; multiply by 100 for a percentage. */
  cancellationRate: number
  topServicesByRevenue: ServiceRevenue[]
  topWorkersByRevenue: WorkerRevenue[]
}

// A customer's request to be notified if a slot opens up on a fully-booked day.
export interface WaitlistEntry {
  id: number
  customerId: number
  customerName: string
  workerId: number
  workerName: string
  serviceId: number
  serviceName: string
  /** Date only (yyyy-MM-dd) — any open slot that day satisfies the request. */
  preferredDate: string
  /** ISO 8601 date-time string. */
  createdAt: string
  notified: boolean
}

// Payload sent to POST /api/waitlist.
export interface WaitlistRequest {
  workerId: number
  serviceId: number
  preferredDate: string
}

// ─── Auth ─────────────────────────────────────────────────────────────────────

// Credentials sent to POST /api/auth/login.
// rememberMe selects the session length: 12 hours when false, 30 days when
// true, on both the token's exp and the cookie's max-age.
//
// This comment was previously accurate about the intent and wrong about the
// behaviour — the API accepted the flag and ignored it, issuing a 365-day
// token either way. The backend now honours it (see TokenService).
export interface LoginRequest {
  email: string
  password: string
  rememberMe?: boolean
}

// Payload sent to POST /api/auth/google when using the Google Identity
// Services flow. rememberMe behaves the same as in LoginRequest.
export interface GoogleLoginRequest {
  idToken: string
  rememberMe?: boolean
}

// Response from both /api/auth/login and /api/auth/google on success.
export interface AuthResponse {
  token: string
  email: string
  /**
   * Role *name* ("Admin" / "User" / "Client") — a string here, while
   * User.userRole above is the numeric enum. Not an oversight: the JWT's role
   * claim is also written as a name, and useAuth compares against that, so the
   * two must agree. Changing either side alone breaks authorisation silently.
   */
  userRole: string
}

// ─── UI ───────────────────────────────────────────────────────────────────────

// An in-app toast notification managed by useToast.
export interface Toast {
  id: string
  type: 'success' | 'error' | 'warning' | 'info'
  message: string
  /** Auto-dismiss delay in milliseconds; defaults to 4 000 in useToast. */
  duration?: number
}

// Normalised shape of an error returned by the API interceptor.
export interface ApiError {
  message: string
  statusCode: number
}

/** A shared login of the Portfolio demo API (GET /api/demo). */
export interface DemoAccount {
  email: string
  password: string
  /** API role name: 'Admin' | 'User' (barber) | 'Client'. */
  role: string
  description: string
}

/** GET /api/demo — only served by the API's Portfolio environment. */
export interface DemoInfo {
  mode: string
  database: string
  resetIntervalHours: number | null
  lastResetUtc: string | null
  nextResetUtc: string | null
  accounts: DemoAccount[]
}
