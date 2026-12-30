<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, shallowRef, useTemplateRef } from 'vue';
import { get, post, remove, type Drawing, type Drone, type Options, type Point, type Rides, type Search, type Sent } from '../api';
import DrawCard from '../components/DrawCard.vue';
import RidesCard from '../components/RidesCard.vue';
import SearchForm from '../components/SearchForm.vue';
import SearchMap from '../components/SearchMap.vue';
import { clock, message, moment } from '../text';

const options = ref<Options | null>(null);
const search = shallowRef<Search | null>(null);
/** The search as it was when the form was opened. Whoever changed it in the meantime wins */
const opened = shallowRef<Search | null>(null);
const drones = shallowRef<Drone[]>([]);
const problem = ref('');
const news = ref('');
const loaded = ref(false);
const editing = ref(false);
const choosing = ref<'' | 'seen'>('');
const place = ref<Point | null>(null);
/** Buses and trains, and the line that the map shows alone */
const rides = shallowRef<Rides | null>(null);
const chosen = ref('');
/** Of the ride, 0: none was tapped */
const chosenRide = ref(0);
const ridesFailed = ref(false);
/** So many lines at once can still be told apart on the map */
const MOST = 12;
let ridesAt = 0;
let ridesFor = '';
let ridesBusy = false;
/** Answers can overtake each other: one that was asked for before the last change, or before one that has already come, is dropped */
let asked = 0;
let answered = 0;
let saving = false;
let touched = false;
/** The next answer shows the own change */
let isMine = false;
/** Sent, but its answer was lost: the server can have it all the same */
let sent: Sent | null = null;
/** Something else was entered after it */
let isChanged = false;
/** Saved, but the new area has not come yet */
const awaited = ref<{ id: number; version: number } | null>(null);
let isGone = false; // another page is open
let dronesBusy = false;
const radius = ref(50);
const accuracy = ref(0);
const tapHint = ref('');
const ending = ref(false);
const canReopen = ref(false);
const copied = ref(false);
/** Clock of the server minus the one of this device, seconds */
const offset = ref(0);
const lastAnswer = ref(Date.now());
const time = ref(Date.now());
const side = useTemplateRef<HTMLElement>('side');
const mapBox = useTemplateRef<HTMLElement>('mapBox');
const map = useTemplateRef<{ go: (place: Point) => void }>('map');
let timer = 0;

const isForm = computed(() => editing.value || (loaded.value && !search.value));
const hasArea = computed(() => search.value?.kind === 'land');
/** Without an answer of the server the area gets old and nobody would notice */
const silence = computed(() => (time.value - lastAnswer.value) / 1000);
const isOver = computed(() => silence.value > 20 && search.value !== null);
/** A new list comes every 20 s */
const isBehind = computed(() => awaited.value !== null && search.value?.id === awaited.value.id && search.value.version < awaited.value.version);
const areRidesOld = computed(() => rides.value !== null && time.value / 1000 + offset.value - rides.value.now > 75);
const isWrongClock = computed(() => Math.abs(offset.value) > 120);
const what = computed(() => options.value?.people.find(item => item.id === search.value?.input.what)?.name ?? '');
const seenText = computed(() => {
    const input = search.value?.input;
    if (!input) return '';
    return input.latest - input.earliest < 60 ? moment(input.latest) : `zwischen ${moment(input.earliest)} und ${moment(input.latest)}`;
});
const handover = computed(() => (search.value?.handover ? `${isBehind.value || isOver.value ? 'ACHTUNG, VERALTET: Ein neuer Stand ist noch nicht geladen.\n\n' : ''}${search.value.handover}${hasArea.value ? `\n\n${rides.value ? `${areRidesOld.value ? 'Achtung, diese Liste ist veraltet. ' : ''}${rides.value.text}` : 'Bus und Bahn: noch nicht geprüft.'}` : ''}` : ''));
const drawing = ref<Drawing | null>(null);

