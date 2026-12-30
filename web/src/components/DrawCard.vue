<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { get, put, remove, type Mission, type Search } from '../api';
import { message } from '../text';

/** Draws the area into a mission of UAV-BOS, only after a click */
const props = defineProps<{ search: Search }>();
const emit = defineEmits<{ changed: [] }>();

const missions = ref<Mission[] | null>(null);
const mission = ref('');
const problem = ref('');
const busy = ref(false);
const drawing = computed(() => props.search.drawing);

const isOpen = ref(false);
/** Whenever a mission can be chosen, also after "Nicht mehr zeichnen" */
watch(() => isOpen.value && !drawing.value?.mission, async canChoose => {
    if (!canChoose) return;
    [problem.value, missions.value] = ['', null];
    try {
        missions.value = await get<Mission[]>('/missions');
        if (missions.value.length === 1) mission.value = missions.value[0]!.id;
    } catch (error) {
        problem.value = message(error);
    }
});
async function run(action: () => Promise<unknown>) {
    busy.value = true;
    problem.value = '';
    try {
        await action();
    } catch (error) {
        problem.value = message(error);
    } finally {
        busy.value = false;
    }
    emit('changed');
}
</script>

<template>
    <details class="card change" @toggle="isOpen = ($event.target as HTMLDetailsElement).open">
        <summary>{{ drawing?.mission ? drawing.isDrawn ? 'In UAV-BOS gezeichnet' : 'In UAV-BOS noch nicht gezeichnet' : 'In UAV-BOS zeichnen' }}</summary>
        <div class="pad stack">
            <p v-if="drawing && !drawing.failed" class="note" role="status"><strong v-if="drawing.name">{{ drawing.name }}: </strong>{{ drawing.text }}</p>
            <div v-if="drawing?.mission"><button type="button" class="btn" :disabled="busy" @click="run(() => remove('/drawing'))">Nicht mehr zeichnen</button></div>
            <template v-else>
                <p class="hint">Alle in der Mission sehen das Gebiet, auch auf den Controllern. Es wird alle fünf Minuten erneuert und verschwindet mit dem Ende der Suche. Fällt das Netz aus, bleibt es stehen. Darum steht die Uhrzeit im Namen. Linien von Bus und Bahn werden nicht gezeichnet.</p>
                <p v-if="missions && !missions.length" class="note">Es läuft keine Mission.</p>
                <template v-else-if="missions">
                    <div class="field"><label for="mission">Mission</label><select id="mission" v-model="mission"><option value="" disabled>bitte wählen</option><option v-for="item in missions" :key="item.id" :value="item.id">{{ item.name }}</option></select></div>
                    <div><button type="button" class="btn btn-primary" :disabled="busy || !mission" @click="run(() => put('/drawing', { mission }))">Zeichnen</button></div>
                </template>
                <p v-else-if="!problem" class="hint">Missionen werden geladen…</p>
            </template>
            <p v-if="problem" class="note note-stop" role="alert">{{ problem }}</p>
        </div>
    </details>
</template>
