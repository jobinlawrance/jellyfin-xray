// A dialog listing everyone found in a title, where viewers can say who someone really is.

import { type FaceGroup, type Faces, getFaces, getPicture, setName } from './api';

const PICTURES_PER_PERSON = 4;
const PICTURES_AT_ONCE = 2;
// How long after somebody was last seen they still count as being in the current scene, in seconds.
const NEARBY = 15;

export const FIX_STYLE = `
.xray-fix{width:min(52em,94vw);max-height:88vh;padding:0;border:0;border-radius:.6em;background:#1c1c1e;color:#eee;font:inherit;overflow-y:auto}
.xray-fix,.xray-fix *{cursor:auto!important}
.xray-fix button,.xray-fix select{cursor:pointer!important}
.xray-fix::backdrop{background:rgba(0,0,0,.7)}
.xray-fix header{position:sticky;top:0;z-index:1;display:flex;justify-content:space-between;align-items:center;gap:1em;padding:1em 1.2em;background:#1c1c1e}
.xray-fix h2{margin:0;font-size:1.25em}
.xray-fix h3{margin:1.2em 0 .4em;font-size:1em}
.xray-fix main{padding:0 1.2em 1.2em}
.xray-fix p{margin:0}
.xray-fix button,.xray-fix select{font:inherit;color:inherit;background:#333336;border:1px solid #66666c;border-radius:.3em;padding:.5em .8em}
.xray-fix section{display:flex;flex-wrap:wrap;gap:.8em 1.2em;align-items:center;padding:.8em 0;border-top:1px solid #38383c}
.xray-fix .xray-faces{display:flex;gap:.4em;flex:1 1 20em}
.xray-fix .xray-faces div{width:4.8em;height:6em;border-radius:.3em;background:#333 center/cover}
.xray-fix .xray-name{flex:1 1 16em;min-width:0}
.xray-fix select{width:100%;box-sizing:border-box}
.xray-fix small{display:block;margin-top:.4em;color:#b5b5ba;font-size:.9em;min-height:1.3em}`;

let dialog: HTMLDialogElement | undefined;

// The player acts on keys wherever they are typed. It listens on the window too, but only from when it opens.
for (const type of ['keydown', 'keyup', 'keypress']) {
    window.addEventListener(type, event => { if (dialog) event.stopImmediatePropagation(); }, true);
}

export function closeFix(): void {
    dialog?.close();
}

/**
 * Opens the dialog.
 * @param time Where the viewer is, to list the people they are looking at first.
 * @param changed Called when a name viewers see has changed.
 */
export async function openFix(itemId: string, time: number, changed: () => void): Promise<void> {
    if (dialog) return;
    const opened = document.createElement('dialog');
    dialog = opened;
    opened.className = 'xray-fix';
    opened.setAttribute('aria-labelledby', 'xray-fix-title');
    for (const type of ['click', 'dblclick', 'pointerdown', 'pointermove', 'mousemove', 'wheel', 'touchstart', 'touchend']) {
        opened.addEventListener(type, event => event.stopPropagation());
    }

    const header = document.createElement('header');
    const title = element('h2', 'Fix names');
    title.id = 'xray-fix-title';
    const close = element('button', 'Close');
    close.type = 'button';
    close.addEventListener('click', () => opened.close());
    header.append(title, close);
    const main = document.createElement('main');
    const message = element('p', 'Loading…');
    message.setAttribute('role', 'status');
    main.append(message);
    opened.append(header, main);

    const pictures = new PictureLoader(opened);
    opened.addEventListener('close', () => {
        pictures.stop();
        opened.remove();
        dialog = undefined;
    });
    document.body.append(opened);
    opened.showModal();

    let faces: Faces;
    try {
        faces = await getFaces(itemId);
    } catch {
        message.textContent = 'The list could not be loaded. Close this and try again.';
        return;
    }

    message.textContent = faces.AppliesAtOnce
        ? 'Each row should show one person. Pick the right name for any that is wrong. Everyone sees the change at once.'
        : 'Each row should show one person. Pick the right name for any that is wrong. An admin checks it before others see it.';
    const isHere = (face: FaceGroup): boolean => face.Appearances.some(([start, end]) => time >= start - NEARBY && time <= end + NEARBY);
    const row = (face: FaceGroup): HTMLElement => describe(itemId, faces, face, pictures, changed);
    for (const [heading, group] of [
        ['On screen around now', faces.Faces.filter(isHere)],
        ['Elsewhere', faces.Faces.filter(face => !isHere(face))]
    ] as const) {
        if (group.length > 0) main.append(element('h3', heading), ...group.map(row));
    }
}

