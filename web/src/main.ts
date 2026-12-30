import { createApp } from 'vue';
import { setLogoutHandler } from './api';
import App from './App.vue';
import { router } from './router';
import { loadSession, session } from './session';
import './styles/ui.css';
import 'leaflet/dist/leaflet.css';
import './styles/app.css';

setLogoutHandler(() => {
    session.loggedIn = false;
    if (!router.currentRoute.value.meta.open) void router.push('/anmelden');
});

async function start() {
    // The server may still be starting, for example together with the vehicle
    while (true) {
        try {
            await loadSession();
            break;
        } catch {
            document.getElementById('app')!.textContent = 'Der Server antwortet noch nicht…';
            await new Promise(done => setTimeout(done, 2000));
        }
    }
    const app = createApp(App);
    // A mistake in the program must never leave an old number on the screen
    app.config.errorHandler = error => {
        console.error(error);
        window.dispatchEvent(new CustomEvent('display-failed'));
    };
    app.use(router).mount('#app');
}
void start();
