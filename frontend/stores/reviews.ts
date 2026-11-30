// Pinia store for admin review moderation.
// Read + delete only: reviews are written by customers from the client portal,
// never created or edited here.
import type { Review, ReviewRequest } from '~/types'

export const useReviewsStore = defineStore('reviews', () => {
  const { api } = useApi()
  const { onReviewsChanged } = useSignalR()

  // TBody is the review *request* shape, not Partial<Review>: reviews are
  // created from the customer portal with a narrower payload.
  const base = useResourceCrud<Review, ReviewRequest>({
    label: 'Review',
    api: api.reviews,
    onChanged: onReviewsChanged,
  })

  // Drops the row locally as well as on the server, so the table updates even
  // if the realtime push is delayed or the hub is down.
  async function remove(id: number): Promise<boolean> {
    const ok = await base.remove(id)
    if (ok) base.items.value = base.items.value.filter((r) => r.id !== id)
    return ok
  }

  return { ...base, remove }
})
