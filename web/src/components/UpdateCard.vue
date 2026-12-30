<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import { get, post } from '../api';
import { session } from '../session';
import { message } from '../text';

/** New versions of the program. The same in all four programs */
interface Update { state: 'unmanaged' | 'ready' | 'running' | 'done' | 'failed'; message: string; version: string; available: string | null; notes: string | null; url: string | null; channel: string | null; checkedAt: number | null }
const update = ref<Update | null>(null);
const problem = ref('');
const asking = ref(false);
/** The program restarts in between: then no answer comes, and that is all right */
const waits = ref(false);
const isRunning = computed(() => waits.value || update.value?.state === 'running');
let timer = 0;
let isGone = false;
let since = 0;

async function load() {
    try {
        const now = await get<Update | null>('/update');
        // The pages of the old version do not fit the new program
        if (now && now.version !== session.version) { window.location.reload(); return; }
        if (waits.value && now && now.state !== 'running' && Date.now() - since > 5000) waits.value = false;
        update.value = now;
        if (!waits.value) session.hasUpdate = Boolean(now?.available);
    } catch (error) {
        if (!waits.value) problem.value = message(error);
        else if (Date.now() - since > 600000) [waits.value, problem.value] = [false, 'Das Programm antwortet nicht mehr. Seht auf dem Rechner selbst nach.'];
    }
}
async function tick() {
    await load();
    if (!isGone) timer = window.setTimeout(tick, isRunning.value ? 3000 : 30000);
}
onMounted(tick);
onBeforeUnmount(() => { isGone = true; clearTimeout(timer); });

async function ask(action: 'aktualisieren' | 'suchen') {
    problem.value = '';
    asking.value = false;
    try {
        await post('/update', { action });
        [waits.value, since] = [true, Date.now()];
        clearTimeout(timer);
        timer = window.setTimeout(tick, 1500);
    } catch (error) {
        problem.value = message(error);
    }
}
const checked = computed(() => (update.value?.checkedAt ? new Date(update.value.checkedAt * 1000).toLocaleString('de-DE', { timeZone: 'Europe/Berlin', day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' }) : ''));
</script>

<template>
    <section v-if="update" class="card pad stack update-card">
        <h2>Version {{ update.version }}</h2>
        <p v-if="update.state === 'unmanaged'" class="sub">Updates sucht das Installationsprogramm „drohnen-programme“. Damit ist dieses Programm nicht installiert, neue Versionen spielt ihr von Hand ein.</p>
        <template v-else>
            <p v-if="isRunning" class="note" role="status">{{ update.message || 'Bitte warten…' }} Das Programm startet dabei neu. Unter Windows kann es zwei Minuten dauern, bis es losgeht.</p>
            <template v-else>
                <p v-if="update.message" :class="update.state === 'failed' ? 'note note-stop' : 'hint'" role="status">{{ update.message }}</p>
                <template v-if="update.available">
                    <p><strong>Version {{ update.available }} ist da.</strong> <a v-if="update.url" :href="update.url" target="_blank" rel="noopener noreferrer">Auf GitHub ansehen</a></p>
                    <details v-if="update.notes"><summary>Was ist neu?</summary><p class="update-notes">{{ update.notes }}</p></details>
                    <div v-if="!asking"><button type="button" class="btn btn-primary" @click="asking = true">Jetzt aktualisieren</button></div>
                    <template v-else>
                        <p>Das Programm ist für etwa eine Minute weg, für alle Geräte. Nicht während eines Einsatzes. Die Daten werden vorher gesichert.</p>
                        <div class="actions"><button type="button" class="btn btn-primary" @click="ask('aktualisieren')">Ja, aktualisieren</button><button type="button" class="btn" @click="asking = false">Abbrechen</button></div>
                    </template>
                </template>
                <p v-else-if="update.state !== 'failed'" class="hint">Das ist die neueste Version{{ update.channel === 'beta' ? ' (mit Betas)' : '' }}.</p>
                <div class="actions"><button type="button" class="btn btn-small" @click="ask('suchen')">Nach Updates suchen</button><span v-if="checked" class="hint">Zuletzt {{ checked }} Uhr</span></div>
            </template>
        </template>
        <p v-if="problem" class="note note-stop" role="alert">{{ problem }}</p>
    </section>
</template>
