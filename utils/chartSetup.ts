// Registers the Chart.js scales, elements and plugins the dashboard charts
// draw with. Without it, vue-chartjs fails the first time a chart renders —
// with "\"category\" is not a registered scale" — and only then, in the
// browser: nothing at build or type-check time notices a missing piece.
// (The bar and doughnut *controllers* are not listed: vue-chartjs's typed
// <Bar> and <Doughnut> register their own.)
//
// Imported for its side effect by each chart component, never by a plugin.
// This used to be plugins/chartjs.client.ts, and a plugin runs on every page:
// its import put Chart.js in the entry chunk every visitor downloads, landing
// page included — even though pages/admin/index.vue loads the charts as async
// components precisely to keep Chart.js out of it. From here, Chart.js
// arrives in the charts' own chunk, on the one page that draws them.
// Registering twice, from both charts, is harmless: register() is idempotent.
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
