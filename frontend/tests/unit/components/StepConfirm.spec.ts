// Unit tests for components/booking/StepConfirm.vue — focused on the
// "repeat weekly" toggle added by the recurring-appointments feature
// (Sprint070726 §5.8). Existing summary/form rendering is exercised by the
// booking flow's Playwright E2E coverage.
import { describe, it, expect } from 'vitest'
import { mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import type { Service, Worker } from '~/types'
import en from '~/i18n/locales/en.json'

const i18n = createI18n({ legacy: false, locale: 'en', messages: { en, 'pt-BR': en } })
const global = { plugins: [i18n] }

const SERVICE: Service = { id: 1, name: 'Haircut', description: '', duration: 30, price: 25 }
const WORKER: Worker = {
  id: 1,
  name: 'James Carter',
  email: 'james@barbershop.com',
  phoneNumber: '',
  address: '',
  position: 'Barber',
  wagePerHour: 25,
  dateOfBirth: '1990-01-01',
  servicesId: [],
  providedServices: [],
}

const BASE_PROPS = {
  service: SERVICE,
  worker: WORKER,
  selectedDate: '2026-08-01',
  selectedTime: '14:00',
  submitting: false,
  prefill: { name: 'Emily Johnson', email: 'emily@example.com', phone: '555-0100' },
}

describe('StepConfirm — repeat weekly', () => {
  it('omits repeatWeeks from the confirm payload when the toggle is off', async () => {
    const { default: StepConfirm } = await import('~/components/booking/StepConfirm.vue')
    const wrapper = mount(StepConfirm, { props: BASE_PROPS, global })

    await wrapper.find('form').trigger('submit.prevent')

    const emitted = wrapper.emitted('confirm')
    expect(emitted).toBeTruthy()
    expect(emitted![0]![0]).toMatchObject({ repeatWeeks: undefined })
  })

  it('includes the chosen week count when the toggle is on', async () => {
    const { default: StepConfirm } = await import('~/components/booking/StepConfirm.vue')
    const wrapper = mount(StepConfirm, { props: BASE_PROPS, global })

    await wrapper.find('#repeat-weekly').setValue(true)
    await wrapper.find('#repeat-weeks').setValue(6)
    await wrapper.find('form').trigger('submit.prevent')

    const emitted = wrapper.emitted('confirm')
    expect(emitted![0]![0]).toMatchObject({ repeatWeeks: 6 })
  })

  it('hides the week-count input until the toggle is checked', async () => {
    const { default: StepConfirm } = await import('~/components/booking/StepConfirm.vue')
    const wrapper = mount(StepConfirm, { props: BASE_PROPS, global })

    expect(wrapper.find('#repeat-weeks').exists()).toBe(false)

    await wrapper.find('#repeat-weekly').setValue(true)

    expect(wrapper.find('#repeat-weeks').exists()).toBe(true)
  })
})

// ── Contact details of a signed-in client ────────────────────────────────────
//
// A signed-in client with a customer record books for that record, by id, so
// the fields used to accept edits the page then ignored: a corrected email
// here still sent the confirmation to the old address. Locked, they show the
// record, cannot be edited, and point to My Account instead.

describe('StepConfirm — contact details locked to the account', () => {
  const LOCKED = { ...BASE_PROPS, contactLocked: true }
  const fields = ['#customer-name', '#customer-email', '#customer-phone']
  // The hint's link is a NuxtLink, which renders nothing outside a router.
  const withLink = { ...global, stubs: { NuxtLink: { template: '<a><slot /></a>' } } }

  it('shows the account record read-only, with a hint pointing to My Account', async () => {
    const { default: StepConfirm } = await import('~/components/booking/StepConfirm.vue')
    const wrapper = mount(StepConfirm, { props: LOCKED, global: withLink })

    for (const id of fields) {
      expect(wrapper.find(id).attributes('readonly')).toBeDefined()
      expect(wrapper.find(id).attributes('aria-describedby')).toBe('contact-locked-hint')
    }
    expect((wrapper.find('#customer-email').element as HTMLInputElement).value).toBe('emily@example.com')
    expect(wrapper.find('#contact-locked-hint').text()).toContain('These are the details on your account.')
    expect(wrapper.find('#contact-locked-hint').text()).toContain('Change them in My Account')
  })

  it('submits the account record, not something typed over it', async () => {
    const { default: StepConfirm } = await import('~/components/booking/StepConfirm.vue')
    const wrapper = mount(StepConfirm, { props: LOCKED, global })

    // readonly stops the keyboard, not a script or an attribute removed in
    // devtools: the value submitted must still be the record's.
    await wrapper.find('#customer-email').setValue('typo-fixed@example.com')
    await wrapper.find('form').trigger('submit.prevent')

    expect(wrapper.emitted('confirm')![0]![0]).toMatchObject({
      name: 'Emily Johnson', email: 'emily@example.com', phone: '555-0100',
    })
  })

  it('shows a profile that arrives after the step has mounted', async () => {
    const { default: StepConfirm } = await import('~/components/booking/StepConfirm.vue')
    const wrapper = mount(StepConfirm, {
      props: { ...LOCKED, prefill: { name: '', email: '', phone: '' } },
      global,
    })

    await wrapper.setProps({ prefill: BASE_PROPS.prefill })

    expect((wrapper.find('#customer-name').element as HTMLInputElement).value).toBe('Emily Johnson')
  })

  it('leaves the fields editable, with no hint, for a visitor without an account', async () => {
    const { default: StepConfirm } = await import('~/components/booking/StepConfirm.vue')
    const wrapper = mount(StepConfirm, { props: { ...BASE_PROPS, contactLocked: false }, global })

    for (const id of fields) expect(wrapper.find(id).attributes('readonly')).toBeUndefined()
    expect(wrapper.find('#contact-locked-hint').exists()).toBe(false)

    await wrapper.find('#customer-email').setValue('new@example.com')
    await wrapper.find('form').trigger('submit.prevent')
    expect(wrapper.emitted('confirm')![0]![0]).toMatchObject({ email: 'new@example.com' })
  })

  it('words the hint in Portuguese in pt-BR', async () => {
    const { default: ptBR } = await import('~/i18n/locales/pt-BR.json')
    const pt = createI18n({ legacy: false, locale: 'pt-BR', messages: { en, 'pt-BR': ptBR } })
    const { default: StepConfirm } = await import('~/components/booking/StepConfirm.vue')
    const wrapper = mount(StepConfirm, { props: LOCKED, global: { ...withLink, plugins: [pt] } })

    expect(wrapper.find('#contact-locked-hint').text()).toContain('Estes são os dados da sua conta.')
    expect(wrapper.find('#contact-locked-hint').text()).toContain('Altere-os em Minha Conta')
  })
})