const isSame = (a: Sent, b: Sent) => Math.abs(a.latest - b.latest) < 2 && Math.abs(a.earliest - b.earliest) < 2 && a.radius === b.radius && a.what === b.what && a.travel === b.travel && a.surroundings === b.surroundings && Math.abs(a.place[0] - b.place[0]) + Math.abs(a.place[1] - b.place[1]) < 1e-5;
function take(now: Search | null) {
    if (now && awaited.value && (now.id !== awaited.value.id || now.version >= awaited.value.version)) awaited.value = null;
    if (now && sent && isSame(now.input, sent) && (!opened.value || now.id === opened.value.id && now.version > opened.value.version)) {
        // It has arrived although nobody heard of it. What was entered since then is still open
        [isMine, sent] = [true, null];
        if (editing.value && isChanged) [opened.value, news.value] = [now, 'Die vorige Änderung ist gespeichert. Die letzte noch nicht: Tippe noch einmal auf „Neu rechnen“.'];
        else if (editing.value) [editing.value, opened.value] = [false, null];
        else if (isChanged) setTimeout(() => { news.value = 'Gespeichert ist, was du zuerst abgeschickt hast. Prüfe die Angaben.'; });
    }
    const before = search.value;
    search.value = now;
    loaded.value = true;
    if (now) offset.value = now.now - Date.now() / 1000;
    if (!now) awaited.value = null;
    if (before && !now) {
        sent = null;
        // Ended here or on another device: nothing of it may slip into the next search
        [place.value, editing.value, ending.value, opened.value, rides.value, chosen.value, ridesFor] = [null, false, false, null, null, '', ''];
        chosenRide.value = 0;
        [news.value, canReopen.value] = ['Die Suche wurde beendet.', true];
        choosing.value = 'seen';
        return;
    }
    if (now) canReopen.value = false;
    if (now && !before && !editing.value) news.value = isMine ? '' : touched || place.value ? 'Auf einem anderen Gerät wurde gerade diese Suche begonnen. Deine Eingaben wurden nicht übernommen.' : '';
    if (now) touched = false;
    if (!now && !editing.value && !place.value && choosing.value === '') choosing.value = 'seen';
    if (now && editing.value && opened.value && !isMine && (now.id !== opened.value.id || now.version !== opened.value.version)) {
        editing.value = false;
        news.value = 'Jemand hat die Angaben inzwischen auf einem anderen Gerät geändert. Prüfe sie und trage deine Änderung noch einmal ein.';
    }
    if (now && !editing.value) {
        choosing.value = '';
        place.value = now.input.place;
        radius.value = now.input.radius;
    }
}
async function load() {
    const number = ++asked;
    try {
        const now = await get<Search | null>('/search');
        if (saving || number < answered) return;
        answered = number;
        lastAnswer.value = Date.now();
        problem.value = '';
        take(now);
        isMine = false;
        // An old area can still stand in UAV-BOS when the search is over
        if (now) drawing.value = now.drawing;
        else void get<Drawing | null>('/drawing').then(answer => { if (!search.value) drawing.value = answer; }).catch(() => { /* the next question comes soon */ });
        if (now) {
            const key = `${now.id} ${now.version}`;
            // Of another place they would be wrong
            if (key !== ridesFor) [rides.value, chosen.value, chosenRide.value, ridesFor, ridesAt, ridesBusy, ridesFailed.value] = [null, '', 0, key, 0, false, false];
            // The list is long in a town: only now and then. The area does not wait for it
            if (!ridesBusy && Date.now() - ridesAt > (rides.value?.result ? 20000 : 3000)) void loadRides(key);
            // Only an extra
            if (!dronesBusy) void loadDrones();
        }
    } catch (error) {
        if (number >= answered) problem.value = message(error);
    }
}
async function loadDrones() {
    dronesBusy = true;
    drones.value = await get<{ list: Drone[] }>('/drones').then(answer => answer.list).catch(() => []);
    dronesBusy = false;
}
async function loadRides(key: string) {
    ridesBusy = true;
    try {
        const now = await get<Rides | null>('/rides');
        if (key !== ridesFor) return;
        [rides.value, ridesFailed.value] = [now, false];
        const lines = [...(now?.result?.lines ?? []), ...(now?.result?.changes ?? [])];
        if (!lines.some(line => line.id === chosen.value)) [chosen.value, chosenRide.value] = ['', 0];
    } catch {
        if (key === ridesFor) ridesFailed.value = true;
    } finally {
        if (key === ridesFor) [ridesBusy, ridesAt] = [false, Date.now()];
    }
}
async function renewRides() {
    ridesAt = 0;
    await load();
}
function noteSent(input: Sent) {
    [sent, isChanged] = [input, false];
}
function noteTouched() {
    [touched, isChanged] = [true, true];
}
/** Whatever was asked for before does not count any more */
function setSaving(isSaving: boolean) {
    saving = isSaving;
    if (isSaving) isMine = false;
    answered = asked + 1;
    asked++;
}
function chooseLine(id: string, ride: number) {
    [chosen.value, chosenRide.value] = [id, ride];
    if (id && isNarrow()) void show('map');
}
async function tick() {
    time.value = Date.now();
    await load();
    if (isGone) return;
    timer = window.setTimeout(tick, 4000);
}
// Runs on while an answer is missing
const seconds = window.setInterval(() => { time.value = Date.now(); }, 1000);
onMounted(async () => {
    while (!options.value && !isGone) {
        try {
            const answer = await get<Options>('/options');
            offset.value = answer.now - Date.now() / 1000;
            options.value = answer;
            if (answer.canReopen) [news.value, canReopen.value] = ['Die letzte Suche ist beendet.', true];
        } catch (error) {
            problem.value = message(error);
            await new Promise(done => setTimeout(done, 3000));
        }
    }
    if (!isGone) void tick();
});
onBeforeUnmount(() => {
    isGone = true;
    clearTimeout(timer);
    clearInterval(seconds);
});

