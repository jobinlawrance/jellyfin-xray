# X-Ray in Jellyfin apps

The plugin works out of the box in Jellyfin's web player. Other apps need code of their own to show who is on
screen. That code has been written for several of them, and offered to each app's maintainers by pull request.

Each app below says whether its maintainers took the change. For apps that didn't, or haven't yet, the work stays in a
fork, which you can build and use yourself.

Every app needs the plugin on your server. Without it, these apps behave exactly as before.

| App | Platforms | Status | Pull request | Fork |
|---|---|---|---|---|
| [Jellyfin web](#jellyfin-web) | Any browser | Works | Part of this plugin | — |
| [Litefin](#litefin) | Samsung and LG TVs, Android TV, Fire TV, desktop | Merged, coming in the next release after 2.12.0 | [#739](https://github.com/MoazSalem/litefin/pull/739) | [`xray`](https://github.com/jobinlawrance/litefin/tree/xray) |
| [Streamyfin](#streamyfin) | iPhone, iPad, Apple TV, Android, Android TV | In review | [#2795](https://github.com/streamyfin/streamyfin/pull/2795) | [`feat/xray`](https://github.com/jobinlawrance/streamyfin/tree/feat/xray) |
| [Wholphin](#wholphin) | Android TV | Asking the maintainer first | — | [`xray`](https://github.com/jobinlawrance/wholphin/tree/xray) |
| [Swiftfin](#swiftfin) | iPhone, iPad, Apple TV | Won't be merged | — | [`xray`](https://github.com/jobinlawrance/Swiftfin/tree/xray) |

Builds from a fork are unofficial: their app's maintainers don't support them. They're based on the app as it was when
the work was done, and may fall behind it.

## Jellyfin web

**Status:** works. The overlay is part of the plugin, so nothing else needs installing.

The panel shows at the top right of the web player whenever the controls are visible or playback is paused.

<!-- Screenshot -->

## Litefin

[Litefin](https://github.com/MoazSalem/litefin) runs on Samsung (Tizen) and LG (webOS) TVs, Android TV, Fire TV,
desktop and the web.

**Status:** merged on 21 December 2026 in [#739](https://github.com/MoazSalem/litefin/pull/739). It's in Litefin's
`development` branch and should ship in the next release after 2.12.0. Once it does, the official app is all you need.

<img width="1920" height="1080" alt="image" src="https://github.com/user-attachments/assets/4c4b9c06-2043-48ba-ae62-383bb051e83b" />


**How it looks:**
- A list of the people in the scene at the top right of the player.
- An X-Ray button in the player's controls turns it on and off.
- On a TV, the list can be browsed with the remote.

**Fork:** [jobinlawrance/litefin, branch `xray`](https://github.com/jobinlawrance/litefin/tree/xray), the merged pull
request. Until Litefin's next release, you can build that branch yourself.

<!-- Screenshots: Samsung TV, desktop, phone -->

## Streamyfin

[Streamyfin](https://github.com/streamyfin/streamyfin) is a Jellyfin client for iPhone, iPad, Apple TV, Android phones
and tablets, and Android TV.

**Status:** in review as [#2795](https://github.com/streamyfin/streamyfin/pull/2795). Streamyfin's automated review
findings have been fixed. It's waiting for a maintainer.

**How it looks:**
- **Where to turn it on:** "In scene" in the player's **⋯** menu, in every player. Streamyfin has a native player on
  iOS, tvOS and Android, and a JavaScript player on Android phones and Android TV. The Android TV JavaScript player has
  a people button in its controls row instead.
- **Where it shows:** a panel at the top right lists each person in the scene with headshot, name and character. It
  shows while the controls are visible or playback is paused.
- **Sizes:** phones, tablets and TVs each get their own sizes.

**Fork:** [jobinlawrance/streamyfin, branch `feat/xray`](https://github.com/jobinlawrance/streamyfin/tree/feat/xray).

To build it, install [bun](https://bun.sh) and run:

```
git clone -b feat/xray https://github.com/jobinlawrance/streamyfin.git
cd streamyfin
bun install
bun run prebuild && bun run ios        # iPhone or iPad; needs a Mac with Xcode
bun run prebuild:tv && bun run ios:tv  # Apple TV
bun run prebuild && bun run android    # Android phone or tablet
bun run prebuild:tv && bun run android:tv
```

Stop the bundler before switching between phone and TV builds.

### Screenshot

#### Google TV 

<img width="3840" height="2160" alt="Screenshot_1798057727" src="https://github.com/user-attachments/assets/76ae6146-bec1-4262-9956-905205cf42f1" />

#### Android

| <img width="2424" height="1080" alt="Screenshot_1798056965" src="https://github.com/user-attachments/assets/0af3e2f4-016d-438d-a6f8-2c5fb050d9f7" /> | <img width="1080" height="2424" alt="Screenshot_1798056906" src="https://github.com/user-attachments/assets/644fba79-be4e-41b1-9f74-85901997c1a1" /> | 
| --- | --- | 

#### iPhone

| <img width="2622" height="1206" alt="Screenshot iPhone 17 23-12-2026 at 8 39 25 PM" src="https://github.com/user-attachments/assets/66c84aef-99bc-408e-a27c-0b09a89603b5" /> | <img width="1206" height="2622" alt="Screenshot iPhone 17 23-12-2026 at 8 38 33 PM" src="https://github.com/user-attachments/assets/3f6bbb88-a6cd-41cc-8491-60a0989d1463" /> |
| --- | --- | 

#### tvOS

<img width="3840" height="2160" alt="Screenshot Apple TV 4K (4th generation) 23-12-2026 at 7 42 29 PM" src="https://github.com/user-attachments/assets/3ff6bdc3-c138-4f5f-a6d5-b93198377c67" />

#### iPad

<img width="2351" height="1762" alt="IMG_0527_optimized_8500" src="https://github.com/user-attachments/assets/39b1aa79-b8a4-4475-a41f-f4a8e7f1f5f1" />


## Wholphin

[Wholphin](https://github.com/damontecres/Wholphin) is a Jellyfin client for Android TV.

**Status:** not offered yet. Wholphin hasn't yet added code for a third-party server plugin, so its maintainer is being
asked first whether they want this.

**How it looks:** an **In Scene** row in the playback overlay, between the controls and Chapters. It holds a card for
each person in the scene, with headshot, name and character, and updates as the scene changes. Press Down during
playback to reach it.

**Fork:** [jobinlawrance/wholphin, branch `xray`](https://github.com/jobinlawrance/wholphin/tree/xray).

To build it, use [Android Studio](https://developer.android.com/studio) or the command line:

```
git clone -b xray https://github.com/jobinlawrance/wholphin.git
cd wholphin
git fetch --tags https://github.com/damontecres/Wholphin.git   # the build reads its version from Wholphin's tags
./gradlew assembleDefaultDebug
```

The APKs land in `app/build/outputs/apk/default/debug/`: one per processor type, plus a universal one that runs on
any device. It's a debug build, so it installs alongside the official app rather than replacing it.

<!-- Screenshot: Google TV -->

<img width="3840" height="2160" alt="Screenshot_1798105234" src="https://github.com/user-attachments/assets/a2f11577-b195-430f-8630-312760a469b6" />

## Swiftfin

[Swiftfin](https://github.com/jellyfin/Swiftfin) is Jellyfin's official app for iPhone, iPad and Apple TV.

**Status:** won't be merged. Swiftfin [doesn't support third-party
plugins](https://github.com/jellyfin/Swiftfin/issues/2550#issuecomment-8005696535). It would support X-Ray only as
an official Jellyfin plugin or as part of the server.

**How it looks:** an **In scene** tab next to Info, Chapters and Queue in the player. It lists who is on screen, with
headshot, name and role, in Swiftfin's own style.

**Fork:** [jobinlawrance/Swiftfin, branch `xray`](https://github.com/jobinlawrance/Swiftfin/tree/xray). It works on
iPhone, iPad and Apple TV.

To build it you need a Mac with Xcode 27.1:
1. Clone the branch: `git clone -b xray https://github.com/jobinlawrance/Swiftfin.git`
2. Open `Swiftfin.xcodeproj`.
3. Pick the **Swiftfin** scheme for iPhone or iPad, or **Swiftfin tvOS** for Apple TV, then press Run.
4. To install on your own device, choose your Apple ID as the Team under the target's Signing & Capabilities. With a
   free Apple ID the app runs for 7 days before it needs reinstalling.

### Screenshots

#### tvOS

| <img width="3840" height="2160" alt="Screenshot Apple TV 4K (4th generation) 22-12-2026 at 7 23 00 PM" src="https://github.com/user-attachments/assets/81aea533-0239-4597-a4e8-0886004df9a8" /> | <img width="3840" height="2160" alt="Screenshot Apple TV 4K (4th generation) 22-12-2026 at 7 24 08 PM" src="https://github.com/user-attachments/assets/49081941-53ae-4f90-83d1-59acb020908b" /> |
| --- | --- | 

#### iphone (simulator)

| <img width="2622" height="1206" alt="Screenshot iPhone 17 23-12-2026 at 4 12 47 PM" src="https://github.com/user-attachments/assets/d118da36-869e-4bf1-af93-a4f42350b420" /> | <img width="1206" height="2622" alt="Screenshot iPhone 17 23-12-2026 at 4 12 21 PM" src="https://github.com/user-attachments/assets/a77811c0-d35d-4bdf-b95d-351ded4627d7" /> | 
| --- | --- | 

#### iPad

<img width="1366" height="1024" alt="IMG_0523" src="https://github.com/user-attachments/assets/7253384a-69af-4346-8930-e9dde45940c8" /> 

## Adding X-Ray to another app

The plugin has a small JSON API: one request per video, which returns the cast and the scenes. See the
[API guide](https://jobinlawrance.github.io/jellyfin-xray/).
