// Unit tests for components/ui/Modal.vue — what Escape closes.
//
// The dialog listens for Escape on the window. A control inside it that uses
// Escape itself — SearchSelect closing its open dropdown — marks the event
// handled with preventDefault(), and the dialog used to close anyway: the user
// meant to dismiss a list and lost everything typed into the form.
import { describe, it, expect } from 'vitest'
import { mount } from '@vue/test-utils'
import { nextTick } from 'vue'
import Modal from '~/components/ui/Modal.vue'

/** Mounts the dialog closed and opens it, which is when it starts listening. */
async function openModal() {
  const wrapper = mount(Modal, { props: { modelValue: false }, attachTo: document.body })
  await wrapper.setProps({ modelValue: true })
  await nextTick()
  return wrapper
}

function pressEscape(handledInside: boolean): void {
  const event = new KeyboardEvent('keydown', { key: 'Escape', cancelable: true, bubbles: true })
  // What SearchSelect does when the Escape closed its own dropdown.
  if (handledInside) event.preventDefault()
  window.dispatchEvent(event)
}

describe('Modal — Escape', () => {
  it('closes on Escape', async () => {
    const wrapper = await openModal()

    pressEscape(false)

    expect(wrapper.emitted('update:modelValue')?.at(-1)).toEqual([false])
    wrapper.unmount()
  })

  it('stays open when a control inside already used the Escape', async () => {
    const wrapper = await openModal()

    pressEscape(true)

    expect(wrapper.emitted('update:modelValue')).toBeUndefined()
    wrapper.unmount()
  })
})
