<script setup lang="ts">
import { computed, nextTick, ref, useTemplateRef, watch } from 'vue';
import { post, type Line, type Ride, type Rides } from '../api';
import { isRail, KINDS, nameOf, rank, rideOf, stopsOf } from '../lines';
import { clock, distance, message, number, times, when } from '../text';

/** Buses and trains that the person can have taken. chosen: id of the line that the map shows alone, ride: its ride. isOld: no new list has come. drawn: so many lines are on the map */
const props = defineProps<{ rides: Rides | null; failed: boolean; chosen: string; ride: number; isOld: boolean; drawn: number }>();
const emit = defineEmits<{ choose: [id: string, ride: number]; changed: [] }>();

const FEW = 6;
const all = ref(false);
const allRunning = ref(false);
const isOpen = ref(false); // lines after a change
const problem = ref('');
const box = useTemplateRef<HTMLElement>('box');
const result = computed(() => props.rides?.result ?? null);
const lines = computed(() => result.value?.lines ?? []);
const now = computed(() => props.rides?.now ?? 0);
/** Somebody can still be sitting in these. By line, trains first */
const running = (list: Line[]) => list.map(line => ({ line, rides: line.rides.filter(ride => ride.state === 'running') })).filter(item => item.rides.length).sort((a, b) => rank(a.line) - rank(b.line) || a.rides[0]!.nextAt! - b.rides[0]!.nextAt!);
const direct = computed(() => running(lines.value));
const changed = computed(() => running(result.value?.changes ?? []));
const count = computed(() => direct.value.reduce((sum, item) => sum + item.rides.length, 0));
const shown = computed(() => (all.value ? lines.value : lines.value.filter((line, i) => i < FEW || line.id === props.chosen)));
const left = (line: Line) => line.rides.filter(ride => ride.state !== 'next');
const next = (line: Line) => line.rides.find(ride => ride.state === 'next');
const title = computed(() => {
    if (!result.value) return 'Bus und Bahn';
    const many = lines.value.length;
    if (many === 0 && !result.value.isCovered) return 'Bus und Bahn: unbekannt';
    return `Bus und Bahn: ${many === 0 ? 'keine Verbindung möglich' : many === 1 ? '1 Linie möglich' : `${many} Linien möglich`}`;
});
const boards = (line: Line) => [...new Set(line.rides.map(ride => ride.from).filter(Boolean))].join(' oder ');
/** Two in the same minute come from different places, or have begun at different times */
const label = (line: Line, ride: Ride) => {
    const minute = Math.floor(ride.leaves / 60);
    const others = line.rides.filter(other => other !== ride && Math.floor(other.leaves / 60) === minute);
    const from = (item: Ride) => line.ways[item.way]![0]!.name;
    const origin = !others.length ? '' : others.some(other => from(other) === from(ride)) ? ` aus ${from(ride)}, dort ab ${clock(ride.start)}` : ` aus ${from(ride)}`;
    return `${when(ride.leaves)}${origin}${ride.onDemand && !line.onDemand ? ', nach Anruf' : ''}`;
};
/** So many departures can be told apart as buttons */
const MOST = 40;
const choices = (line: Line): Ride[] => {
    const ride = rideOf(line, props.ride);
    return line.rides.length <= MOST ? line.rides : line.rides.filter((item, i) => i < 10 || i >= line.rides.length - MOST + 10 || item === ride);
};

// What was tapped must be in sight, also in the closed part
watch(() => props.chosen, async id => {
    if (!id) return;
    if (id.startsWith('+')) isOpen.value = true;
    await nextTick();
    if (!window.matchMedia('(max-width: 860px)').matches) box.value?.querySelector('li.chosen')?.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
});
async function load() {
    try {
        await post('/timetable');
        emit('changed');
    } catch (error) {
        problem.value = message(error);
    }
}
</script>

