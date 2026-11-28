<script setup lang="ts">
// Portfolio demo helper (rendered only when runtimeConfig.public.demoMode).
// Reads GET /api/demo — the shared logins and the next scheduled data reset —
// and offers one-click sign-in per role, so a visitor (e.g. inside the
// PortfolioHub iframe) can explore every portal without typing credentials.
import type { DemoAccount, DemoInfo } from '~/types'

const { api } = useApi()
const { login, userEmail } = useAuth()

const info = ref<DemoInfo | null>(null)
const unavailable = ref(false)
const busy = ref<string | null>(null)

// API role → where that role lands and how it is labelled here.
const ROLE_HOME: Record<string, string> = { Admin: '/admin', User: '/worker', Client: '/my' }
const ROLE_LABEL: Record<string, string> = { Admin: 'Admin', User: 'Barber', Client: 'Client' }

// Expanded by default; the visitor's choice survives navigation and reloads
// within the tab. Storage can be unavailable (privacy mode, sandboxed iframe).
const STORAGE_KEY = 'bs_demo_banner_open'
const open = ref(true)

// Ticks once a minute so the "next reset" countdown stays current.
const now = ref(Date.now())
let timer: ReturnType<typeof setInterval> | undefined

onMounted(async () => {
  try {
    open.value = sessionStorage.getItem(STORAGE_KEY) !== 'false'
  } catch {
    // keep the default
  }
  timer = setInterval(() => (now.value = Date.now()), 60_000)
  try {
    info.value = await api.demo.info()
  } catch {
    unavailable.value = true
  }
})

onUnmounted(() => clearInterval(timer))

watch(open, (value) => {
  try {
    sessionStorage.setItem(STORAGE_KEY, String(value))
  } catch {
    // not persisted — fine
  }
})

const resetText = computed(() => {
  const next = info.value?.nextResetUtc
  if (!next) return null
  const minutes = Math.max(0, Math.round((Date.parse(next) - now.value) / 60_000))
  const every = info.value?.resetIntervalHours
  const inText = minutes >= 60 ? `${Math.floor(minutes / 60)} h ${minutes % 60} min` : `${minutes} min`
  return `${every ? `Data resets every ${every} h` : 'Data resets automatically'} — next in ${inText}.`
})

async function signInAs(account: DemoAccount): Promise<void> {
  busy.value = account.email
  const ok = await login(account.email, account.password)
  busy.value = null
  if (ok) await navigateTo(ROLE_HOME[account.role] ?? '/')
}
</script>

<template>
  <div class="fixed bottom-4 right-4 z-[9998] max-w-[calc(100vw-2rem)] text-sm">
    <!-- Collapsed: a single pill. -->
    <button
      v-if="!open"
      type="button"
      class="flex items-center gap-2 rounded-full border border-gold-500/40 bg-obsidian-950/95
             px-4 py-2 font-medium text-gold-400 shadow-lg backdrop-blur hover:border-gold-500/70"
      aria-label="Show demo logins"
      @click="open = true"
    >
      <span class="h-2 w-2 rounded-full bg-gold-400" aria-hidden="true" />
      Demo logins
    </button>

    <!-- Expanded: logins, one-click sign-in and reset schedule. -->
    <section
      v-else
      class="w-80 rounded-xl border border-gold-500/30 bg-obsidian-950/95 p-4 text-primary
             shadow-2xl backdrop-blur"
      aria-label="Portfolio demo"
    >
      <header class="mb-3 flex items-start justify-between gap-3">
        <div>
          <p class="font-display text-base text-gold-400">Portfolio demo</p>
          <p class="mt-0.5 text-xs text-secondary">
            Shared sample data — create, edit and delete freely.
          </p>
        </div>
        <button
          type="button"
          class="rounded px-1.5 text-lg leading-none text-secondary hover:text-primary"
          aria-label="Hide demo logins"
          @click="open = false"
        >
          ×
        </button>
      </header>

      <p v-if="unavailable" class="text-xs text-secondary">
        The demo API is not reachable right now.
      </p>

      <ul v-else-if="info" class="space-y-2">
        <li
          v-for="account in info.accounts"
          :key="account.email"
          class="flex items-center justify-between gap-3 rounded-lg border border-white/5 px-3 py-2"
          :class="userEmail === account.email ? 'border-gold-500/40 bg-gold-500/5' : ''"
        >
          <div class="min-w-0">
            <p class="font-medium">{{ ROLE_LABEL[account.role] ?? account.role }}</p>
            <p class="truncate font-mono text-xs text-secondary" :title="account.description">
              {{ account.email }} / {{ account.password }}
            </p>
          </div>
          <button
            type="button"
            class="btn btn-outline btn-sm shrink-0"
            :disabled="busy !== null"
            :data-testid="`demo-signin-${account.role}`"
            @click="signInAs(account)"
          >
            {{ busy === account.email ? '…' : userEmail === account.email ? 'Signed in' : 'Sign in' }}
          </button>
        </li>
      </ul>

      <p v-else class="text-xs text-secondary">Loading demo logins…</p>

      <p v-if="resetText" class="mt-3 text-xs text-secondary">{{ resetText }}</p>
    </section>
  </div>
</template>