/** On a phone the page scrolls, on a wide screen only the column on the left */
const isNarrow = () => window.matchMedia('(max-width: 860px)').matches;
async function show(target: 'map' | 'side') {
    await nextTick();
    if (isNarrow()) (target === 'map' ? mapBox.value : side.value)?.scrollIntoView({ block: 'start', behavior: 'smooth' });
    else side.value?.scrollTo({ top: 0 });
}

function choose(point: Point, metres = 0) {
    tapHint.value = '';
    // Every further tap corrects the place, as long as the form is open
    const isFirst = place.value === null;
    place.value = point;
    accuracy.value = metres;
    choosing.value = '';
    if (isFirst) void show('side');
}
function goTo(point: Point) {
    map.value?.go(point);
    zoomed();
    void show('map');
}
function zoomed() {
    tapHint.value = 'Näher herangeholt. Tippe die Stelle jetzt genau an.';
}
function start(what: '' | 'seen') {
    [choosing.value, tapHint.value] = [what, ''];
    if (what) void show('map');
}
function edit(what: '' | 'seen' = '') {
    [opened.value, editing.value, news.value] = [search.value, true, ''];
    if (what) start(what);
    else void show('side');
}
async function saved(now: { id: number; version: number }) {
    [isMine, sent, awaited.value] = [true, null, now];
    // First the new result, then the form goes: never the old area in between
    news.value = '';
    await load();
    [editing.value, opened.value] = [false, null];
    await nextTick();
    void show('map');
    await load();
}
async function conflict(text: string) {
    const tried = sent;
    [editing.value, opened.value, sent] = [false, null, null];
    await load();
    // The first try had arrived, only its answer was lost
    news.value = tried && search.value && isSame(search.value.input, tried) ? '' : text;
}
function cancel() {
    [editing.value, opened.value, choosing.value] = [false, null, ''];
    if (search.value) [place.value, radius.value] = [search.value.input.place, search.value.input.radius];
    void load();
}
function askEnd() {
    ending.value = true;
}
async function end() {
    try {
        setSaving(true);
        await remove('/search').finally(() => setSaving(false));
        isMine = true;
        await load();
    } catch (error) {
        problem.value = message(error);
    }
}
async function reopen() {
    let problem = '';
    try {
        canReopen.value = false;
        setSaving(true);
        await post('/search/reopen').finally(() => setSaving(false));
        isMine = true;
    } catch (error) {
        problem = message(error);
    }
    await load();
    news.value = problem;
    if (problem && !search.value) canReopen.value = await get<Options>('/options').then(answer => answer.canReopen).catch(() => true);
}
async function copy() {
    const text = handover.value;
    try {
        await navigator.clipboard.writeText(text);
    } catch {
        // Only allowed with https: select it, then it can be copied by hand
        document.querySelector<HTMLTextAreaElement>('.handover')?.select();
        document.execCommand('copy');
    }
    copied.value = true;
    setTimeout(() => { copied.value = false; }, 3000);
}
</script>

