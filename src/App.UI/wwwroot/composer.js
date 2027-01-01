// Tasten im Eingabefeld: Senden, Vervollständigen, frühere Eingaben
export function attach(input, entry, dotnet) {
    const touch = matchMedia('(pointer: coarse)');
    let cycle = null; // laufende Tab-Vervollständigung

    const fit = () => {
        // Zum Messen klappt das Feld kurz zusammen. Der Rahmen behält solange seine Höhe,
        // sonst rückt der Browser den Chat zurecht und der hält das für Scrollen.
        entry.style.height = entry.offsetHeight + 'px';
        input.style.height = 'auto';
        const height = Math.min(input.scrollHeight + 2, 200);
        input.style.height = height + 'px';
        entry.style.height = '';
    };

    function set(text, focus) {
        input.value = text;
        cycle = null;
        fit();
        // Auf Touchgeräten geht die Tastatur nur auf Wunsch auf.
        if (focus && !touch.matches) input.focus();
    }

    function replace(start, end, text) {
        input.setRangeText(text, start, end, 'end');
        input.dispatchEvent(new Event('input', { bubbles: true }));
    }

    async function complete(backwards) {
        if (!cycle) {
            const end = input.selectionStart;
            const start = Math.max(input.value.lastIndexOf(' ', end - 1), input.value.lastIndexOf('\n', end - 1)) + 1;
            const before = input.value;
            const options = await dotnet.invokeMethodAsync('Complete', before.slice(start, end), start === 0);
            if (options.length === 0 || input.value !== before) return; // inzwischen weitergetippt
            cycle = { options, start, end, index: backwards ? 0 : -1 };
        }
        const count = cycle.options.length;
        cycle.index = (cycle.index + (backwards ? count - 1 : 1)) % count;
        const text = cycle.options[cycle.index];
        const { start, end } = cycle;
        const current = cycle;
        replace(start, end, text);
        current.end = start + text.length;
        cycle = current;
    }

    input.addEventListener('input', () => { cycle = null; fit(); });
    input.addEventListener('keydown', async event => {
        if (event.isComposing) return;
        if (event.key === 'Enter' && !event.shiftKey) {
            event.preventDefault();
            submit();
        } else if (event.key === 'Escape') {
            dotnet.invokeMethodAsync('CancelReply');
        } else if (event.key === 'Tab' && !event.ctrlKey && !event.altKey && (cycle || input.value.length > 0)) {
            event.preventDefault();
            await complete(event.shiftKey);
        } else if ((event.key === 'ArrowUp' || event.key === 'ArrowDown') && !event.altKey && !event.ctrlKey && !event.shiftKey && !input.value.includes('\n')) {
            event.preventDefault();
            const text = await dotnet.invokeMethodAsync('History', event.key === 'ArrowUp' ? 1 : -1);
            if (text !== null) set(text, true);
        }
    });

    const submit = () => { if (input.value.trim()) dotnet.invokeMethodAsync('SubmitAsync', input.value); };
    // Der Knopf darf dem Textfeld den Fokus nicht nehmen, sonst klappt die Tastatur zu.
    entry.addEventListener('pointerdown', event => { if (event.target.closest('button')) event.preventDefault(); });
    entry.addEventListener('mousedown', event => { if (event.target.closest('button')) event.preventDefault(); });
    entry.addEventListener('click', event => {
        const key = event.target.closest('button')?.dataset.key;
        if (key === 'send') submit();
        else if (key === 'attach') picker().click();
        else if (key === 'complete' && input.value) complete(false);
    });

    // ---- Dateien: Knopf, Einfügen, Hineinziehen ----
    const page = new AbortController(); // gilt für die Ereignisse der ganzen Seite
    const picker = () => entry.querySelector('input[type=file]'); // fehlt, wo nichts hochgeladen werden kann

    function addFiles(files, ask) {
        if (files.length === 0 || !picker()) return;
        dotnet.invokeMethodAsync('AddFiles', [...files].map(file => ({ name: file.name, size: file.size, content: DotNet.createJSStreamReference(file) })), ask);
    }

    entry.addEventListener('change', event => {
        if (event.target !== picker()) return;
        addFiles(event.target.files, false);
        event.target.value = ''; // sonst meldet sich dieselbe Datei kein zweites Mal
    });
    input.addEventListener('paste', event => {
        // Office legt zum Text auch ein Bild davon ab, gemeint ist der Text.
        if (event.clipboardData.files.length === 0 || event.clipboardData.getData('text/plain') || !picker()) return;
        event.preventDefault();
        addFiles(event.clipboardData.files, true);
    });
    // Ohne das würde die Datei statt der App angezeigt, darum auch dort abfangen, wo sie niemand annimmt.
    const drag = (type, act) => document.addEventListener(type, event => {
        if (!event.dataTransfer?.types.includes('Files')) return;
        event.preventDefault();
        const welcome = picker() && !document.querySelector('dialog[open]');
        event.dataTransfer.dropEffect = welcome ? 'copy' : 'none';
        act(event, welcome);
    }, { signal: page.signal });
    drag('dragover', (_, welcome) => entry.classList.toggle('dropping', !!welcome));
    drag('dragleave', event => { if (!event.relatedTarget) entry.classList.remove('dropping'); });
    drag('drop', (event, welcome) => {
        entry.classList.remove('dropping');
        if (welcome) addFiles(event.dataTransfer.files, true);
    });

    return {
        set,
        detach: () => page.abort(),
        // Hängt einen Link an, ohne den Nutzer beim Tippen zu stören.
        append(text) {
            const end = input.value.length;
            const atEnd = input.selectionStart === end;
            input.setRangeText((end === 0 || /\s$/.test(input.value) ? '' : ' ') + text + ' ', end, end, atEnd ? 'end' : 'preserve');
            input.dispatchEvent(new Event('input', { bubbles: true }));
            if (!touch.matches && !document.querySelector('dialog[open]')) input.focus();
        },
        remove(text) {
            const start = input.value.indexOf(text);
            if (start < 0) return;
            const end = start + text.length;
            input.setRangeText('', start, input.value[end] === ' ' ? end + 1 : end, 'preserve');
            input.dispatchEvent(new Event('input', { bubbles: true }));
        },
        insert(text) {
            input.focus();
            replace(input.selectionStart, input.selectionEnd, text);
        },
    };
}
