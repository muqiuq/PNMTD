import { createApp } from 'vue'
import '@fontsource-variable/inter'
import '@/roadboard/road.css'
import './road-app.css'
import RoadApp from './RoadApp.vue'
import { listenForInstall } from './install'
import { registerWorker } from './updates'

// The roadboard app (docs/roadboard-plan.md §4.3): no router, no Pinia, no VueQuery, no PrimeVue; mobile first.
listenForInstall()
createApp(RoadApp).mount('#road')
void registerWorker()
