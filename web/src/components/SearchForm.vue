<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue';
import { Conflict, get, put, type Options, type Place, type Point, type SearchInput, type Sent } from '../api';
import { session } from '../session';
import { fromForm, message, moment, toForm } from '../text';

/** What the crew knows. Three questions, everything else can stay as it is */
const props = defineProps<{ options: Options; place: Point | null; input: SearchInput | null; open: { id: number; version: number } | null; choosing: '' | 'seen'; offset: number; accuracy: number; hint: string }>();
const emit = defineEmits<{ place: [place: Point]; saved: [now: { id: number; version: number }]; sent: [input: Sent]; conflict: [text: string]; choose: [what: '' | 'seen']; radius: [metres: number]; go: [place: Point]; saving: [isSaving: boolean]; touched: [] }>();

/** Time of the server: the clock of a tablet can be wrong, and the calculation runs over there */
const now = () => Date.now() / 1000 + props.offset;
const input = props.input;
const form = reactive({
    what: input?.what ?? '', radius: input?.radius ?? 50, surroundings: input?.surroundings ?? 'unknown', travel: input?.travel ?? 'foot',
    time: input?.latest ?? null as number | null, span: input ? Math.round((input.latest - input.earliest) / 60) : 0
});
const problem = ref('');
const busy = ref(false);
const hasSurroundings = computed(() => props.options.people.find(item => item.id === form.what)?.hasSurroundings ?? false);
watch(() => form.radius, radius => emit('radius', radius), { immediate: true });
// Nobody taps more exactly than a finger is wide
watch(() => props.accuracy, metres => { if (metres > form.radius) form.radius = RADII.find(item => item.metres >= metres)?.metres ?? 1500; });

const AGO = [{ minutes: 60, name: '1 h' }, { minutes: 180, name: '3 h' }, { minutes: 360, name: '6 h' }, { minutes: 720, name: '12 h' }];
const SPANS = [{ minutes: 0, name: 'genau' }, { minutes: 10, name: 'bis zu 10 min früher' }, { minutes: 30, name: 'bis zu 30 min früher' }, { minutes: 60, name: 'bis zu 1 h früher' }, { minutes: 180, name: 'bis zu 3 h früher' }, { minutes: 720, name: 'bis zu 12 h früher' }];
const spans = computed(() => (SPANS.some(span => span.minutes === form.span) ? SPANS : [...SPANS, { minutes: form.span, name: `bis zu ${form.span} min früher` }]));
const RADII = [{ metres: 20, name: 'genau hier' }, { metres: 50, name: 'auf 50 m' }, { metres: 150, name: 'auf 150 m' }, { metres: 500, name: 'auf 500 m' }, { metres: 1500, name: 'auf 1,5 km' }];

// "14:05" and a day: the clock of the person who saw it, not a date in the future
const isTyping = ref(false);
const local = computed({
    get() {
        if (form.time === null) return '';
        return toForm(form.time);
    },
    set(text: string) {
        const time = text ? fromForm(text) : null;
        // Somebody is typing the year: nothing may be written back into the field
        isTyping.value = Number.isNaN(time);
        if (isTyping.value) return;
        form.time = time;
        isAgo.value = -1;
        isTimeEntered.value = true;
    }
});
const isAgo = ref(-1);
/** Somebody has entered the time in this form, even if it is the same as before */
const isTimeEntered = ref(!input);
const ago = (minutes: number) => {
    form.time = Math.floor(now() - minutes * 60);
    isTyping.value = false;
    isAgo.value = minutes;
    isTimeEntered.value = true;
};

/** Only in the demo: near the made-up drone and buses */
function example() {
    emit('place', props.options.home ?? [53.4655, 7.5215]);
    ago(60);
    form.what = 'dementia';
}

async function save() {
    if (!props.place) { problem.value = 'Tippe zuerst auf der Karte an, wo die Person zuletzt war.'; return; }
    if (form.time === null) { problem.value = 'Trage ein, wann zuletzt gesehen.'; return; }
    if (isTyping.value) { problem.value = 'Prüfe Tag und Uhrzeit.'; return; }
    if (!form.what) { problem.value = 'Wähle, wer gesucht wird.'; return; }
    busy.value = true;
    problem.value = '';
    emit('saving', true);
    try {
        const sent = {
            place: props.place, radius: form.radius, latest: form.time, earliest: form.time - form.span * 60, what: form.what, surroundings: hasSurroundings.value ? form.surroundings : 'unknown' as const, travel: form.travel
        };
        emit('sent', sent);
        const now = await put<{ id: number; version: number }>('/search', { id: props.open?.id ?? null, version: props.open?.version ?? null, ...sent, isTimeEntered: isTimeEntered.value });
        emit('saving', false);
        emit('saved', now);
    } catch (error) {
        emit('saving', false);
        if (error instanceof Conflict) emit('conflict', error.message);
        else problem.value = message(error);
    } finally {
        busy.value = false;
    }
}

