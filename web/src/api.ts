// What the overlay uses of Jellyfin's own client, and the plugin's addresses.

export interface Person { Id?: string; Name: string; Role?: string }
export interface Scene { Start: number; End: number; People: number[] }
export interface XRay { Preview: boolean; People: Person[]; Scenes: Scene[] }

/** Everyone the analysis took to be one person. A missing Person means viewers see no name. */
export interface FaceGroup {
    Id: number;
    Person?: number | null;
    Suggested: boolean;
    SuggestedPerson?: number | null;
    Pictures: number;
    Appearances: [number, number][];
}

export interface Faces { Version: string; AppliesAtOnce: boolean; People: Person[]; Faces: FaceGroup[] }

interface ApiClient {
    getUrl(path: string, query?: Record<string, string | number>): string;
    getJSON(url: string): Promise<unknown>;
    ajax(request: { type: string; url: string; data?: string; contentType?: string }): Promise<Response>;
}

declare global {
    interface Window { ApiClient?: ApiClient }
}

function client(): ApiClient {
    if (!window.ApiClient) throw new Error('Not signed in');
    return window.ApiClient;
}

/** Id is the version being played; Known is false until the player has told the server which one that is. */
export async function getPlaying(itemId: string): Promise<{ Id: string; Known: boolean }> {
    return await client().getJSON(client().getUrl(`XRay/Items/${itemId}/Playing`)) as { Id: string; Known: boolean };
}

export async function getXRay(itemId: string): Promise<XRay> {
    return await client().getJSON(client().getUrl(`XRay/Items/${itemId}`)) as XRay;
}

export async function getFaces(itemId: string): Promise<Faces> {
    return await client().getJSON(client().getUrl(`XRay/Items/${itemId}/Faces`)) as Faces;
}

/** Needs the sign-in header, so it cannot simply be the address of an image. */
export async function getPicture(itemId: string, version: string, face: number, index: number): Promise<Blob> {
    const url = client().getUrl(`XRay/Items/${itemId}/Faces/${face}/Pictures/${index}`, { version });
    return (await client().ajax({ type: 'GET', url })).blob();
}

/** Rejects with the response if the server refuses; 409 means the title has been analysed again. */
export async function setName(itemId: string, version: string, face: number, person: number | null): Promise<void> {
    await client().ajax({
        type: 'POST',
        url: client().getUrl(`XRay/Items/${itemId}/Faces/${face}/Name`),
        data: JSON.stringify({ Version: version, Person: person }),
        contentType: 'application/json'
    });
}

export function portraitUrl(person: Person): string | undefined {
    return person.Id && window.ApiClient?.getUrl(`Items/${person.Id}/Images/Primary`, { fillWidth: 136, fillHeight: 168, quality: 90 });
}
