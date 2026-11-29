// Unit tests for pages/my.vue — the error toasts follow the page's language.
//
// Three of the page's failure messages were English literals passed as the
// fallback to apiErrorMessage, so a client reading the portal in Portuguese
// got "Could not cancel appointment" whenever the request failed without a
// message of its own (a network error, a timeout). Mounted in pt-BR with the
// real messages, and each request rejected the way a dropped connection does.
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import type { VueWrapper } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { createPinia } from 'pinia'
import { mockNuxtImport } from '@nuxt/test-utils/runtime'
import en from '~/i18n/locales/en.json'
import ptBR from '~/i18n/locales/pt-BR.json'
import { AppointmentStatus } from '~/types'

// ── Mocks ─────────────────────────────────────────────────────────────────────

// No `response` on the error: apiErrorMessage falls back to the page's text.
const offline = () => Promise.reject(new Error('Network Error'))

mockNuxtImport('useApi', () => () => ({
  api: {
    users: { me: () => Promise.resolve({ id: 42, customerId: 7, workerId: null }) },
    customers: {
      me: () => Promise.resolve({ id: 7, name: 'Alice Silva', email: 'alice@example.com', phoneNumber: '1' }),
      myLoyalty: offline,
      updateMe: offline,
    },
    appointments: {
      byCustomer: () => Promise.resolve([{
        id: 1,
        workerId: 3,
        workerName: 'João Pereira',
        customerId: 7,
        customerName: 'Alice Silva',
        serviceId: 5,
        serviceName: 'Corte',
        scheduledFor: '2099-06-01T10:00:00',
        status: AppointmentStatus.Scheduled,
        extraDetails: '',
        createdAt: '2024-01-01T00:00:00Z',
      }]),
      cancel: offline,
    },
    reviews: { mine: () => Promise.resolve([]) },
    waitlist: {
      mine: () => Promise.resolve([{
        id: 4,
        customerId: 7,
        customerName: 'Alice Silva',
        workerId: 3,
        workerName: 'João Pereira',
        serviceId: 5,
        serviceName: 'Corte',
        preferredDate: '2099-06-02',
        createdAt: '2026-11-01T00:00:00Z',
        notified: false,
      }]),
      remove: offline,
    },
  },
}))

mockNuxtImport('useAuth', () => () => ({ userId: { value: '42' }, logout: vi.fn() }))

const toast = vi.hoisted(() => ({ success: vi.fn(), error: vi.fn() }))
mockNuxtImport('useToast', () => () => toast)

mockNuxtImport('definePageMeta', () => vi.fn())

vi.mock('~/components/layout/PublicNavbar.vue', () => ({
  default: { name: 'LayoutPublicNavbar', render: () => null },
}))

// ── Helpers ───────────────────────────────────────────────────────────────────

beforeEach(() => {
  toast.error.mockReset()
})

async function mountPage(): Promise<VueWrapper> {
  const { default: Page } = await import('~/pages/my.vue')
  const i18n = createI18n({ legacy: false, locale: 'pt-BR', messages: { en, 'pt-BR': ptBR } })
  const wrapper = mount(Page, {
    global: {
      plugins: [createPinia(), i18n],
      stubs: { NuxtLink: { template: '<a><slot /></a>' }, teleport: true },
    },
  })
  await flushPromises()
  return wrapper
}

async function click(w: VueWrapper, label: string): Promise<void> {
  const button = w.findAll('button').find((b) => b.text().trim() === label)
  if (!button) throw new Error(`No "${label}" button`)
  await button.trigger('click')
  await flushPromises()
}

// ── Tests ─────────────────────────────────────────────────────────────────────

describe('/my in pt-BR — failure messages are Portuguese', () => {
  it('when cancelling an appointment fails', async () => {
    const wrapper = await mountPage()
    await click(wrapper, 'Cancelar agendamento')
    expect(toast.error).toHaveBeenCalledWith('Não foi possível cancelar o agendamento')
  })

  it('when leaving the waitlist fails', async () => {
    const wrapper = await mountPage()
    await click(wrapper, 'Sair da lista de espera')
    expect(toast.error).toHaveBeenCalledWith('Não foi possível sair da lista de espera')
  })

  it('when saving the profile fails', async () => {
    const wrapper = await mountPage()
    await click(wrapper, 'Editar')
    const profileForm = wrapper.findAll('form').find((f) => f.find('#edit-name').exists())!
    await profileForm.trigger('submit')
    await flushPromises()
    expect(toast.error).toHaveBeenCalledWith('Não foi possível atualizar seu perfil')
  })
})
