<script setup lang="ts">
import { COFFEE, GITHUB, OWNER, WEBSITE, ich } from '../programm';
import { session } from '../session';
</script>

<template>
    <footer class="site-footer">
        <span>Version {{ session.version }}, <RouterLink to="/changelog">Changelog</RouterLink></span>
        <span>MIT License, erstellt von <a :href="GITHUB" target="_blank" rel="noopener noreferrer">{{ OWNER }}</a></span>
        <RouterLink to="/ueber">Über die App</RouterLink>
        <a :href="WEBSITE" target="_blank" rel="noopener noreferrer">open-drone-tools.de</a>
        <a :href="`${GITHUB}/${ich.repo}`" target="_blank" rel="noopener noreferrer">GitHub</a>
        <a :href="COFFEE" target="_blank" rel="noopener noreferrer">Projekt unterstützen</a>
    </footer>
</template>
