// Unit tests for the client portal's cards in Portuguese.
//
// These cards carried English literals ("with", "· Notified", "Leave
// waitlist", "completed visits", the period filter's labels) and formatted
// dates with dayjs format strings, whose month names and "[at]" are English
// whatever the page's language. A client reading /my in pt-BR got a portal
// that was half Portuguese, half English. Mounted here with the real pt-BR
// messages, so a key missing from that file shows up as a failure too.
import { describe, it, expect } from 'vitest'
import { mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import en from '~/i18n/locales/en.json'
import ptBR from '~/i18n/locales/pt-BR.json'
import { AppointmentStatus } from '~/types'
import type { Appointment, Customer, LoyaltyStatus, WaitlistEntry } from '~/types'

function i18nFor(locale: 'en' | 'pt-BR') {
  return createI18n({ legacy: false, locale, messages: { en, 'pt-BR': ptBR } })
}

const APPOINTMENT: Appointment = {
  id: 1,
  workerId: 3,
  workerName: 'João Pereira',
  customerId: 7,
  customerName: 'Alice Silva',
  serviceId: 5,
  serviceName: 'Corte',
  scheduledFor: '2026-11-29T09:05:00',
  status: AppointmentStatus.Scheduled,
  extraDetails: '',
  createdAt: '2024-01-01T00:00:00Z',
}

const ENTRY: WaitlistEntry = {
  id: 4,
  customerId: 7,
  customerName: 'Alice Silva',
  workerId: 3,
  workerName: 'João Pereira',
  serviceId: 5,
  serviceName: 'Corte',
  preferredDate: '2026-12-05',
  createdAt: '2026-11-01T00:00:00Z',
  notified: true,
}

describe('client AppointmentCard — date follows the active locale', () => {
  async function cardText(locale: 'en' | 'pt-BR'): Promise<string> {
    const { default: Card } = await import('~/components/client/AppointmentCard.vue')
    const wrapper = mount(Card, {
      props: { appointment: APPOINTMENT, canCancel: true, cancelling: false },
      global: { plugins: [i18nFor(locale)] },
    })
    return wrapper.text()
  }

  it('dates a booking in Portuguese in pt-BR', async () => {
    const text = await cardText('pt-BR')
    // The bug: "Nov 29, 2026 at 09:05" on an otherwise Portuguese page.
    expect(text).toContain('29 de nov. de 2026 às 09:05')
    expect(text).not.toContain('Nov 29')
    expect(text).not.toContain(' at ')
  })

  it('keeps the English format it always had in en', async () => {
    expect(await cardText('en')).toContain('Nov 29, 2026 at 09:05')
  })
})

describe('client WaitlistCard — Portuguese in pt-BR', () => {
  async function mountCard(leavingId: number | null) {
    const { default: Card } = await import('~/components/client/WaitlistCard.vue')
    return mount(Card, {
      props: { entries: [ENTRY], leavingId },
      global: { plugins: [i18nFor('pt-BR')] },
    })
  }

  it('renders the entry, its date and the notified mark in Portuguese', async () => {
    const text = (await mountCard(null)).text()

    expect(text).toContain('Corte com João Pereira')
    expect(text).toContain('05 de dez. de 2026')
    expect(text).toContain('Notificado')
    expect(text).toContain('Sair da lista de espera')
    expect(text).not.toMatch(/ with |Notified|Leave waitlist|Dec 05/)
  })

  it('shows the in-flight label in Portuguese', async () => {
    const text = (await mountCard(ENTRY.id)).text()
    expect(text).toContain('Saindo…')
    expect(text).not.toContain('Leaving')
  })
})

describe('client ProfileCard — Portuguese in pt-BR', () => {
  const customer: Customer = { id: 7, name: 'Alice Silva', email: 'alice@example.com', phoneNumber: '1' }
  const loyalty: LoyaltyStatus = {
    completedVisits: 3, visitsForReward: 10, visitsUntilReward: 7, rewardReady: false,
  }

  it('counts completed visits and labels the save button in Portuguese', async () => {
    const { default: Card } = await import('~/components/client/ProfileCard.vue')
    const wrapper = mount(Card, {
      props: { customer, loyalty, loyaltyProgressPercent: 30, saving: false },
      global: { plugins: [i18nFor('pt-BR')] },
    })
    expect(wrapper.text()).toContain('3 visitas concluídas')

    await wrapper.findAll('button').find((b) => b.text() === 'Editar')!.trigger('click')
    expect(wrapper.text()).toContain('Salvar alterações')
    expect(wrapper.text()).not.toMatch(/completed visits|Save changes/)
  })
})

describe('shared DateRangeFilter — Portuguese in pt-BR', () => {
  it('labels the periods in Portuguese', async () => {
    const { default: Filter } = await import('~/components/shared/DateRangeFilter.vue')
    const wrapper = mount(Filter, {
      props: { modelValue: 'all' },
      global: { plugins: [i18nFor('pt-BR')] },
    })

    expect(wrapper.findAll('button').map((b) => b.text()))
      .toEqual(['Todos', 'Hoje', 'Esta semana', 'Este mês', 'Este ano'])
    expect(wrapper.find('[role="group"]').attributes('aria-label')).toBe('Filtrar agendamentos por período')
  })
})
