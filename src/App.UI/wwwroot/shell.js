// Tastenkürzel, Dialoge und Farbschema des Fensters
window.shell = {
    showModal(dialog) {
        dialog.showModal();
        // Auf Touchgeräten ginge sonst sofort die Tastatur auf.
        const first = this.touch() ? null : dialog.querySelector('[data-focus]') ?? dialog.querySelector('input:not([type=checkbox], [type=radio])');
        if (!first) dialog.tabIndex = -1;
        (first ?? dialog).focus();
        dialog.addEventListener('click', event => { if (event.target === dialog) dialog.close(); });
    },

    toTop(element) { element.scrollTop = 0; },

    touch: () => matchMedia('(pointer: coarse)').matches,

    /** Schließt den obersten Dialog oder das offene Menü. */
    back() {
        const dialog = [...document.querySelectorAll('dialog[open]')].at(-1);
        const menu = document.querySelector('.menu-backdrop');
        if (dialog) dialog.close();
        else if (menu) menu.click();
        return !!(dialog || menu);
    },

    start(dotnet) {
        const reportScheme = () => {
            const style = getComputedStyle(document.querySelector('.app'));
            dotnet.invokeMethodAsync('SetColors', style.getPropertyValue('--is-dark').trim() === '1', style.backgroundColor);
        };
        const overlay = matchMedia('(max-width: 820px)');
        const reportScreen = () => dotnet.invokeMethodAsync('SetScreen', overlay.matches, this.touch());
        overlay.addEventListener('change', reportScreen);
        reportScreen();
        matchMedia('(prefers-color-scheme: dark)').addEventListener('change', reportScheme);
        new MutationObserver(reportScheme).observe(document.querySelector('.app'), { attributes: true, attributeFilter: ['data-theme'] });
        reportScheme();

        const run = (event, name, number = 0) => {
            event.preventDefault();
            dotnet.invokeMethodAsync('Shortcut', name, number);
        };
        // Links gehören in den Standardbrowser, nie in dieses Fenster.
        const openLink = event => {
            const link = event.target.closest?.('a[target=_blank]');
            if (!link || event.button > 1) return;
            event.preventDefault();
            dotnet.invokeMethodAsync('OpenLink', link.href);
        };
        document.addEventListener('click', openLink);
        document.addEventListener('click', event => {
            const field = event.target.closest?.('[data-copy]')?.parentElement.querySelector('input');
            if (!field) return;
            field.select();
            document.execCommand('copy'); // geht auch dort, wo navigator.clipboard fehlt
        });
        document.addEventListener('auxclick', openLink);
        document.addEventListener('keydown', event => {
            if (document.querySelector('dialog[open]')) return;
            const { key, ctrlKey, altKey, shiftKey } = event;
            if (altKey && !ctrlKey && key === 'ArrowDown') return run(event, shiftKey ? 'next-unread' : 'next');
            if (altKey && !ctrlKey && key === 'ArrowUp') return run(event, 'previous');
            if (altKey && !ctrlKey && /^[1-9]$/.test(key)) return run(event, 'number', Number(key));
            if (ctrlKey && !altKey && key === ',') return run(event, 'settings');
            if (ctrlKey && !altKey && key.toLowerCase() === 'k') return run(event, 'switch');
            if (ctrlKey && !altKey && key.toLowerCase() === 'f') return run(event, shiftKey ? 'search-all' : 'search');
            // Lostippen landet immer im Eingabefeld.
            if (!ctrlKey && !altKey && key.length === 1 && !event.target.closest('input, textarea, select, button')) document.querySelector('.composer textarea')?.focus();
        });
    },
};
