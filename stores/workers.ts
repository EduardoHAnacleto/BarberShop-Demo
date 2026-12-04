// Pinia store for workers.
// Pure CRUD — every action comes from the shared useResourceCrud factory.
// See sprint plan S2.1 for the full spec.
import type { Worker } from '~/types'

export const useWorkersStore = defineStore('workers', () => {
  const { api } = useApi()
  const { onWorkersChanged } = useSignalR()

  return useResourceCrud<Worker>({
    label: 'Worker',
    api: api.workers,
    onChanged: onWorkersChanged,
  })
})