function describe(itemId: string, faces: Faces, face: FaceGroup, pictures: PictureLoader, changed: () => void): HTMLElement {
    const row = document.createElement('section');
    const strip = document.createElement('div');
    strip.className = 'xray-faces';
    for (let i = 0; i < Math.min(face.Pictures, PICTURES_PER_PERSON); i++) {
        const picture = document.createElement('div');
        strip.append(picture);
        pictures.add(picture, () => getPicture(itemId, faces.Version, face.Id, i));
    }

    const select = document.createElement('select');
    select.setAttribute('aria-label', 'Who this is');
    select.append(new Option('Nobody listed here (no name shown)', ''));
    faces.People.forEach((person, i) => select.append(new Option(person.Role ? `${person.Name} (${person.Role})` : person.Name, String(i))));
    const valueOf = (person: number | null | undefined): string => person == null ? '' : String(person);
    let saved = valueOf(face.Suggested ? face.SuggestedPerson : face.Person);
    select.value = saved;

    const seconds = Math.round(face.Appearances.reduce((sum, [start, end]) => sum + end - start, 0));
    const onScreen = `On screen for ${seconds < 60 ? `${seconds} s` : `${Math.round(seconds / 60)} min`}`;
    const waiting = 'Your suggestion is waiting for an admin';
    const status = element('small', face.Suggested ? waiting : onScreen);
    status.setAttribute('role', 'status');
    select.addEventListener('change', async () => {
        const chosen = select.value;
        select.disabled = true;
        status.textContent = 'Saving…';
        try {
            await setName(itemId, faces.Version, face.Id, chosen === '' ? null : Number(chosen));
            saved = chosen;
            status.textContent = faces.AppliesAtOnce ? 'Saved' : chosen === valueOf(face.Person) ? 'Suggestion withdrawn' : waiting;
            if (faces.AppliesAtOnce) changed();
        } catch (error) {
            select.value = saved;
            status.textContent = error instanceof Response && error.status === 409
                ? 'Not saved: this title has just been analysed again. Close this and open it again.'
                : 'Not saved. Try again.';
        } finally {
            select.disabled = false;
        }
    });

    const name = document.createElement('div');
    name.className = 'xray-name';
    name.append(select, status);
    row.append(strip, name);
    return row;
}

function element<K extends keyof HTMLElementTagNameMap>(tag: K, text: string): HTMLElementTagNameMap[K] {
    const result = document.createElement(tag);
    result.textContent = text;
    return result;
}

/** Fetches pictures as they scroll into view, a few at a time: the server has to cut each one out of the video. */
class PictureLoader {
    private readonly sources = new Map<Element, () => Promise<Blob>>();
    private readonly queue: HTMLElement[] = [];
    private readonly urls: string[] = [];
    private readonly observer: IntersectionObserver;
    private running = 0;
    private stopped = false;

    constructor(root: HTMLElement) {
        this.observer = new IntersectionObserver(entries => {
            for (const { isIntersecting, target } of entries) {
                if (!isIntersecting) continue;
                this.observer.unobserve(target);
                this.queue.push(target as HTMLElement);
            }

            this.next();
        }, { root, rootMargin: '200px' });
    }

    add(target: HTMLElement, source: () => Promise<Blob>): void {
        this.sources.set(target, source);
        this.observer.observe(target);
    }

    stop(): void {
        this.stopped = true;
        this.observer.disconnect();
        this.urls.forEach(url => URL.revokeObjectURL(url));
    }

    private next(): void {
        while (!this.stopped && this.running < PICTURES_AT_ONCE) {
            const target = this.queue.shift();
            if (!target) return;
            this.running++;
            void this.load(target).finally(() => {
                this.running--;
                this.next();
            });
        }
    }

    private async load(target: HTMLElement): Promise<void> {
        try {
            const picture = await this.sources.get(target)!();
            if (this.stopped) return;
            const url = URL.createObjectURL(picture);
            this.urls.push(url);
            target.style.backgroundImage = `url("${url}")`;
        } catch {
            // The grey placeholder stays.
        }
    }
}