/** Towns and stops from the timetable on this server: nobody else learns where somebody is missed */
const query = ref('');
const places = ref<Place[] | null>(null);
const nothing = ref('');
// Whoever has entered something wants to know why it is gone
watch(() => [form.time, form.what, form.radius, form.span, form.surroundings, form.travel, props.place], () => emit('touched'));
let asked = 0;
watch(query, async text => {
    const number = ++asked;
    if (text.trim().length < 3) { places.value = null; return; }
    await new Promise(done => setTimeout(done, 250));
    if (number !== asked) return;
    const found = await get<{ hasTimetable: boolean; list: Place[] }>(`/places?q=${encodeURIComponent(text)}`).catch(() => null);
    if (number !== asked) return;
    places.value = found?.list ?? [];
    nothing.value = !found ? 'Der Server antwortet gerade nicht.' : !found.hasTimetable ? 'Die Ortssuche braucht den Fahrplan. Lade ihn in den Einstellungen.' : 'Nichts gefunden. Versuche nur den Namen des Ortes.';
});
function go(to: Place) {
    query.value = '';
    emit('go', to.place);
}
</script>

<template>
    <form class="card pad stack" novalidate @submit.prevent="save">
        <h1>{{ input ? 'Angaben ändern' : 'Neue Suche' }}</h1>
        <div class="field">
            <span class="label">1. Wo zuletzt gesehen?</span>
            <div v-if="choosing === 'seen'" class="note" role="status">{{ hint || 'Tippe die Stelle auf der Karte an.' }}<template v-if="session.demo"> <button type="button" class="link" @click="example">Beispiel nehmen</button></template></div>
            <div v-if="choosing === 'seen'" class="places">
                <input v-model="query" type="search" placeholder="Ort oder Haltestelle suchen" aria-label="Ort oder Haltestelle suchen" autocomplete="off" @keydown.enter.prevent="places?.[0] && go(places[0])">
                <ul v-if="places"><li v-for="item in places" :key="item.name"><button type="button" class="link" @click="go(item)">{{ item.name }}</button></li><li v-if="!places.length" class="hint">{{ nothing }}</li></ul>
            </div>
            <div v-if="choosing !== 'seen'" class="with-button">
                <select v-model="form.radius" aria-label="Wie genau ist die Stelle?">
                    <option v-for="item in RADII" :key="item.metres" :value="item.metres">{{ item.name }}</option>
                    <option v-if="!RADII.some(item => item.metres === form.radius)" :value="form.radius">auf {{ form.radius }} m</option>
                </select>
                <button type="button" class="btn" @click="emit('choose', 'seen')">Stelle ändern</button>
            </div>
        </div>
        <div class="field">
            <span class="label">2. Vor wie langer Zeit zuletzt gesehen?</span>
            <div class="choice ago"><button v-for="item in AGO" :key="item.minutes" type="button" class="chip" :aria-pressed="isAgo === item.minutes" @click="ago(item.minutes)">{{ item.name }}</button></div>
            <div class="when">
                <input id="time" v-model="local" type="datetime-local" aria-label="Tag und Uhrzeit" @input="isTimeEntered = true">
                <select v-model="form.span" aria-label="Wie genau ist die Uhrzeit?"><option v-for="span in spans" :key="span.minutes" :value="span.minutes">{{ span.name }}</option></select>
            </div>
            <label v-if="input?.notCompared" class="check"><input v-model="isTimeEntered" type="checkbox"> Uhrzeit geprüft, sie stimmt</label>
            <p v-if="form.time !== null" class="when-text">{{ form.span ? `${moment(form.time - form.span * 60)} bis ${moment(form.time)}` : moment(form.time) }}</p>
        </div>
        <div class="field">
            <label for="what">3. Wer wird gesucht?</label>
            <select id="what" v-model="form.what"><option value="" disabled>bitte wählen</option><option v-for="item in options.people" :key="item.id" :value="item.id">{{ item.name }}</option></select>
        </div>
        <div v-if="hasSurroundings" class="field">
            <span class="label">Wo ist die letzte Stelle?</span>
            <div class="choice" role="group" aria-label="Im Ort oder auf dem Land?">
                <button type="button" class="chip" :aria-pressed="form.surroundings === 'town'" @click="form.surroundings = 'town'">im Ort</button>
                <button type="button" class="chip" :aria-pressed="form.surroundings === 'country'" @click="form.surroundings = 'country'">auf dem Land</button>
                <button type="button" class="chip" :aria-pressed="form.surroundings === 'unknown'" @click="form.surroundings = 'unknown'">weiß nicht</button>
            </div>
        </div>
        <div class="field">
            <label for="travel">Unterwegs</label>
            <select id="travel" v-model="form.travel"><option v-for="item in options.travels" :key="item.id" :value="item.id">{{ item.name }}</option></select>
        </div>
        <p v-if="problem" class="note note-stop" role="alert">{{ problem }}</p>
        <button type="submit" class="btn btn-primary btn-big" :disabled="busy">{{ input ? 'Neu rechnen' : 'Suchgebiet zeigen' }}</button>
        <slot />
    </form>
</template>
