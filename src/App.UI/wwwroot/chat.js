// Scrollen, Auswahl und Kopieren der Chatansicht.
// Blazor ändert die Zeilen, der MutationObserver korrigiert die Position noch vor dem nächsten Bild.
const EDGE = 1500;

export function attach(scroller, list, actions, dotnet) {
    let following = true;
    let paused = false;     // folgt nur wegen einer Textauswahl gerade nicht
    let pausedTop = 0;
    let loading = false;
    let selecting = false;
    let anchor = null;      // { row, top } relativ zum Listenanfang
    let lastTop = 0;
    let height = 0;
    let content = 0;
    let jump = null;

    const num = key => Number(list.dataset[key]);
    const maxTop = () => scroller.scrollHeight - scroller.clientHeight;
    const atBottom = () => maxTop() - scroller.scrollTop < 4;
    const topOf = row => row.getBoundingClientRect().top - list.getBoundingClientRect().top;

    function firstVisible() {
        const rows = list.children;
        const edge = scroller.getBoundingClientRect().top;
        let low = 0, high = rows.length - 1;
        while (low < high) {
            const middle = (low + high) >> 1;
            if (rows[middle].getBoundingClientRect().bottom > edge) high = middle; else low = middle + 1;
        }
        return rows[low] ?? null;
    }

    function remember() {
        const row = firstVisible();
        anchor = row && { row, top: topOf(row) };
        lastTop = scroller.scrollTop;
        height = scroller.clientHeight;
        content = scroller.scrollHeight;
    }

    function restore() {
        if (!anchor?.row.isConnected) return;
        const delta = topOf(anchor.row) - anchor.top;
        if (Math.abs(delta) < 0.5) return;
        // Wurde die Liste kürzer, hat der Browser die Position evtl. schon begrenzt.
        const base = scroller.scrollTop >= maxTop() - 1 ? lastTop : scroller.scrollTop;
        scroller.scrollTop = base + delta;
    }

    function applyJump() {
        jump = list.dataset.jump;
        previewed.clear();
        hideActions();
        const target = jump.split(':')[0];
        paused = false;
        if (target === 'end') {
            following = true;
            scroller.scrollTop = maxTop();
            return;
        }
        following = false;
        const row = list.querySelector(`[data-i="${target}"]`);
        if (!row) return;
        row.scrollIntoView({ block: 'center' });
        if (maxTop() < 2 && num('end') === num('total')) setFollowing(true); // alles sichtbar
        row.animate([{ backgroundColor: 'var(--flash)' }, { backgroundColor: 'transparent' }], { duration: 1400 });
    }

    function settle() {
        if (list.dataset.jump !== jump) applyJump();
        else if (following) scroller.scrollTop = maxTop();
        else {
            const before = scroller.scrollTop;
            restore();
            pausedTop += scroller.scrollTop - before; // eigene Korrektur ist kein Scrollen des Nutzers
        }
        remember();
        schedulePreviews();
        if (following) requestAnimationFrame(loadIfNeeded);
    }

    function setFollowing(value) {
        if (value === following) return;
        following = value;
        dotnet.invokeMethodAsync('SetFollowing', value);
    }

    async function loadIfNeeded() {
        if (loading) return;
        // Am Ende nur nachladen, wenn die Liste noch kurz ist, sonst fiele das Ende heraus.
        const older = scroller.scrollTop < EDGE && (num('start') > 0 || num('more') > 0)
            && (!following || list.children.length < 300);
        const newer = !older && !following && maxTop() - scroller.scrollTop < EDGE && num('end') < num('total');
        if (!older && !newer) return;
        loading = true;
        let changed = false;
        try {
            changed = await dotnet.invokeMethodAsync(older ? 'LoadOlderAsync' : 'LoadNewerAsync', selecting);
        } finally {
            loading = false;
        }
        if (changed) requestAnimationFrame(loadIfNeeded);
    }

    function onScroll() {
        // Das Fenster oder der Inhalt (ein Bild ist fertig) wurde kleiner oder größer, niemand hat gescrollt.
        if (scroller.clientHeight !== height || scroller.scrollHeight !== content) { settle(); return; }
        remember();
        schedulePreviews();
        setFollowing(!selecting && atBottom() && num('end') === num('total'));
        loadIfNeeded();
    }

    function onSelectionChange() {
        const selection = getSelection();
        const active = !selection.isCollapsed && selection.rangeCount > 0
            && selection.getRangeAt(0).intersectsNode(list);
        if (active === selecting) return;
        selecting = active;
        if (active) {
            // Beim Markieren darf der Text nicht unter der Maus wegrutschen.
            if (following) { paused = true; pausedTop = scroller.scrollTop; setFollowing(false); }
        } else if (paused && Math.abs(scroller.scrollTop - pausedTop) < 2) {
            paused = false;
            dotnet.invokeMethodAsync('JumpToEndAsync');
        } else {
            paused = false;
            const row = firstVisible();
            if (row) dotnet.invokeMethodAsync('TrimAsync', Number(row.dataset.i));
        }
    }

    function selectedLines(range) {
        const lines = [];
        for (const row of list.children) {
            const text = row.querySelector('.text');
            if (!range.intersectsNode(text)) continue;
            const part = document.createRange();
            part.selectNodeContents(text);
            if (range.compareBoundaryPoints(Range.START_TO_START, part) > 0) part.setStart(range.startContainer, range.startOffset);
            if (range.compareBoundaryPoints(Range.END_TO_END, part) < 0) part.setEnd(range.endContainer, range.endOffset);
            const value = part.toString();
            if (value) lines.push({ prefix: row.dataset.prefix, value });
        }
        return lines;
    }

    function onCopy(event) {
        const selection = getSelection();
        if (selection.isCollapsed) return;
        const lines = selectedLines(selection.getRangeAt(0));
        if (lines.length < 2) return; // innerhalb einer Nachricht: nur der markierte Text
        event.clipboardData.setData('text/plain', lines.map(l => l.prefix + l.value).join('\n'));
        event.preventDefault();
    }

    // ---- Leiste mit Aktionen an der Zeile unter der Maus ----

    let hovered = null;

    const touch = matchMedia('(pointer: coarse)');

    function onHover(event) {
        const row = event.target.closest?.('.row');
        if (row && row !== hovered && !touch.matches) showActions(row);
    }

    // Ohne Maus: Antippen zeigt die Leiste, noch einmal blendet sie aus.
    function onTap(event) {
        const row = event.target.closest('.row');
        if (!touch.matches || event.target.closest('a, button, .nick') || !getSelection().isCollapsed) return;
        if (!row || row === hovered) hideActions(); else showActions(row);
    }

    function showActions(row) {
        hovered = row;
        const links = !!row.querySelector('.text a') && !row.querySelector('.preview');
        const replies = actions.dataset.reply === '1' && row.dataset.reply === '1';
        actions.classList.toggle('links', links);
        actions.classList.toggle('replies', replies);
        actions.classList.toggle('visible', links || replies);
        const body = row.querySelector('.body');
        actions.style.top = body.getBoundingClientRect().top - scroller.getBoundingClientRect().top + scroller.scrollTop - 14 + 'px';
    }

    function hideActions() {
        hovered = null;
        actions.classList.remove('visible');
    }

    function onAction(event) {
        const button = event.target.closest('button');
        if (!button || !hovered) return;
        dotnet.invokeMethodAsync('RowActionAsync', Number(hovered.dataset.id), button.dataset.action, button.title, Math.round(event.clientX), Math.round(event.clientY));
        hideActions();
    }

    // Vorschauen erst laden, wenn man an der Stelle kurz bleibt.
    let previewTimer = 0;
    const previewed = new Set();

    function schedulePreviews() {
        clearTimeout(previewTimer);
        if (list.dataset.previews !== '1') return;
        previewTimer = setTimeout(() => {
            const area = scroller.getBoundingClientRect();
            const ids = [];
            for (const link of list.querySelectorAll('.text a')) {
                const row = link.closest('.row');
                const box = row.getBoundingClientRect();
                if (box.bottom < area.top || box.top > area.bottom || previewed.has(row.dataset.id)) continue;
                previewed.add(row.dataset.id);
                ids.push(Number(row.dataset.id));
            }
            if (ids.length) dotnet.invokeMethodAsync('ShowPreviewsAsync', ids);
        }, 300);
    }

    function onClick(event) {
        const nick = event.target.closest('.body > .nick');
        if (nick) dotnet.invokeMethodAsync('NickClicked', nick.textContent, touch.matches);
        else if (!event.target.closest('.row-actions')) onTap(event);
    }

    // Rechtsklick auf einen Nick zeigt Infos, sonst bleibt das Menü zum Kopieren.
    function onContextMenu(event) {
        const nick = event.target.closest('.body > .nick');
        if (!nick) return;
        event.preventDefault();
        dotnet.invokeMethodAsync('NickClicked', nick.textContent, true);
    }

    function onKeyDown(event) {
        if (document.querySelector('dialog[open]')) return;
        // Blättern geht auch aus dem Eingabefeld heraus.
        if ((event.key === 'PageUp' || event.key === 'PageDown') && !event.ctrlKey && !event.altKey && !event.shiftKey) {
            event.preventDefault();
            scroller.scrollBy({ top: (event.key === 'PageUp' ? -.9 : .9) * scroller.clientHeight });
            return;
        }
        if (!event.ctrlKey || (event.key !== 'Home' && event.key !== 'End') || event.target.value) return;
        event.preventDefault();
        dotnet.invokeMethodAsync(event.key === 'Home' ? 'JumpToStartAsync' : 'JumpToEndAsync');
    }

    const mutations = new MutationObserver(settle);
    mutations.observe(list, { childList: true, subtree: true, attributes: true, characterData: true });
    const resizes = new ResizeObserver(settle);
    resizes.observe(scroller);
    resizes.observe(list);
    scroller.addEventListener('scroll', onScroll, { passive: true });
    document.addEventListener('keydown', onKeyDown);
    scroller.addEventListener('copy', onCopy);
    scroller.addEventListener('click', onClick);
    scroller.addEventListener('contextmenu', onContextMenu);
    list.addEventListener('mousemove', onHover);
    scroller.addEventListener('mouseleave', hideActions);
    actions.addEventListener('click', onAction);
    document.addEventListener('selectionchange', onSelectionChange);
    settle();

    return {
        dispose() {
            clearTimeout(previewTimer);
            mutations.disconnect();
            document.removeEventListener('keydown', onKeyDown);
            resizes.disconnect();
            scroller.removeEventListener('scroll', onScroll);
            scroller.removeEventListener('copy', onCopy);
            scroller.removeEventListener('click', onClick);
            scroller.removeEventListener('contextmenu', onContextMenu);
            document.removeEventListener('selectionchange', onSelectionChange);
        },
    };
}
