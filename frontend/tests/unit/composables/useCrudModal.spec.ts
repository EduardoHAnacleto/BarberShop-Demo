// Unit tests for composables/useCrudModal.ts.
//
// Four admin pages (services, users, workers, customers) now route their
// create/edit modal through this, so a defect here is a defect in all four.
//
// The re-entrancy case is the reason the composable exists rather than the
// four hand-rolled copies it replaced: every copy left the Save button live
// while its own async handler was in flight, so a double-click sent two POSTs
// and created the row twice. No page test covered it, because each page
// awaited the handler sequentially — exactly the ordering the bug needs you
// to break.
import { describe, it, expect, vi } from 'vitest'

import { useCrudModal } from '~/composables/useCrudModal'

interface Row { id: number, name: string, note: string }
interface Form { name: string, note: string }

const row: Row = { id: 7, name: 'Fade', note: 'clippers' }

function setup(
  persist: (editing: Row | null, form: Form) => Promise<boolean> = () => Promise.resolve(true),
  onSaved?: () => Promise<void> | void,
) {
  const modal = useCrudModal<Row, Form>({
    blank: () => ({ name: '', note: '' }),
    toForm: (r) => ({ name: r.name, note: r.note }),
    persist,
    onSaved,
  })
  return modal
}

describe('useCrudModal', () => {
  it('starts closed, creating, and with a blank form', () => {
    const m = setup()

    expect(m.isOpen.value).toBe(false)
    expect(m.editing.value).toBeNull()
    expect(m.form).toEqual({ name: '', note: '' })
  })

  it('openEdit loads the row and marks the modal as editing', () => {
    const m = setup()

    m.openEdit(row)

    expect(m.isOpen.value).toBe(true)
    expect(m.editing.value).toStrictEqual(row)
    expect(m.form).toEqual({ name: 'Fade', note: 'clippers' })
  })

  it('openCreate after an edit clears both the row and the leftover values', () => {
    const m = setup()

    m.openEdit(row)
    m.openCreate()

    expect(m.editing.value).toBeNull()
    // Without resetting, the create form would arrive pre-filled with the last
    // edited row and silently create a duplicate of it.
    expect(m.form).toEqual({ name: '', note: '' })
  })

  it('clears the editing row when the modal is closed from the outside', () => {
    const m = setup()
    m.openEdit(row)

    // What v-model does when the dialog closes itself — Cancel, Escape, or a
    // backdrop click. None of these call close().
    m.isOpen.value = false

    // Synchronously, deliberately. An earlier draft cleared this from a
    // watch, which Vue defers to the next flush — and an open-then-close
    // inside a single tick collapses to "unchanged", so it never fired.
    expect(m.editing.value).toBeNull()
  })

  it('submit sends the edited row to persist and then closes', async () => {
    const persist = vi.fn().mockResolvedValue(true)
    const m = setup(persist)
    m.openEdit(row)

    const ok = await m.submit()

    expect(ok).toBe(true)
    expect(persist).toHaveBeenCalledWith(row, m.form)
    expect(m.isOpen.value).toBe(false)
  })

  it('submit passes null to persist when creating', async () => {
    const persist = vi.fn().mockResolvedValue(true)
    const m = setup(persist)
    m.openCreate()

    await m.submit()

    expect(persist).toHaveBeenCalledWith(null, m.form)
  })

  it('keeps the modal open and the input intact when persist fails', async () => {
    const m = setup(() => Promise.resolve(false))
    m.openEdit(row)

    const ok = await m.submit()

    expect(ok).toBe(false)
    // Closing here would throw away everything the operator typed, on top of
    // the error the store has already surfaced.
    expect(m.isOpen.value).toBe(true)
    expect(m.editing.value).toStrictEqual(row)
  })

  it('runs onSaved only after a successful persist', async () => {
    const onSaved = vi.fn()
    const failing = setup(() => Promise.resolve(false), onSaved)
    failing.openCreate()
    await failing.submit()
    expect(onSaved).not.toHaveBeenCalled()

    const passing = setup(() => Promise.resolve(true), onSaved)
    passing.openCreate()
    await passing.submit()
    expect(onSaved).toHaveBeenCalledTimes(1)
  })

  it('refuses to re-enter while a save is still in flight', async () => {
    // The double-click. Both calls are started before either resolves, which
    // is precisely what the four hand-rolled copies allowed.
    let release!: (v: boolean) => void
    const persist = vi.fn(() => new Promise<boolean>((r) => { release = r }))

    const m = setup(persist)
    m.openCreate()

    const first = m.submit()
    const second = m.submit()

    expect(await second).toBe(false)
    expect(persist).toHaveBeenCalledTimes(1)

    release(true)
    expect(await first).toBe(true)
    expect(persist).toHaveBeenCalledTimes(1)
  })

  it('clears saving even when persist throws, so the modal is not wedged', async () => {
    const m = setup(() => Promise.reject(new Error('network')))
    m.openCreate()

    await expect(m.submit()).rejects.toThrow('network')

    // Without the finally, saving stays true and the Save button is dead for
    // the rest of the session.
    expect(m.saving.value).toBe(false)
  })
})
