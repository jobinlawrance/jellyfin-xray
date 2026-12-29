# Jellyfin X-Ray plugin

Prime Video–style X-Ray for Jellyfin: shows which actors are on screen and when, for movies and TV episodes, computed locally on the Jellyfin server.

Design whiteboard (source of the decisions below): https://claude.ai/artifact/AfTaQboeKBR7Ftyxn3rkbP

## Tech stack

- **Plugin (required C#):** class library targeting **Jellyfin 12 (`net10.0`, built against 12.4) and 10.11 (`net9.0`)**, one build each, referencing `Jellyfin.Controller` / `Jellyfin.Model` NuGet packages.
  - Scheduled tasks, plugin configuration, API controllers.
  - Cast data via `ILibraryManager.GetPeople(item)`.
  - Frames via Jellyfin's bundled ffmpeg (run as a process). With HW decode, scale on the GPU too: copying full-size frames back is slower than software decoding.
  - Inference via `Microsoft.ML.OnnxRuntime`: in-process on the CPU, in a separate program (`xray-gpu`, `src/XRay.GpuWorker`) on the GPU. **Use the GPU when a usable one is found, otherwise fall back to the CPU.**
  - GPU support is part of the plugin. Intel works today (VAAPI + OpenVINO execution provider; Jellyfin's Docker image already has the driver). The OpenVINO library (~130 MB) is **downloaded on first use**, not bundled. It is skipped when no GPU is Intel's (checked through `/sys/class/drm`; any GPU counts, not just the decoding one). NVIDIA recognises faces with ONNX Runtime's CUDA build (`Microsoft.ML.OnnxRuntime.Gpu.Linux`, CUDA 13.0, driver 580+), which `xray-gpu` loads from a downloaded folder in place of the bundled CPU build, with NVIDIA's libraries from their PyPI wheels on `LD_LIBRARY_PATH` (`CudaStore`, ~1.1 GB, pinned by checksum; detection in `NvidiaGpus`, without loading NVIDIA's libraries). No NVIDIA plugin execution provider existed for 1.32 (checked December 2026). Keep its version equal to the managed ONNX Runtime. AMD recognises faces on the CPU; its fallback was only tested with a faked make, never on a real card.
  - **Never load GPU libraries into Jellyfin itself.** Its Docker image preloads jemalloc, which Intel's driver crashes with (`free(): invalid size`), taking the server down. `xray-gpu` starts without `LD_PRELOAD` and falls back to the CPU if it fails. Test GPU changes in the real Docker image. **Except CoreML on Macs** (decided December 2026): ONNX Runtime's Mac library already links CoreML and Metal into Jellyfin, there is no jemalloc there, and its failures were catchable, so it runs in-process with a CPU fallback.
  - ONNX Runtime sends telemetry to Microsoft by default; `OnnxFaceAnalyzer` turns it off before the library loads. Recheck when upgrading it.
  - Windows: Microsoft's library reports through Windows' event tracing as it starts, before anything can stop it, so X-Ray uses ONNX Runtime built from source with `--no_telemetry` (`onnxruntime-windows.yml`; its files are attached to the pre-release `onnxruntime-win-<version>`, which must never be marked latest; checksums in `onnxruntime-windows.sha256`). Rebuild it with every ONNX Runtime upgrade. Windows is CPU-only for now.
  - **Platforms:** the plugin is architecture-neutral and the zip carries ONNX Runtime only for Linux x64 (`runtimes/linux-x64/native`, found by ONNX Runtime's own resolver). ARM64 Linux, Macs (Apple silicon) and Windows download theirs on first use (`OnnxRuntimeStore`, ~7-13 MB, checksums in the code) from the pre-release `onnxruntime-<version>`, made by `tools/onnxruntime-release.sh` (never latest; rerun with every upgrade). Nothing may load ONNX Runtime before the analysis starts, or those servers would fail before the download. `platform-test.yml` and `windows-test.yml` test them on GitHub's runners. Macs recognise faces on Apple's GPU and Neural Engine through CoreML (#25), which ONNX Runtime's macOS build includes: 1.8 times as fast as the CPU on an M1 Pro, same names; all compute units took the same time. SCRFD must get 640×640 frames there (`ScrfdDetector.Square`): the model declares square output shapes, and CoreML holds it to them.
  - Images via SkiaSharp (already shipped with Jellyfin).
  - Clustering (agglomerative or Chinese Whispers) and Hungarian assignment hand-written; no ML framework.
- **Web UI (TypeScript):** overlay and correction page bundled with esbuild/Vite, embedded in the plugin DLL, injected into jellyfin-web via the File Transformation / JavaScript Injector plugin.
- **Remote workers (accepted, #27, after voice matching):** for a GPU in a different machine from Jellyfin, a frequent setup (NAS, mini PC, Docker on a Mac). A worker program sharing the pipeline class library, like `xray-gpu` over the network, with **its own API** (not Immich-compatible). First version kept small: shared media folders with path translation, a token from the dashboard, the server's CPU as fallback.
- **v2 central database:** separate service, Go + Postgres (pgx). Not part of v1.

Suggested solution layout: `XRay.Core` (pipeline, shared), `Jellyfin.Plugin.XRay` (plugin), `web/` (TypeScript overlay + correction page).

## Pipeline (per movie or episode, scheduled task)

1. **Quick pass over every title first:** a rough result from the trickplay images Jellyfin already has (320 px, every 10 s; under a minute a film). Marked `preview` in the JSON, shown to viewers, replaced by step 2.
2. **Full pass, reading the video once:** only keyframes are decoded when they are at most 4 s apart on average; otherwise everything is decoded and a frame taken every 2 s. Do not go back to finding every shot first: it took 3-4 times as long for nearly the same result. Do not raise the 4 s limit either: some files have a keyframe exactly every 5 s wherever the cuts are, and using only those listed people for 15% less time on a full film. What was seen is logged in `<data>/xray/progress` so a restart carries on.
3. Detect + embed faces: InsightFace SCRFD + ArcFace (`buffalo_l`), ONNX. Their licence ("non-commercial research purposes only") is accepted, as Immich does with the same models (#32). Models are **downloaded on first run**, not bundled.
4. Cluster faces across the title; scenes come from how alike nearby frames look.
5. **Label clusters against this title's cast only** (closed set, not open celebrity recognition). Billing order as prior; Hungarian assignment.
6. Corrections: **any user can suggest, admins approve**; one fix relabels a whole cluster. Approved fixes are written into the X-Ray JSON (`corrected`), waiting ones are in `<data>/xray/suggestions.json`. Only full results can be fixed, since cluster numbers change with every analysis. Fixes are also kept in `<data>/xray/fixes.json` by TMDB ID, with a face signature (the cluster's average ArcFace vector, also saved in the JSON), and repeated whenever the title is analysed again. Signatures must match at 0.7 or more: between two copies of a full film that placed 95 of 102 larger clusters and none wrongly, while 0.6 made mistakes. Fixes that match nobody are shown to admins.
7. Write X-Ray JSON: segments → TMDB person IDs.

### Cast and reference images

- **Jellyfin first:** cast, roles, billing order, TMDB person IDs, one primary headshot per person, episode guest stars.
- **TMDB fallback:** only for what Jellyfin lacks, i.e. extra portraits (`/person/{id}/images`), fetched only for low-confidence clusters in the full pass, then cached for 150 days in `<data>/xray/portraits`. Tagged stills (`/person/{id}/tagged_images`) are not used: they often show several people. Measured on three clips (3 to 10 minutes): almost no gain (4 s more of 879 named on one, none on the others) and no wrong names.
- **Cast length matters far more:** Jellyfin's TMDb plugin keeps 15 people by default (`MaxCastMembers`). After raising it, "Search for missing metadata" is enough to add the rest (tested on 10.11 and 12). The full cast raised the named time on the same clips from 32% to 57%, 79% to 82% and 93% to 93%, with one photo each. Actors from other films added to the cast as decoys were never named. When the cast of an analysed title grows, the next run names its saved faces again (`XRayPipeline.RenameAsync`) without reading the video, keeping fixes and suggestions; on those clips the result was the same as a fresh analysis. Results from 0.1.7 or older have no signatures and cannot be updated this way. The dashboard tells admins when the limit is 15 or less.
- **TMDB key:** reuse a key the admin entered in the TMDb plugin if that plugin is installed; otherwise ask during plugin setup. Do **not** borrow Jellyfin's compiled-in TMDB key.

## v1 scope and behaviour

- Movies **and** TV. TV: match each episode against series regulars + that episode's guest stars; skip intro/recap segments (e.g. from Intro Skipper), read from Jellyfin's media segments both when analysing and when showing names, as they are often found later.
- Libraries are opted in by admins (they exclude animation, documentaries, home videos, etc.). No genre auto-skip: titles are left out only by rules the admin adds (Skip or Voice only, by film or show, tag or genre, a show's rules covering its episodes; `TitleRules`, #21). Voice only still skips the title: voices are learned from faces, so a title without faces has none to learn.
- Backfill order: **newly added first, then recently watched / in progress**.
- **Give way** while anyone is streaming or transcoding: pause by default, or slow to about a quarter of full speed (`WatchingThrottle`, setting `WhileWatching`, #30). Paused playback doesn't count. Work on a remote worker (#27) won't need to pause.
- Store results **next to the media**; fall back to the plugin data folder if the media is read-only (warn the admin).
- **Updates reach analysed titles** (`Improvements`, `src/XRay.Core/Models/improvements.json`): each improvement that changes results gets an entry with a rising level and what it needs (Names, Faces, Voices, Video). Results record the level of their faces and, separately, of their voices; each run applies everything since in one pass, the costliest need deciding. The progress log (faces, boxes and scene looks per frame, ~15 MB a film) is **kept after analysis** by default (`KeepAnalysisData`), so Faces improvements regroup from it without the video. **Frames are kept too, by default** (`KeepFrames`, decided December 2026): WebP at the analysis width (1280 px), one file per title (`FrameStore`, `<progress>.frames`), ~75-150 MB a film (Spider-Man: 22 KB a frame), so Frames improvements (new models) run on them without reading the video (`RedetectAsync`). **Kept frames stay in the data folder and are never served by any endpoint or shown to any client.** Video improvements (other frames or another size than kept), and titles without kept frames, wait for the admin's "Analyse them again" (`ApprovedLevel`). A change to models must change `WatchLog`'s format, and one that kept frames can't serve must change `FrameStore`'s. Each release attaches improvements.json; the dashboard reads the latest once a day (`ImprovementFeed`, setting `CheckForImprovements`) to say what updating would bring. **Add an entry with every change that would improve existing results.**
- File replaced or multiple versions: **analyse again and carry fixes over by face**. Not by audio fingerprint: the new file may have another audio language or cut.
- **Versions of one title** (`TitleVersions.cs`): each file is analysed. Only the main one is sure to have the cast and episode number, so always read those through `MainVersionOf`. The web player's page names only the title, so the overlay asks the server which file the session plays.
- **List everyone in the current scene**, as close to Prime Video as possible, not just the faces visible at that instant: from when they appear, through short cutaways (45 s), until about 15 s after they leave. Not for the whole scene: scenes run to minutes, so names lingered long after people left.
- **Voices (beta, #11)**, behind the admin setting `UseVoices` (Beta tab, off by default). Each named person's voice is learned from the speech heard while theirs is the only face on screen, named or not (enrolment; clustering voices split and merged them), then all speech is matched against those voices. Fingerprints are **not** centred on the title's average: the lead speaks most, so that removed their own voice (Holland recognised in 6% of his lines, 28% without). Charade 72% named. **Measure precision against closed captions** that name speakers (SDH/CC `.srt`, e.g. "SPIDER-MAN:"), not agreement between the film's halves, which said 99-100% while captions showed 45%. Spider-Man: Brand New Day: 67% right on captioned lines. Silero VAD (MIT, pinned by commit) + 3D-Speaker CAM++ (Apache 2.0), downloaded on first use. The audio is a second output of the full pass's ffmpeg run, kept in parts beside the progress log; titles done earlier get an audio-only pass. Voices are learned from the saved faces after kept fixes, and dropped when a fix is approved or the cast grows, to be learned again. Viewers get them through the server's scene list: speech only counts in a scene the person is also seen in, and an unrecognised face is named by voice only when it also looks most like that person (0.3 or more): without that, half the faces named by voice on Charade were listeners or a photograph. **Costumes** (a face like nobody, below 0.3) are named after a wearer whose part names two identities ("Peter Parker / Spider-Man"), whose voice leads in at least 3 of the scenes it is seen in and twice as many as anyone else's with two identities (others are mostly whoever talks to the mask; ties lead nowhere), and whose own face shares the screen with it at most 10% of its time. Count scenes, not seconds: with the mask on screen we often hear whoever talks to it (Holland led Pugh 28 s to 17 s, but 7 scenes to 2). The last rule kept out blurred background faces (22% beside Holland). Spider-Man's mask was named Holland, nothing else; Charade and Night got no costumes.
- **Cast only**: nothing else, such as music or trivia, in v1.
- Unmatched / low-confidence faces are **hidden** from viewers.
- Per-item JSON exposed via a plugin API controller. Other apps build on it, so avoid breaking it. `docs/` is the public API guide (GitHub Pages); `docs/openapi.yaml` is written by hand and must be updated with the controllers.
- **Apps:** the web overlay is part of the plugin. Support in Litefin (Samsung TV), Wholphin (Android TV) and Streamyfin (phones, tablets, Apple TV, Android TV), the apps the maintainer uses, is developed in forks on their GitHub and offered by pull request. Swiftfin declined (December 2026): it does not support third-party plugins, only official ones or server features; its working branch stays in the fork. Keep the table under "Apps" in the README up to date with each one's status and pull request.
- Do not add chapters or subtitle tracks for viewers, and never touch existing chapters or subtitles. A generated subtitle track is allowed **only as a development/debug aid**.
- Other native clients (the official Android TV app, Infuse) get nothing in v1, which is accepted. Fladder was tried and dropped (pull request closed, December 2026).

## Contributions

- Process in `CONTRIBUTING.md`: an issue with the `accepted` label before a pull request (small fixes excepted), AI help disclosed in the template. `pull-request.yml` checks the description on `pull_request_target`, so it must never check out or run pull request code.
- CI (`ci.yml`, `codeql.yml`) waits for the maintainer to approve runs from external contributors (repository setting). CodeRabbit reviews every pull request, guided by `.coderabbit.yaml`.
- Dependabot leaves Jellyfin and ONNX Runtime packages alone: they're upgraded by hand, with the Windows and CUDA builds.
- Hardware we can't test on GitHub (NVIDIA, AMD, Apple silicon GPUs, Rockchip, real ARM64 boards, Windows GPUs) is tested by volunteers listed in `TESTERS.md`, with `tools/hardware-test.sh` (a throwaway Jellyfin container running `tests/server/end_to_end.py --gpu`). Self-hosted runners only by invitation later: on a public personal repository any workflow can target them, so only a hand-started or release-started workflow, never pull requests, on single-use isolated runners.

## Distribution and licence

- Code licence: **GPL-3.0**.
- Ship from our own plugin repository manifest. The official catalog is built from plugins in Jellyfin's own GitHub organisation, and no way to submit others was found (checked December 2026).
- awesome-jellyfin lists community plugins by pull request, for projects at least 4 weeks old. Jellyfin's community rules want projects written mainly by AI marked as such, and no AI-written issues, pull requests or posts.

## Still open

- Overlay behaviour is decided: shown on pause and whenever the player controls are visible.
- v2: brand name (separate from RavenCloak, hosted independently), server authentication, how the database is seeded.

## v2 notes (not now)

- Selecting a person in the list shows more about them from TMDB, as Prime Video does. In Litefin the list can already be browsed with the remote; OK on a person does nothing yet.
- **Masked characters** (Spider-Man, Iron Man, Batman): face recognition cannot link them to the actor, but TMDB's cast gives the character's name. Masks that talk are named by voice already (see Voices above). For the rest, ideas in the order to try them:
  1. An image-text model (CLIP or similar, ONNX) scores people without a usable face against this title's character names ("Spider-Man"). It may already know famous characters, so no reference pictures are needed.
  2. Follow a costume through the title: when the mask comes off in one shot, the face names the costume everywhere else.
  3. Reference pictures of characters, if 1 is too weak. Check what TheTVDB, Comic Vine and Wikidata offer, and their licences.
  4. Let people name a masked character once, kept like other fixes.
  Watch for several actors with the same character in one film, and for toys, posters and statues. Stay closed-set, and hide low-confidence matches as with faces.
- Key on TMDB ID + duration; align timestamps with shot signatures, or Chromaprint where the audio language is the same.
- Upload metadata only: `{tmdb_id, segment, person_id, confidence}`. Never face images or embeddings.
- Trust via submission counts, agreement voting, admin-corrected entries weighted higher.
