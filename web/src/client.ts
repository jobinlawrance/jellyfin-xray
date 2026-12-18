// Shows who is in the current scene over Jellyfin's web player, while it is paused or its controls are visible.

interface Person { Id?: string; Name: string; Role?: string }
interface Scene { Start: number; End: number; People: number[] }
interface XRay { People: Person[]; Scenes: Scene[] }
interface ApiClient {
    getUrl(path: string, query?: Record<string, string | number>): string;
    getJSON(url: string): Promise<XRay>;
}

declare global {
    interface Window { ApiClient?: ApiClient }
}

const REFRESH_MS = 250;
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
@media (max-width:40em){.xray{left:.8em;font-size:.85em;width:60vw}}`;

let panel: HTMLElement | undefined;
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

async function load(id: string | undefined): Promise<void> {
    itemId = id;
    data = undefined;
    if (!id || !window.ApiClient) return;
    try {
        const result = await window.ApiClient.getJSON(window.ApiClient.getUrl(`XRay/Items/${id}`));
        // Another title may have started in the meantime.
        if (itemId === id) data = result;
    } catch {
        // Not analysed yet: there is simply nothing to show.
    }
}

function describe(person: Person): HTMLLIElement {
    const row = document.createElement('li');
    const blank = document.createElement('div');
    blank.className = 'xray-blank';
    if (person.Id && window.ApiClient) {
        const picture = document.createElement('img');
        picture.alt = '';
        picture.onerror = () => picture.replaceWith(blank);
        picture.src = window.ApiClient.getUrl(`Items/${person.Id}/Images/Primary`, { fillWidth: 136, fillHeight: 168, quality: 90 });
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

function render(scene: Scene, people: Person[]): void {
    if (!panel) {
        const style = document.createElement('style');
        style.textContent = STYLE;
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
    panel.scrollTop = scrolled;
}

function update(): void {
    const video = document.querySelector<HTMLVideoElement>('.videoPlayerContainer video');
    const id = video ? playingItemId() : undefined;
    if (id !== itemId) void load(id);

    const scene = video ? data?.Scenes.find(s => video.currentTime >= s.Start && video.currentTime < s.End) : undefined;
    if (video && data && scene) {
        if (scene !== shown) render(scene, data.People);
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
export {};