<template>
    <section ref="box" class="card pad stack rides">
        <h2>{{ title }}</h2>
        <p v-if="!rides && failed" class="note note-stop" role="alert">Die Verbindungen lassen sich gerade nicht laden. Das heißt nicht, dass es keine gibt.</p>
        <p v-else-if="!rides" class="hint">Verbindungen werden gesucht…</p>
        <template v-else>
            <template v-if="rides.problem">
                <p class="note">{{ rides.problem }}<template v-if="rides.timetable.progress !== null"> {{ rides.timetable.progress }} %</template></p>
                <div v-if="rides.timetable.state === 'none'"><button type="button" class="btn" @click="load">Fahrplan jetzt laden (285 MB)</button></div>
            </template>
            <p v-if="rides.timetable.problem" class="note note-stop" role="alert">{{ rides.timetable.problem }}</p>
            <p v-for="note in rides.notes" :key="note" class="note note-air">{{ note }}</p>
            <template v-if="result">
                <p :class="isOld ? 'note note-stop' : 'hint'">Stand {{ clock(rides.now) }} Uhr{{ isOld ? ', veraltet: Es kommt keine neue Liste.' : '' }}</p>
                <div v-if="(direct.length || result.runningChanges) && !isOld" class="note running">
                    <template v-if="direct.length">
                        <strong>Jetzt noch unterwegs, laut Fahrplan ({{ number(count) }}):</strong>
                        <ul>
                            <li v-for="item in allRunning ? direct : direct.slice(0, FEW)" :key="item.line.id">
                                {{ KINDS[item.line.vehicle] }} {{ item.line.name }} nach {{ nameOf(item.line) }}
                                <span v-for="ride in item.rides" :key="ride.id" class="on"><button type="button" class="link" @click="emit('choose', item.line.id, ride.id)">ab {{ when(ride.leaves) }}</button>, nächster Halt {{ clock(ride.nextAt!) }}: {{ ride.nextStop }}</span>
                            </li>
                        </ul>
                        <button v-if="direct.length > FEW" type="button" class="btn btn-small" @click="allRunning = !allRunning">{{ allRunning ? 'Weniger zeigen' : `Alle ${direct.length} Linien, die noch fahren` }}</button>
                    </template>
                    <template v-if="result.runningChanges">
                        <strong>Nach einmal Umsteigen noch unterwegs ({{ number(result.runningChanges) }}):</strong>
                        <ul>
                            <li v-for="item in changed.slice(0, 5)" :key="item.line.id">
                                {{ KINDS[item.line.vehicle] }} {{ item.line.name }} nach {{ nameOf(item.line) }}
                                <span class="on"><button type="button" class="link" @click="emit('choose', item.line.id, item.rides[0]!.id)">ab {{ when(item.rides[0]!.start) }}</button>, nächster Halt {{ clock(item.rides[0]!.nextAt!) }}: {{ item.rides[0]!.nextStop }}</span>
                            </li>
                        </ul>
                        <p v-if="changed.length > 5" class="hint">Züge stehen zuerst, weitere unten bei den Umstiegen.</p>
                    </template>
                </div>
                <p v-if="!lines.length && result.isCovered" class="hint">Seit der letzten Sichtung fuhr an den Haltestellen der Umgebung laut Fahrplan nichts ab, das die Person erreichen konnte.</p>
                <component :is="part.closed ? 'details' : 'div'" v-for="part in [{ closed: false, list: shown }, { closed: true, list: result.changes }].filter(part => part.list.length)" :key="String(part.closed)" :open="part.closed ? isOpen : undefined" @toggle="part.closed && (isOpen = ($event.target as HTMLDetailsElement).open)">
                    <summary v-if="part.closed">Mit einmal Umsteigen ({{ result.changes.length + result.left }} Linien)</summary>
                    <ol class="lines">
                        <li v-for="line in part.list" :key="line.id" :class="{ chosen: line.id === chosen }">
                            <button type="button" class="line" :aria-expanded="line.id === chosen" @click="emit('choose', line.id === chosen ? '' : line.id, 0)">
                                <span :class="['badge', { 'is-rail': isRail(line) }]">{{ line.name || KINDS[line.vehicle] }}</span>
                                <span class="line-text">
                                    <strong>{{ KINDS[line.vehicle] }} nach {{ nameOf(line) }}</strong>
                                    <span v-if="line.changeFrom">Umstieg aus {{ line.changeFrom }}: {{ line.from }}</span>
                                    <span v-else>{{ line.from }}, {{ distance(line.metres) }} entfernt<template v-if="line.onDemand">, nur nach Anruf</template><template v-if="boards(line)">, einzelne Fahrten ab {{ boards(line) }}</template></span>
                                    <span v-if="left(line).length">ab {{ times(left(line).map(ride => ride.leaves)) }}</span>
                                    <span v-if="line.isRunning && !isOld" class="still">noch unterwegs</span>
                                    <span v-if="next(line)" class="coming">nächste Abfahrt: {{ when(next(line)!.leaves) }} Uhr</span>
                                </span>
                            </button>
                            <div v-if="line.id === chosen" class="way">
                                <template v-if="line.rides.length > 1">
                                    <span class="label">Welche Fahrt?</span>
                                    <div class="departures"><button v-for="item in choices(line)" :key="item.id" type="button" class="chip" :aria-pressed="item === rideOf(line, ride)" @click="emit('choose', line.id, item.id)">{{ label(line, item) }}</button></div>
                                </template>
                                <p class="hint">Fett: kann die Person mit dieser Fahrt schon erreicht haben.<template v-if="rideOf(line, ride).changeFrom"> Umstieg aus {{ rideOf(line, ride).changeFrom }}.</template></p>
                                <ol><li v-for="(stop, i) in stopsOf(line, rideOf(line, ride), now)" :key="i" :class="{ reached: stop.isReached || i === 0 }"><span>{{ i === 0 ? when(stop.time) : clock(stop.time) }}</span> {{ stop.name }}</li></ol>
                            </div>
                        </li>
                    </ol>
                    <template v-if="part.closed">
                        <p v-if="result.left" class="hint">{{ number(result.left) }} weitere Linien sind nicht aufgeführt. Zuerst steht, was noch unterwegs ist, Züge vor Bussen.</p>
                    </template>
                    <template v-else>
                        <p v-if="lines.length > drawn" class="hint">Die Karte zeigt {{ drawn }} von {{ lines.length }} Linien. Ein Tipp zeigt die gewählte.</p>
                        <button v-if="lines.length > FEW" type="button" class="btn btn-small" @click="all = !all">{{ all ? 'Weniger zeigen' : `Alle ${lines.length} Linien zeigen` }}</button>
                    </template>
                </component>
                <details v-if="result.stops.length">
                    <summary>Haltestellen in der Nähe ({{ result.stops.length }})</summary>
                    <ul class="near"><li v-for="stop in result.stops" :key="stop.id"><strong>{{ stop.name }}</strong>, {{ distance(stop.metres) }}<template v-if="stop.lines.length">: {{ stop.lines.join(', ') }}</template></li></ul>
                </details>
                <p class="hint">{{ rides.timetable.text }} Verspätungen, Ausfälle und mehrmaliges Umsteigen fehlen. Umsteigewege: bis 250 m, zu Zügen bis 600 m. Videos aus Fahrzeugen und Bahnhöfen werden bald überschrieben: früh über die Polizei sichern lassen.</p>
            </template>
        </template>
        <p v-if="problem" class="note note-stop" role="alert">{{ problem }}</p>
    </section>
</template>
