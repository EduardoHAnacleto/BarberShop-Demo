// Pinia store for customers.
// Pure CRUD — every action comes from the shared useResourceCrud factory.
import type { Customer } from '~/types'

export const useCustomersStore = defineStore('customers', () => {
  const { api } = useApi()
  const { onCustomersChanged } = useSignalR()

  return useResourceCrud<Customer>({
    label: 'Customer',
    api: api.customers,
    onChanged: onCustomersChanged,
  })
})