<template>
    <main class="live-page">
        <div v-if="isOver || problem || news || isWrongClock || drawing?.failed" class="notices">
            <p v-if="isOver" class="note note-stop" role="alert">Keine Verbindung zum Server seit {{ clock(lastAnswer / 1000) }} Uhr. Das Gebiet ist von da, seitdem ist nichts mehr aktualisiert.</p>
            <p v-else-if="problem" class="note note-stop" role="alert">{{ problem }}</p>
            <p v-if="isWrongClock" class="note note-air">Die Uhren dieses Geräts und des Servers gehen um {{ Math.round(Math.abs(offset) / 60) }} Minuten verschieden. Prüfe beide, jede Minute zählt.</p>
            <p v-if="drawing?.failed" class="note note-stop" role="alert"><strong>UAV-BOS{{ drawing.name ? `, ${drawing.name}` : '' }}:</strong> {{ drawing.text }}</p>
            <p v-if="news" class="note note-air" role="status">{{ news }} <button v-if="canReopen" type="button" class="link" @click="reopen">Wieder öffnen</button></p>
        </div>
        <div class="live-stage">
            <div ref="side" class="live-side">
                <p v-if="awaited && (!search || isBehind)" class="note note-air" role="status">Gespeichert. Das neue Gebiet ist noch nicht geladen{{ search ? ', gezeigt ist noch das alte.' : '.' }}</p>
                <SearchForm v-if="options && isForm && !(awaited && !search && !editing)" :key="editing ? `edit ${opened?.id}` : 'new'" :options="options" :place="place" :input="editing ? opened?.input ?? null : null" :open="editing ? opened : null"
                    :choosing="choosing" :offset="offset" :accuracy="accuracy" :hint="tapHint"
                    @saved="saved" @conflict="conflict" @place="choose" @choose="start" @radius="radius = $event" @go="goTo" @saving="setSaving" @sent="noteSent" @touched="noteTouched">
                    <button v-if="editing" type="button" class="btn" @click="cancel">Abbrechen</button>
                </SearchForm>
                <template v-else-if="search">
                    <p v-for="warning in search.report.warnings" :key="warning" class="note note-air">{{ warning }}</p>
                    <section class="card pad stack result" aria-live="polite">
                        <div>
                            <h1>{{ search.report.title }}</h1>
                            <p class="value">{{ search.report.value }}</p>
                        </div>
                        <p v-if="hasArea && isOver" class="update old"><strong>Stand {{ clock(search.calculatedAt) }} Uhr, veraltet.</strong> Ohne Verbindung kommt kein neues Gebiet.</p>
                        <p v-else-if="hasArea" class="update"><strong>Stand {{ clock(search.calculatedAt) }} Uhr.</strong> Aktualisiert sich um {{ clock(search.nextAt) }} Uhr.</p>
                        <ul><li v-for="line in [...search.report.details, ...search.report.hints]" :key="line">{{ line }}</li></ul>
                        <p class="hint">{{ what }}, zuletzt gesehen {{ seenText }}.</p>
                        <details v-if="search.report.basis.length">
                            <summary>So ist gerechnet</summary>
                            <ul><li v-for="line in search.report.basis" :key="line">{{ line }}</li></ul>
                        </details>
                        <div class="actions">
                            <button v-if="search.kind === 'none'" type="button" class="btn btn-primary" @click="edit('seen')">Stelle neu antippen</button>
                            <button type="button" class="btn" @click="edit()">Angaben ändern</button>
                        </div>
                    </section>
                    <RidesCard v-if="hasArea" :rides="rides" :failed="ridesFailed" :chosen="chosen" :ride="chosenRide" :is-old="isOver || areRidesOld" :drawn="MOST" @choose="chooseLine" @changed="renewRides" />
                    <DrawCard v-if="hasArea || search.drawing" :search="search" @changed="load" />
                    <details v-if="search.handover" class="card change">
                        <summary>Text für die Leitstelle</summary>
                        <div class="pad stack">
                            <textarea class="handover" readonly :value="handover" aria-label="Text für die Leitstelle"></textarea>
                            <div><button type="button" class="btn" @click="copy">{{ copied ? 'Kopiert' : 'Kopieren' }}</button></div>
                        </div>
                    </details>
                    <div class="actions">
                        <button v-if="!ending" type="button" class="btn btn-danger" @click="askEnd">Suche beenden</button>
                        <template v-else>
                            <button type="button" class="btn" @click="ending = false">Weitersuchen</button>
                            <button type="button" class="btn btn-danger" @click="end">Für alle beenden</button>
                        </template>
                    </div>
                </template>
                <p v-else class="card pad hint">Wird geladen…</p>
                <p class="hint">Erprobung. Nur eine erste Einschätzung, kein amtliches Suchgebiet. Es entscheidet die Einsatzleitung.</p>
            </div>
            <div ref="mapBox" class="stack map-side">
                <SearchMap v-if="options" ref="map" :search="isForm ? null : search" :seen="place" :radius="radius" :rides="isForm ? null : rides" :chosen="chosen" :ride="chosenRide" :is-old="isOver || areRidesOld" :home="options.home" :most="MOST" :drones="drones" :choosing="choosing !== '' || isForm" :close="15" @place="choose" @zoomed="zoomed" @choose="chooseLine" />
                <ul v-if="search && hasArea && !isForm" class="legend">
                    <li><i></i>zuerst absuchen</li><li v-if="search.areas.length > 1"><i class="key-then"></i>danach</li><li v-if="search.areas.length > 2"><i class="key-rest"></i>8 von 10 gefunden</li><li><i class="key-most"></i>eure Höchstentfernung</li>
                    <template v-if="rides?.result"><li><i class="key-bus"></i>Bus</li><li><i class="key-rail"></i>Bahn</li><li>gestrichelt: noch nicht erreicht</li></template>
                </ul>
            </div>
        </div>
    </main>
</template>
