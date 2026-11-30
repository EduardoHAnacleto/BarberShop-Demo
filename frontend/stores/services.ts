// Pinia store for services.
// Pure CRUD — every action comes from the shared useResourceCrud factory.
import type { Service } from '~/types'

export const useServicesStore = defineStore('services', () => {
  const { api } = useApi()
  const { onServicesChanged } = useSignalR()

  return useResourceCrud<Service>({
    label: 'Service',
    api: api.services,
    onChanged: onServicesChanged,
  })
})
