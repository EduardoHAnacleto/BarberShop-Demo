// Registers the Chart.js controllers + scales + plugins we use in the
// dashboard. Loaded once on the client (the .client suffix tells Nuxt to
// skip this on the server). Without this, vue-chartjs throws "controller
// for type 'bar' is not registered" the first time a chart renders.
import {
  Chart as ChartJS,
  CategoryScale,
  LinearScale,
  BarElement,
  ArcElement,
  PointElement,
  LineElement,
  Filler,
  Title,
  Tooltip,
  Legend,
} from 'chart.js'

export default defineNuxtPlugin(() => {
  // PointElement/LineElement/Filler are registered even though no line chart
  // exists yet: a missing primitive only fails at render time, in the browser,
  // with "controller for type 'line' is not registered" — never at build time.
  ChartJS.register(
    CategoryScale,
    LinearScale,
    BarElement,
    ArcElement,
    PointElement,
    LineElement,
    Filler,
    Title,
    Tooltip,
    Legend,
  )
})
