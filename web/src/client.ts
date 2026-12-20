// Shows who is in the current scene over Jellyfin's web player, while it is paused or its controls are visible.

import { type Person, type Scene, type XRay, getPlaying, getXRay, portraitUrl } from './api';
import { FIX_STYLE, closeFix, openFix } from './fix';

const REFRESH_MS = 250;
const VERSION_RETRY_MS = 1000;
const VERSION_TRIES = 15;
const STYLE = `
.xray{position:fixed;z-index:1100;top:5.5em;left:2em;width:min(21em,40vw);max-height:calc(100vh - 15em);overflow-y:auto;
 color:#fff;opacity:0;visibility:hidden;transition:opacity .2s,visibility .2s;text-shadow:0 1px 3px #000;scrollbar-width:thin}
.xray.xray-visible{opacity:1;visibility:visible}
.xray h2{margin:0 0 .6em;font-size:1.1em;font-weight:600}
.xray ul{list-style:none;margin:0;padding:0}
.xray li{display:flex;align-items:center;gap:.8em;padding:.35em;margin-bottom:.35em;background:rgba(0,0,0,.55);border-radius:.4em}
.xray img,.xray .xray-blank{width:3.4em;height:4.2em;object-fit:cover;border-radius:.3em;background:#333;flex:none}
.xray strong,.xray span{display:block;overflow-wrap:anywhere}
.xray strong{font-weight:600}
.xray span{opacity:.75;font-size:.9em}
.xray button{font:inherit;font-size:.9em;color:#fff;background:rgba(0,0,0,.55);border:1px solid rgba(255,255,255,.4);border-radius:.4em;padding:.45em .9em;cursor:pointer}
@media (max-width:40em){.xray{left:.8em;font-size:.85em;width:60vw}}`;

let panel: HTMLElement | undefined;
/** What is being played. The same title with another address may be another version of it. */
let playing: { titleId: string; address: string } | undefined;
/** The version being played, once its X-Ray data has been found. */
let itemId: string | undefined;
let data: XRay | undefined;
let shown: Scene | undefined;

/** The player's controls. Jellyfin keeps the pages of titles played earlier, hidden, so only the current one counts. */
function currentControls(): HTMLElement | null {
    return document.querySelector<HTMLElement>('.page:not(.hide) .videoOsdBottom');
}

/** The player's favourite button is the one place the page names the title being played. */
function playingItemId(): string | undefined {
    return currentControls()?.querySelector<HTMLElement>('.btnUserRating[data-id]')?.dataset.id;
}

/** Gives the title itself if the player never says which version it plays. */
async function findVersion(titleId: string, isCurrent: () => boolean): Promise<string> {
    for (let i = 0; i < VERSION_TRIES && isCurrent(); i++) {
        const version = await getPlaying(titleId);
        if (version.Known) return version.Id;
        await new Promise(resolve => setTimeout(resolve, VERSION_RETRY_MS));
    }
    return titleId;
}

async function start(now: typeof playing): Promise<void> {
    playing = now;
    itemId = undefined;
    data = undefined;
    closeFix();
    if (!now) return;
    try {
        const id = await findVersion(now.titleId, () => playing === now);
        // Something else may have started in the meantime.
        if (playing !== now) return;
        itemId = id;
        await load(id);
    } catch {
        // Not a title the server knows: there is simply nothing to show.
    }
}

async function load(id: string): Promise<void> {
    try {
        const result = await getXRay(id);
        if (itemId === id) data = result;
    } catch {
        // Not analysed yet.
    }
}

/** Pauses first, so that the people being fixed stay on screen. */
function fix(): void {
    const video = document.querySelector<HTMLVideoElement>('.videoPlayerContainer video');
    if (!video || !itemId) return;
    const id = itemId;
    video.pause();
    void openFix(id, video.currentTime, () => { if (itemId === id) void load(id); });
}

function describe(person: Person): HTMLLIElement {
    const row = document.createElement('li');
    const blank = document.createElement('div');
    blank.className = 'xray-blank';
    const portrait = portraitUrl(person);
    if (portrait) {
        const picture = document.createElement('img');
        picture.alt = '';
        picture.onerror = () => picture.replaceWith(blank);
        picture.src = portrait;
        row.append(picture);
    } else {
        row.append(blank);
    }

    const text = document.createElement('div');
    const name = document.createElement('strong');
    name.textContent = person.Name;
    text.append(name);
    if (person.Role) {
        const role = document.createElement('span');
        role.textContent = person.Role;
        text.append(role);
    }

    row.append(text);
    return row;
}

function render(scene: Scene, { People: people, Preview: preview }: XRay): void {
    if (!panel) {
        const style = document.createElement('style');
        style.textContent = STYLE + FIX_STYLE;
        document.head.append(style);
        panel = document.createElement('aside');
        panel.className = 'xray';
        panel.setAttribute('aria-label', 'X-Ray: in this scene');
        // Otherwise the player would treat a click here as pause or play.
        for (const type of ['click', 'dblclick', 'pointerdown', 'wheel']) panel.addEventListener(type, event => event.stopPropagation());
    }

    const heading = document.createElement('h2');
    heading.textContent = 'In this scene';
    const list = document.createElement('ul');
    list.append(...scene.People.flatMap(index => people[index] ?? []).map(describe));
    // The list now changes within a scene, so leave it where the viewer scrolled to.
    const scrolled = panel.scrollTop;
    panel.replaceChildren(heading, list);
    if (!preview) {
        const button = document.createElement('button');
        button.type = 'button';
        button.textContent = 'Fix names';
        button.addEventListener('click', fix);
        panel.append(button);
    }

    panel.scrollTop = scrolled;
}

function update(): void {
    const video = document.querySelector<HTMLVideoElement>('.videoPlayerContainer video');
    const id = video ? playingItemId() : undefined;
    const address = video?.currentSrc ?? '';
    if (id !== playing?.titleId || (id && address !== playing?.address)) void start(id ? { titleId: id, address } : undefined);

    const scene = video ? data?.Scenes.find(s => video.currentTime >= s.Start && video.currentTime < s.End) : undefined;
    if (video && data && scene) {
        if (scene !== shown) render(scene, data);
        shown = scene;
        // Only what is inside the full-screen element can be seen.
        const host = document.fullscreenElement ?? document.body;
        if (panel && panel.parentElement !== host) host.append(panel);
        const controls = currentControls();
        const visible = video.paused || (controls !== null && !controls.classList.contains('videoOsdBottom-hidden'));
        panel?.classList.toggle('xray-visible', visible);
    } else {
        shown = undefined;
        panel?.remove();
    }
}

setInterval(update, REFRESH_MS);
