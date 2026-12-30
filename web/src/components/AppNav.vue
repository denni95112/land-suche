<script setup lang="ts">
import { onBeforeUnmount, onMounted } from 'vue';
import { session } from '../session';

const pages = [
    { to: '/', name: 'Suche', icon: 'M10.5 4a6.5 6.5 0 1 0 .01 0 M15.4 15.4 21 21' },
    { to: '/einstellungen', name: 'Einstellungen', icon: 'M4 7h9 M17 7h3 M15 5v4 M4 17h3 M11 17h9 M9 15v4 M4 12h12 M18 12h2 M17 10v4' }
];
onMounted(() => document.body.classList.add('has-nav'));
onBeforeUnmount(() => document.body.classList.remove('has-nav'));
</script>

<template>
    <nav class="app-nav" aria-label="Seiten">
        <RouterLink v-for="page in pages" :key="page.to" :to="page.to" class="nav-item">
            <svg class="icon" viewBox="0 0 24 24" aria-hidden="true"><path :d="page.icon" /></svg>
            <span>{{ page.name }}</span>
            <span v-if="page.to === '/einstellungen' && session.hasUpdate" class="nav-new">Update</span>
        </RouterLink>
    </nav>
</template>
