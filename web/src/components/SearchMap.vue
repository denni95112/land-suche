<script setup lang="ts">
import L from 'leaflet';
import { onBeforeUnmount, onMounted, ref, useTemplateRef, watch } from 'vue';
import type { Drone, Point, Rides, Search } from '../api';
import { byWeight, isRail, nameOf, rideOf, stopsOf } from '../lines';
import { clock, distance } from '../text';

/** choosing: a tap on the map is a place */
const props = defineProps<{ search: Search | null; seen: Point | null; radius: number; rides: Rides | null; chosen: string; ride: number; isOld: boolean; home: Point | null; most: number; drones: Drone[]; choosing: boolean; close: number }>();
const emit = defineEmits<{ place: [place: Point, accuracy: number]; zoomed: []; choose: [line: string, ride: number] }>();

// home: where the map begins without a search
// close: farther out a finger covers a kilometre, so the first tap only brings the place closer

const box = useTemplateRef<HTMLElement>('box');
const icon = (className: string, text = '') => L.divIcon({ className: '', html: `<div class="${className}">${text}</div>`, iconSize: [0, 0] });
let map: L.Map | null = null;
let observer: ResizeObserver | null = null;
let shownFor = '';
let moved = false; // by hand, then an update leaves the section as it is
let fitting = false; // not by hand
let tapTimer = 0;
const ways = L.layerGroup();
const zones = L.layerGroup();
const marks = L.layerGroup();
const drones = L.layerGroup();
const still = { interactive: false, smoothFactor: 0.5 };

function drawSearch() {
    zones.clearLayers();
    marks.clearLayers();
    const { search } = props;
    if (search?.kind === 'land') L.circle(search.input.place, { radius: search.maxDistance, className: 'most', fill: false, interactive: false }).addTo(zones);
    // The smallest last, it lies on top
    for (const area of [...(search?.areas ?? [])].reverse()) {
        L.polygon(area.rings, { className: 'zone-edge', weight: 7, fill: false, ...still }).addTo(zones);
        L.polygon(area.rings, { className: `area-${area.zone}`, weight: area.zone === 'first' ? 4 : 3, ...still }).addTo(zones);
    }
    if (props.seen) {
        L.circle(props.seen, { radius: props.radius, className: 'seen-radius', interactive: false }).addTo(marks);
        L.marker(props.seen, { icon: icon('map-seen'), alt: 'Zuletzt gesehen', interactive: false, zIndexOffset: 400 }).addTo(marks);
    }
    // New input: show all of it. An update by itself: only if a part has left the picture and nobody has moved the map
    const key = search ? JSON.stringify([search.id, search.input]) : '';
    if (key !== shownFor) {
        shownFor = key;
        showAll();
    } else if (search && !moved && map && !map.getBounds().contains(bounds(search))) showAll();
    checkHidden();
}

