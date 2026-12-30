<script setup lang="ts">
import { onBeforeUnmount, onMounted, reactive, ref } from 'vue';
import { useRouter } from 'vue-router';
import { get, post, put, type Settings } from '../api';
import SiteFooter from '../components/SiteFooter.vue';
import UpdateCard from '../components/UpdateCard.vue';
import { session } from '../session';
import { message } from '../text';

const router = useRouter();
const settings = ref<Settings | null>(null);
const problem = ref('');
const area = reactive({ maxDistance: 10 as number | '', stopDistance: 1500 as number | '' });
const loadsTimetable = ref(false);
const unit = reactive({ unitName: '' });
const uavBos = reactive({ url: '', key: '' });
const password = reactive({ old: '', next: '' });
type Status = { text: string; ok: boolean } | null;
const status = reactive<Record<'area' | 'timetable' | 'unit' | 'uavBos' | 'password', Status>>({ area: null, timetable: null, unit: null, uavBos: null, password: null });

let isLoading = false;
async function load() {
    if (isLoading) return;
    isLoading = true;
    try {
        const now = await get<Settings>('/settings');
        settings.value = now;
        problem.value = '';
        Object.assign(area, { maxDistance: now.maxDistance / 1000, stopDistance: now.stopDistance });
        loadsTimetable.value = now.loadsTimetable;
        Object.assign(unit, { unitName: now.unitName });
        uavBos.url = now.uavBosUrl;
    } catch (error) {
        problem.value = message(error);
    } finally {
        isLoading = false;
    }
}
onMounted(load);
/** Only the state of the timetable, nothing that somebody is just typing */
const timer = window.setInterval(async () => {
    if (!settings.value) await load();
    else settings.value.timetable = await get<Settings>('/settings').then(now => now.timetable).catch(() => settings.value!.timetable);
}, 3000);
onBeforeUnmount(() => clearInterval(timer));

async function save(part: keyof typeof status, run: () => Promise<Status>) {
    status[part] = { text: 'Wird gespeichert…', ok: true };
    try {
        status[part] = await run();
    } catch (error) {
        status[part] = { text: message(error), ok: false };
    }
}
const saveArea = () => save('area', async () => { await put('/settings', { maxDistance: Math.round(Number(area.maxDistance) * 1000), stopDistance: area.stopDistance }); return { text: 'Gespeichert.', ok: true }; });
const saveTimetable = () => save('timetable', async () => { await put('/settings', { loadsTimetable: loadsTimetable.value }); return { text: 'Gespeichert.', ok: true }; });
const loadTimetable = () => save('timetable', async () => { await post('/timetable'); return null; });
const saveUnit = () => save('unit', async () => { await put('/settings', { ...unit }); return { text: 'Gespeichert.', ok: true }; });
const saveUavBos = () => save('uavBos', async () => {
    await put('/connection', { uavBosUrl: uavBos.url, uavBosKey: uavBos.key });
    uavBos.key = '';
    if (settings.value) settings.value.hasUavBosKey = true;
    return post<{ text: string; ok: boolean }>('/connection/test');
});
const savePassword = () => save('password', async () => {
    await put('/password', { old: password.old, password: password.next });
    Object.assign(password, { old: '', next: '' });
    return { text: 'Das neue Passwort gilt ab jetzt auf allen Geräten.', ok: true };
});
async function logout() {
    await post('/logout').catch(() => {});
    session.loggedIn = false;
    await router.push('/anmelden');
}
</script>

