import { ref } from 'vue';
import { createRouter, createWebHistory } from 'vue-router';
import { session } from './session';
import SearchPage from './pages/SearchPage.vue';

declare module 'vue-router' {
    interface RouteMeta { title: string; open?: boolean }
}

export const router = createRouter({
    history: createWebHistory(),
    routes: [
        { path: '/', component: SearchPage, meta: { title: 'Suche' } },
        { path: '/einstellungen', component: () => import('./pages/SettingsPage.vue'), meta: { title: 'Einstellungen' } },
        { path: '/ueber', component: () => import('./pages/AboutPage.vue'), meta: { title: 'Über die App' } },
        { path: '/changelog', component: () => import('./pages/ChangelogPage.vue'), meta: { title: 'Changelog' } },
        { path: '/anmelden', component: () => import('./pages/LoginPage.vue'), meta: { title: 'Anmelden', open: true } },
        { path: '/:rest(.*)', redirect: '/' }
    ]
});

router.beforeEach(to => {
    if (!to.meta.open && !session.loggedIn) return { path: '/anmelden', query: to.path === '/' ? {} : { nach: to.path } };
    if (to.path === '/anmelden' && session.loggedIn) return '/';
    return true;
});
/** Shown on every page until the next one is opened. Never a dialog: it would hide the map */
export const notice = ref('');
router.afterEach((_, __, failure) => { if (!failure) notice.value = ''; });

// A page is loaded when it is needed. After an update of the program its file has another name
let retried = '';
router.onError(async (_, to) => {
    if (retried !== to.fullPath) {
        retried = to.fullPath;
        await new Promise(done => setTimeout(done, 700));
        void router.push(to.fullPath).then(() => { retried = ''; }).catch(() => { /* comes here again */ });
        return;
    }
    retried = '';
    const isThere = await fetch('/api/session', { cache: 'no-store', signal: AbortSignal.timeout(4000) }).then(answer => answer.ok).catch(() => false);
    if (isThere) {
        window.location.assign(to.fullPath);
    } else {
        notice.value = `„${to.meta.title}“ kann gerade nicht geladen werden, der Server ist nicht erreichbar.`;
    }
});
