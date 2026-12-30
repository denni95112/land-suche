// Before the page is drawn, otherwise it flashes in the wrong colours
try {
    const theme = localStorage.getItem('theme');
    if (theme) document.documentElement.dataset.theme = theme;
} catch (error) { /* default of the device */ }