<template>
    <main class="page settings">
        <h1>Einstellungen</h1>
        <UpdateCard />
        <p v-if="problem" class="note note-stop" role="alert">{{ problem }}</p>
        <template v-if="settings">
            <form class="card pad stack" @submit.prevent="saveArea">
                <h2>Entfernungen</h2>
                <p class="sub">Weiter als die Höchstentfernung reicht kein Suchgebiet, auch wenn die Statistik mehr nahelegt. Dann steht ein Hinweis dabei.</p>
                <div class="cols">
                    <div class="field"><label for="maxDistance">Höchste Entfernung von der letzten Stelle, km</label><input id="maxDistance" v-model.number="area.maxDistance" type="number" min="0.5" max="30" step="0.1" required></div>
                    <div class="field"><label for="stopDistance">Haltestellen suchen bis, m</label><input id="stopDistance" v-model.number="area.stopDistance" type="number" min="200" max="5000" step="100" required></div>
                </div>
                <div><button type="submit" class="btn btn-primary">Speichern</button></div>
                <p v-if="status.area" :class="status.area.ok ? 'hint' : 'note note-stop'" role="status">{{ status.area.text }}</p>
            </form>
            <section class="card pad stack">
                <h2>Fahrplan für Bus und Bahn</h2>
                <p class="sub">Alle Linien in Deutschland. Der Fahrplan gilt etwa 30 Tage und funktioniert danach ohne Internet. Das Laden braucht rund 285 MB, am besten im WLAN, und 1 GB freien Speicher.</p>
                <p :class="settings.timetable.state === 'ready' ? '' : 'note'" role="status">{{ settings.timetable.text }}<template v-if="settings.timetable.progress !== null"> Wird geladen: {{ settings.timetable.progress }} %</template></p>
                <p v-if="settings.timetable.problem" class="note note-stop" role="alert">{{ settings.timetable.problem }}</p>
                <div><button type="button" class="btn btn-primary" :disabled="settings.timetable.state === 'loading'" @click="loadTimetable">Fahrplan jetzt laden</button></div>
                <label class="check"><input v-model="loadsTimetable" type="checkbox" @change="saveTimetable"> Jede Woche von selbst laden, auch über das Mobilfunknetz</label>
                <p v-if="status.timetable" :class="status.timetable.ok ? 'hint' : 'note note-stop'" role="status">{{ status.timetable.text }}</p>
            </section>
            <form class="card pad stack" @submit.prevent="saveUnit">
                <h2>Einheit</h2>
                <p class="sub">Der Name steht im Text für die Leitstelle.</p>
                <div class="cols">
                    <div class="field"><label for="unitName">Name eurer Einheit</label><input id="unitName" v-model="unit.unitName" type="text" maxlength="80"></div>
                </div>
                <div><button type="submit" class="btn btn-primary">Speichern</button></div>
                <p v-if="status.unit" :class="status.unit.ok ? 'hint' : 'note note-stop'" role="status">{{ status.unit.text }}</p>
            </form>
            <form v-if="!session.demo" class="card pad stack" @submit.prevent="saveUavBos">
                <h2>UAV-BOS</h2>
                <p class="sub">Von hier kommen die Positionen der Drohnen auf der Karte. Der Key braucht devices:read und telemetry:read. Um das Suchgebiet in eine Mission zu zeichnen, zusätzlich missions:read und map_elements:write.</p>
                <div class="field"><label for="uavbos-url">Adresse der API</label><input id="uavbos-url" v-model="uavBos.url" type="text" placeholder="https://customer-api.uav-bos.de" autocomplete="off"></div>
                <div class="field"><label for="uavbos-key">API-Key</label><input id="uavbos-key" v-model="uavBos.key" type="password" autocomplete="off" :placeholder="settings.hasUavBosKey ? 'eingetragen' : ''"></div>
                <div><button type="submit" class="btn btn-primary">Speichern und prüfen</button></div>
                <p v-if="status.uavBos" :class="status.uavBos.ok ? 'hint' : 'note note-stop'" role="status">{{ status.uavBos.text }}</p>
            </form>
            <form v-if="!session.demo" class="card pad stack" @submit.prevent="savePassword">
                <h2>Passwort</h2>
                <div class="cols">
                    <div class="field"><label for="old">Bisheriges Passwort</label><input id="old" v-model="password.old" type="password" autocomplete="current-password" required></div>
                    <div class="field"><label for="next">Neues Passwort</label><input id="next" v-model="password.next" type="password" autocomplete="new-password" minlength="8" required></div>
                </div>
                <div class="actions"><button type="submit" class="btn">Ändern</button><button type="button" class="btn" @click="logout">Abmelden</button></div>
                <p v-if="status.password" :class="status.password.ok ? 'hint' : 'note note-stop'" role="status">{{ status.password.text }}</p>
            </form>
        </template>
        <p class="hint">Land-Suche {{ session.version }}. Karte, Gewässer und Wald: © OpenStreetMap-Mitwirkende, ODbL. Fahrplan: DELFI e.V. über gtfs.de, CC BY 4.0. Entfernungen: The U.K. Missing Person Behaviour Study, Centre for Search Research, 2011.</p>
    </main>
    <SiteFooter />
</template>
