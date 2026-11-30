// Named route middleware that allows access only to authenticated admin users.
// Unauthenticated visitors go to /login; authenticated non-admins go to /.
// Applied via definePageMeta({ middleware: 'admin' }) on all /admin/* pages.
export default defineNuxtRouteMiddleware((to) => {
  // Runs on every navigation, inside the app-wide scope that is never
  // disposed. useAuth() reads the session cookie there without subscribing to
  // it, which is what keeps this from leaving a listener behind on each one —
  // see readTokenCookie.
  const { isLoggedIn, isAdmin } = useAuth()

  // Redirect unauthenticated users to the login page first, preserving where
  // they were headed — middleware/auth.ts already did this, so an admin
  // following a link to a specific record used to land on the dashboard after
  // signing in, with no way back to what they had clicked.
  if (!isLoggedIn.value) {
    return navigateTo(`/login?redirect=${encodeURIComponent(to.fullPath)}`)
  }

  // Authenticated users without the Admin role are sent to the public root.
  if (!isAdmin.value) return navigateTo('/')
})