function drawRides() {
    ways.clearLayers();
    const result = props.rides?.result;
    if (!result || !props.search) return;
    const every = [...result.lines, ...result.changes];
    const chosen = every.find(line => line.id === props.chosen);
    // Without a choice: what runs right now, then the nearest stops
    const lines = chosen ? [chosen] : byWeight(result.lines).slice(0, props.most);
    for (const line of lines) {
        // The chosen ride with its own stops, otherwise the longest way of all rides
        const ride = rideOf(line, props.ride);
        const stops = chosen ? stopsOf(line, ride, props.rides!.now) : line.ways[0]!.map((stop, i) => ({ ...stop, time: 0, isReached: i > 0 && i <= line.reached }));
        const way = stops.map(stop => stop.place);
        const kind = isRail(line) ? 'way-rail' : 'way-bus';
        const name = `${line.name} nach ${nameOf(line)}`;
        L.polyline(way, { className: 'way-edge', weight: chosen ? 8 : 5, ...still }).addTo(ways);
        // What the person can have reached by now is drawn through, the rest dashed
        const reached = stops.reduce((last, stop, i) => (stop.isReached ? i : last), 0);
        const choose = () => emit('choose', line.id, 0);
        if (reached > 0) L.polyline(way.slice(0, reached + 1), { className: kind, weight: chosen ? 5 : 3 }).bindTooltip(name, { sticky: true }).on('click', choose).addTo(ways);
        if (reached < way.length - 1) L.polyline(way.slice(reached), { className: `${kind} open`, weight: chosen ? 4 : 2 }).bindTooltip(name, { sticky: true }).on('click', choose).addTo(ways);
        if (chosen) for (const [i, stop] of stops.entries()) L.marker(stop.place, { icon: icon(`map-stop small${stop.isReached || i === 0 ? '' : ' open'}`), alt: stop.name }).bindTooltip(`${clock(stop.time)} ${stop.name}`, { direction: 'top', offset: [0, -6] }).addTo(ways);
        for (const one of chosen ? [ride] : line.rides) if (one.between && !props.isOld) L.marker(one.between, { icon: icon(`map-ride${isRail(line) ? ' is-rail' : ''}`, line.name.replace(/[<>&"]/g, '')), alt: name, zIndexOffset: 350 }).bindTooltip(`${name}, ab ${clock(one.leaves)}, laut Fahrplan hier. Nächster Halt ${clock(one.nextAt!)} ${one.nextStop}`, { direction: 'top', offset: [0, -14] }).on('click', () => emit('choose', line.id, one.id)).addTo(ways);
    }
    if (!chosen) for (const stop of result.stops) L.marker(stop.place, { icon: icon(`map-stop${stop.lines.length ? '' : ' open'}`, 'H'), alt: stop.name, zIndexOffset: 200 }).bindTooltip(`${stop.name}, ${distance(stop.metres)}${stop.lines.length ? `: ${stop.lines.join(', ')}` : ''}`, { direction: 'top', offset: [0, -12] }).addTo(ways);
}

/** The whole way of the chosen line, afterwards the area again */
function showChosen() {
    const line = [...(props.rides?.result?.lines ?? []), ...(props.rides?.result?.changes ?? [])].find(item => item.id === props.chosen);
    if (!map || !props.search) return;
    if (!line) { showAll(); return; }
    moved = true;
    fitting = true;
    const ride = rideOf(line, props.ride);
    const stops = stopsOf(line, ride, props.rides!.now);
    const reached = stops.filter((stop, i) => i === 0 || stop.isReached || stop.name === ride.nextStop);
    map.fitBounds(L.latLngBounds([props.search.input.place, ...(reached.length > 1 ? reached : stops).map(stop => stop.place), ...(ride.between ? [ride.between] : [])]), { padding: [40, 40], maxZoom: 16, animate: false });
    fitting = false;
    checkHidden();
}

function drawDrones() {
    drones.clearLayers();
    for (const drone of props.drones) {
        if (!drone.place || (drone.age ?? 1e9) > 600) continue;
        L.marker(drone.place, { icon: icon(`map-drone${(drone.age ?? 0) > 30 ? ' old' : ''}`), alt: drone.name, title: drone.name, zIndexOffset: 500 }).bindTooltip(drone.name, { permanent: true, direction: 'right', offset: [10, 0], className: 'map-name' }).addTo(drones);
    }
}

/** A part of the area lies outside of the picture */
const hidden = ref(false);
function checkHidden() {
    const { search } = props;
    hidden.value = Boolean(map && search && !map.getBounds().contains(bounds(search)));
}

function bounds(search: Search): L.LatLngBounds {
    // What is to be flown, not the widest zone
    const points = [search.input.place, ...search.areas.filter(area => area.zone !== 'rest').flatMap(area => area.rings.flat())];
    return L.latLngBounds(points);
}

function showAll() {
    if (!map || !props.search) return;
    moved = false;
    fitting = true;
    map.fitBounds(bounds(props.search), { padding: [40, 40], maxZoom: 16, animate: false });
    fitting = false;
    checkHidden();
}

function tap(event: L.LeafletMouseEvent) {
    if (!props.choosing) return;
    // A double tap only zooms
    clearTimeout(tapTimer);
    tapTimer = window.setTimeout(() => {
        if (!map) return;
        if (map.getZoom() < props.close) {
            map.setView(event.latlng, props.close);
            emit('zoomed');
            return;
        }
        const beside = map.containerPointToLatLng(map.latLngToContainerPoint(event.latlng).add([15, 0]));
        emit('place', [Number(event.latlng.lat.toFixed(6)), Number(event.latlng.lng.toFixed(6))], event.latlng.distanceTo(beside));
    }, 260);
}
/** A town was searched for */
function go(place: Point) { map?.setView(place, 15); }
defineExpose({ showAll, go });

onMounted(() => {
    map = L.map(box.value!).setView(props.home ?? [51.2, 10.3], props.home ? 13 : 6);
    map.attributionControl.setPrefix(false);
    L.control.scale({ imperial: false }).addTo(map);
    L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', { maxZoom: 19, attribution: '&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a>' }).addTo(map);
    for (const layer of [zones, ways, marks, drones]) layer.addTo(map);
    map.on('click', tap);
    map.on('dblclick', () => clearTimeout(tapTimer));
    map.on('dragstart', () => { moved = true; });
    map.on('zoomstart', () => { if (!fitting) moved = true; });
    map.on('moveend', checkHidden);
    observer = new ResizeObserver(() => map?.invalidateSize({ animate: false }));
    observer.observe(box.value!);
    drawSearch();
    drawRides();
    drawDrones();
});
onBeforeUnmount(() => {
    observer?.disconnect();
    clearTimeout(tapTimer);
    map?.remove();
    map = null;
});
watch(() => [props.search, props.seen, props.radius], drawSearch);
watch(() => [props.search?.id, props.rides, props.chosen, props.ride, props.isOld], drawRides);
watch(() => [props.chosen, props.ride], showChosen);
watch(() => props.drones, drawDrones);
</script>

<template>
    <div :class="['map-frame', { choosing }]">
        <div ref="box" class="map" role="region" aria-label="Karte"></div>
        <button v-if="search" type="button" class="btn btn-small map-fit" @click="chosen ? emit('choose', '', 0) : showAll()">{{ chosen ? 'Zurück zum Suchgebiet' : 'Alles zeigen' }}</button>
        <p v-if="isOld && rides" class="map-more map-old" role="status">Bus und Bahn: Stand {{ clock(rides.now) }} Uhr, veraltet</p>
        <p v-if="hidden && !chosen" class="map-more" role="status">Das Gebiet geht außerhalb des Bildes weiter.</p>
    </div>
</template>
