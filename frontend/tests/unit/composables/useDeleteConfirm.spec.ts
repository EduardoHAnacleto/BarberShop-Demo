// Unit tests for composables/useDeleteConfirm.ts.
//
// This composable was written during the 2026-08 review and then never wired
// up: five admin pages kept their own showDeleteDialog/target/confirm copies,
// so the double-DELETE its comment claims to fix stayed live in all five.
// These tests pin the behaviour now that the pages actually route through it.
import { describe, it, expect, vi } from 'vitest'
import { useDeleteConfirm } from '~/composables/useDeleteConfirm'

interface Row { id: number, name: string }

const row: Row = { id: 3, name: 'Beard Trim' }

describe('useDeleteConfirm', () => {
  it('starts closed with nothing targeted', () => {
    const d = useDeleteConfirm<Row>(() => Promise.resolve(true))

    expect(d.isOpen.value).toBe(false)
    expect(d.target.value).toBeNull()
  })

  it('prompt opens the dialog against a specific row', () => {
    const d = useDeleteConfirm<Row>(() => Promise.resolve(true))

    d.prompt(row)

    expect(d.isOpen.value).toBe(true)
    expect(d.target.value).toStrictEqual(row)
  })

  it('confirm removes the targeted row and closes', async () => {
    const remove = vi.fn().mockResolvedValue(true)
    const d = useDeleteConfirm<Row>(remove)
    d.prompt(row)

    const ok = await d.confirm()

    expect(ok).toBe(true)
    expect(remove).toHaveBeenCalledWith(row)
    expect(d.isOpen.value).toBe(false)
    expect(d.target.value).toBeNull()
  })

  it('confirm with nothing targeted does nothing', async () => {
    const remove = vi.fn().mockResolvedValue(true)
    const d = useDeleteConfirm<Row>(remove)

    expect(await d.confirm()).toBe(false)
    expect(remove).not.toHaveBeenCalled()
  })

  it('cancel drops the target without deleting', () => {
    const remove = vi.fn()
    const d = useDeleteConfirm<Row>(remove)
    d.prompt(row)

    d.cancel()

    expect(d.target.value).toBeNull()
    expect(remove).not.toHaveBeenCalled()
  })

  it('closing through v-model drops the pending row', () => {
    const d = useDeleteConfirm<Row>(() => Promise.resolve(true))
    d.prompt(row)

    // Escape, backdrop click or the dialog's own Cancel button.
    d.isOpen.value = false

    // Leaving the target set would let a later confirm delete a row the
    // operator believed they had dismissed.
    expect(d.target.value).toBeNull()
  })

  it('refuses to re-enter while a delete is still in flight', async () => {
    // The double-click that the five hand-rolled copies each allowed: the
    // confirm handler is async and the dialog button stayed enabled, so the
    // second click fired a second DELETE for the same row.
    let release!: (v: boolean) => void
    const remove = vi.fn(() => new Promise<boolean>((r) => { release = r }))

    const d = useDeleteConfirm<Row>(remove)
    d.prompt(row)

    const first = d.confirm()
    const second = d.confirm()

    expect(await second).toBe(false)
    expect(remove).toHaveBeenCalledTimes(1)

    release(true)
    expect(await first).toBe(true)
    expect(remove).toHaveBeenCalledTimes(1)
  })

  it('clears the in-flight flag when remove throws', async () => {
    const d = useDeleteConfirm<Row>(() => Promise.reject(new Error('boom')))
    d.prompt(row)

    await expect(d.confirm()).rejects.toThrow('boom')

    expect(d.deleting.value).toBe(false)
    expect(d.target.value).toBeNull()
  })
})
