// Pinia store for user accounts. Adds the unlock action on top of the standard
// CRUD pattern so an admin can clear an account lockout after failed login
// attempts. See sprint plan S3.1 for the full spec.
import type { User, UserRequest } from '~/types'

export const useUsersStore = defineStore('users', () => {
  // ── State ──────────────────────────────────────────────────────────────────

  // The full list of users returned by the last fetchAll call.
  const items = ref<User[]>([])

  // True while any async operation is in flight.
  const loading = ref(false)

  // Set to the error message when the last fetch failed; null otherwise.
  const error = ref<string | null>(null)

  // ── Dependencies ───────────────────────────────────────────────────────────

  const { api } = useApi()
  const toast = useToast()
  const signalr = useSignalR()

  // ── Actions ────────────────────────────────────────────────────────────────

  // Each fetchAll takes a ticket; only the newest one may write, as in
  // useResourceCrud. This store was written apart from it and never got the
  // guard: the list is refetched on every push from the users hub, and an
  // older, slower answer landing last overwrote the newer one.
  let requestSeq = 0

  // Loads every user from the API.
  async function fetchAll(): Promise<void> {
    const seq = ++requestSeq
    // Only while there is nothing on screen yet, as in useResourceCrud: a
    // refetch over rows already loaded must not swap them for skeletons.
    if (items.value.length === 0) loading.value = true
    error.value = null
    try {
      // Not a list means not data, whatever the status: see expectList.
      const data = expectList<User>(await api.users.all())
      if (seq !== requestSeq) return
      items.value = data
    } catch (e: unknown) {
      if (seq !== requestSeq) return
      error.value = (e as Error).message
    } finally {
      if (seq === requestSeq) loading.value = false
    }
  }

  // Creates a new user. Returns true on success.
  async function create(body: UserRequest): Promise<boolean> {
    try {
      await api.users.create(body)
      toast.success('User created')
      return true
    } catch (e: unknown) {
      toast.error(apiErrorMessage(e, 'Failed to create user'))
      return false
    }
  }

  // Updates an existing user. Returns true on success.
  async function update(id: number, body: UserRequest): Promise<boolean> {
    try {
      await api.users.update(id, body)
      toast.success('User updated')
      return true
    } catch (e: unknown) {
      toast.error(apiErrorMessage(e, 'Failed to update user'))
      return false
    }
  }

  // Removes a user. Returns true on success.
  async function remove(id: number): Promise<boolean> {
    try {
      await api.users.delete(id)
      toast.success('User removed')
      return true
    } catch (e: unknown) {
      toast.error(apiErrorMessage(e, 'Failed to remove user'))
      return false
    }
  }

  // Clears the account lockout for the given user. Calls the auth.unlock
  // endpoint (admin-only on the backend).
  async function unlock(userId: number): Promise<boolean> {
    try {
      await api.auth.unlock(userId)
      toast.success('User unlocked')
      return true
    } catch (e: unknown) {
      toast.error(apiErrorMessage(e, 'Failed to unlock user'))
      return false
    }
  }

  // Subscribes to the users SignalR hub.
  function subscribeRealtime(): () => void {
    return signalr.onUsersChanged(() => fetchAll())
  }

  return { items, loading, error, fetchAll, create, update, remove, unlock, subscribeRealtime }
})
