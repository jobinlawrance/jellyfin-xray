<img src="logo.svg" alt="" width="96">

# Jellyfin X-Ray

Shows which actors are on screen, and when, for movies and TV episodes. Everything is computed locally.

**Status:** early. The plugin analyses films and episodes and shows who is in the current scene in Jellyfin's web player.
Anyone can suggest a fix for a wrong name, and admins approve it. Other apps are listed under [Apps](#apps).

**Names can be wrong or missing.** People are recognised by machine learning, which is not perfect. Faces that are
masked, turned away, dark or small are often missed. See [Fix a wrong name](#fix-a-wrong-name).

Developed largely with AI assistance (Claude), reviewed and tested by the maintainer.

**Testers wanted:** do you run Jellyfin on a machine with an **NVIDIA** or **AMD** graphics card, or on a **Rockchip**
board (RK3588, RK3568)? GitHub's build machines have no GPU, so X-Ray can only be tested on hardware like yours. One script
tests it in a throwaway container, without touching your server, and writes a report to paste back: see
[TESTERS.md](TESTERS.md).


| <img width="361" height="396" alt="image" src="https://github.com/user-attachments/assets/819fa8b7-fd1b-4778-9746-e0f3645dcdbd" /> | <img width="1384" height="744" alt="image" src="https://github.com/user-attachments/assets/ed3f0319-0cfc-48ca-a7da-922c2d9451be" /> |
| --- | --- |

## Apps

| App | Status | Pull request |
|---|---|---|
| Jellyfin in a web browser | Works | Part of this plugin |
| [Litefin](https://github.com/MoazSalem/litefin) (Samsung and LG TVs, Android TV, Fire TV, desktop) | In [2.13.0](https://github.com/MoazSalem/litefin/releases/tag/v2.13.0), but 2.13.0 doesn't find X-Ray on a device that hadn't used it before; the fix is in review. Until it's released: an [unofficial 2.13.0 with the fix](https://github.com/jobinlawrance/litefin/releases/tag/v2.13.0-xray.1) | [#739](https://github.com/MoazSalem/litefin/pull/739), merged; fix [#751](https://github.com/MoazSalem/litefin/pull/751) |
| [Swiftfin](https://github.com/jellyfin/Swiftfin) (iPhone, iPad, Apple TV) | Not planned: Swiftfin [does not support third-party plugins](https://github.com/jellyfin/Swiftfin/issues/2550#issuecomment-8005696535) | None |
| [Wholphin](https://github.com/damontecres/Wholphin) (Android TV) | Built; asking the maintainer first | None yet |
| [Streamyfin](https://github.com/streamyfin/streamyfin) (iPhone, iPad, Apple TV, Android, Android TV) | In review | [#2795](https://github.com/streamyfin/streamyfin/pull/2795) |
| [Moonfin](https://github.com/Moonfin-Client/Moonfin-Core) (Android, Android TV, iPhone, iPad, Apple TV, Mac) | Built; the maintainer asked for mockups and a player button first ([issue #3019](https://github.com/Moonfin-Client/Moonfin-Core/issues/3019)) | None yet |

Every app needs the plugin on your server. Apps that are not listed show nothing yet. [APPS.md](APPS.md) has
screenshots of each app, and links to the forks with the changes, for apps that haven't taken them (yet). To add
X-Ray to another app, see [Use it in your own app](#use-it-in-your-own-app).

## Install the plugin

Needs Jellyfin 12.4 or 10.11.11 (or newer) on Linux (64-bit Intel/AMD or ARM64), Windows (64-bit Intel/AMD) or a Mac
with Apple silicon. ARM64 Linux and Windows are new and recognise faces on the CPU only, see
[Graphics cards](#graphics-cards). On those, the first run downloads the library that runs the face models (7 to 13 MB);
the plugin carries only the one for 64-bit Intel/AMD Linux, to stay small. Jellyfin 12.0 to 12.3 are offered the build
for 10.11 instead, which should work but is not tested there: update Jellyfin to 12.4 to get the one made for 12.

X-Ray needs **two repositories**: one for File Transformation, which it builds on, and its own. Add both under
**Dashboard → Plugins → Repositories**.

1. Add the File Transformation repository and install **File Transformation**. X-Ray uses it to add its panel to the
   web player. This repository does not have X-Ray.

   ```
   https://www.iamparadox.dev/jellyfin/plugins/manifest.json
   ```

2. Add X-Ray's own repository, as a second entry, and install **X-Ray**. Jellyfin 12 lists plugins you have not
   installed under **Available**.

   ```
   https://github.com/jobinlawrance/jellyfin-xray/releases/latest/download/manifest.json
   ```

3. Restart Jellyfin, open **X-Ray** in the dashboard's side menu, choose the libraries to analyse under **Settings** and
   save.
4. Click **Analyse now**, or wait: analysis also runs at 2:00 every night. The same page shows what it is doing and
   which titles are done.

Turning on **trickplay** for a library in Jellyfin gives its titles a rough X-Ray much sooner.

## Turn it off while watching

The X-Ray button (cards with a person on them) in the web player's controls hides the list, and shows it again. Your
choice is remembered for you in that browser; other users and other devices keep their own. Titles without X-Ray have no
button.

## Leave titles out

X-Ray analyses every film and episode in the libraries you choose. To leave some out, such as animated films in a library
that also holds live action, add rules under **Settings → Titles to leave out**, by film or show, tag or genre:

- **Skip:** not analysed.
- **Voice only:** for animation. Left out for now too: X-Ray learns voices from faces (see
  [Voices](#voices-beta)), so a title without faces has none to learn
  ([#11](https://github.com/jobinlawrance/jellyfin-xray/issues/11)).

Genres mostly come from TMDB, so a rule for **Animation** needs no tagging. A tag or genre on a show covers all its
episodes. Titles analysed before a rule applied keep their X-Ray. The **Titles** tab shows which rule covers each one,
and its **Left out** filter lists them all.

## Voices (beta)

Turn on **Use voices** in the **Beta** tab and X-Ray also listens. It learns each actor's voice from the moments when
only their face is on screen, then matches every stretch of speech against those voices. Viewers see:

- people listed while they talk off screen, in a scene they are seen in;
- faces too unclear to recognise named, when the voice heard with them belongs to the person they look most like;
- masks and costumes named after their wearer, when the face looks like nobody in the cast, the same voice is heard
  with it in scene after scene, and that actor's part names two identities ("Peter Parker / Spider-Man"). In
  *Spider-Man: Brand New Day* that named the mask Tom Holland and added 23% to his time on screen.

The audio is read together with the video, from the track in the title's original language when Jellyfin knows it
(Jellyfin 12), else the one the file marks as original or default. Titles analysed before you turned it on are listened
to at the next run: about two minutes for a film on two cores. The first run downloads about 32 MB of models:
[Silero VAD](https://github.com/snakers4/silero-vad) (MIT) finds speech and
[3D-Speaker](https://github.com/modelscope/3D-Speaker)'s CAM++ (Apache 2.0) tells voices apart. Voices never leave
your server.

On Charade it named 72% of the speech. On *Spider-Man: Brand New Day*, checked against closed captions that say who is
speaking, 67% of the speech it named in captioned lines was right; captions name the speaker mostly when they are off
screen or masked, so those are the hard cases. Animation still gets nothing: voices are learned from faces. Please tell us how it does on your titles
in [#11](https://github.com/jobinlawrance/jellyfin-xray/issues/11).

## Updates to X-Ray

Newer versions of X-Ray recognise people better, and titles you have already analysed get that too, without you doing
anything where possible:

- X-Ray keeps what it found in each title (faces and scenes, about 15 MB a film) after analysing it. Improvements to
  how faces are grouped and named then reach those titles at the next run, in seconds.
- It also keeps the frames it looked at (about 75-150 MB a film), so new models reach those titles at the next run too,
  without reading the video again. Frames stay in Jellyfin's data folder and are never shown to anyone.
- Turn off **Keep analysis data** or **Keep frames** under **Settings → Updates** to save the space.
- An improvement that needs the video read again waits for you: the **Overview** tab says what it brings and to how
  many titles, and **Analyse them again** queues them. That happens for titles analysed without kept frames, or when a
  newer version needs other frames than those kept. Titles keep their X-Ray, and their name fixes, until the new result
  is ready.
- If you skip versions, every improvement since a title was analysed is applied in one pass.
- The **Overview** tab also shows what newer versions would improve. For that, X-Ray downloads the list published with
  the latest release from GitHub once a day, sending nothing. Turn off **Show what newer versions improve** to stop it.

## Recognise more people

X-Ray can only name people in Jellyfin's cast list, and Jellyfin keeps just the first 15 for each title. **Raising that
helps most.** In a test on three short film clips, the full cast took the time with a name from 32% to 57%, from 79% to
82%, and left the third at 93%.

1. In the dashboard, open **Plugins**, then **TMDb** and its settings, and raise **Max Cast Members**, for example to 60.
2. Refresh the metadata of your libraries with **Search for missing metadata**, so that titles you already have get the
   longer list. Details you have edited yourself are kept.
3. Click **Analyse now** on the X-Ray page, or wait for the nightly run. Titles that are already analysed get the new names
   in seconds, without reading the video again. Only those analysed by version 0.1.7 or older have to be analysed again:
   delete their `.xray.json` files first.

Jellyfin also keeps only one photo per person. With a free [TMDB API key](https://www.themoviedb.org/settings/api) under
**Settings**, X-Ray fetches a few more of the people it is unsure about. This made almost no difference in the same test, so
it is optional. A key already entered in Jellyfin's TMDb plugin is used automatically. This product uses the TMDB API but is
not endorsed or certified by TMDB.

## Graphics cards

| GPU | Reading the video | Recognising faces |
|---|---|---|
| Intel (Linux) | GPU | GPU |
| AMD (Linux) | GPU (tested on a Radeon RX 6750 XT) | CPU |
| NVIDIA (Linux) | CPU | GPU, new and untested on a real card |
| Apple silicon (Mac) | CPU; the GPU is planned ([#25](https://github.com/jobinlawrance/jellyfin-xray/issues/25)) | GPU and Neural Engine through CoreML: 1.8 times as fast as the CPU on an M1 Pro |
| Rockchip RK3588, RK3568 (Linux) | CPU; the video engine (RKMPP) is planned ([#28](https://github.com/jobinlawrance/jellyfin-xray/issues/28)) | CPU |

X-Ray works without a GPU, only slower. Whatever the GPU can't do runs on the CPU, as does everything on other ARM boards
(such as a Raspberry Pi) and on Windows for now. Apple's GPU needs Jellyfin installed on the Mac itself: Docker on a Mac
has no GPU.

**NVIDIA** needs driver 580 or newer (for CUDA 13) and a card CUDA 13 supports (Turing or newer: GeForce GTX 16 and RTX 20
series onward). The first time, X-Ray downloads ONNX Runtime's CUDA build and NVIDIA's CUDA, cuBLAS and cuDNN libraries from
NuGet and NVIDIA's own packages: about 1.1 GB, 1.8 GB once unpacked in `<data>/xray/models`. In Docker, start Jellyfin
with NVIDIA's container runtime and `compute` among the driver capabilities, for example:

```yaml
services:
  jellyfin:
    image: jellyfin/jellyfin
    runtime: nvidia
    environment:
      - NVIDIA_VISIBLE_DEVICES=all
      - NVIDIA_DRIVER_CAPABILITIES=compute,video,utility
```

If something is missing, Jellyfin's log and the **Copy diagnostics** report say what, and faces are recognised on the
CPU.

On Windows, X-Ray downloads ONNX Runtime (the library that runs the face models) built from Microsoft's source without
telemetry, because Microsoft's own Windows build reports usage to Microsoft as it starts. ARM64 Linux and Macs get
Microsoft's own build, which reports nothing there.

**Help wanted:** GitHub's build machines have no GPU, so graphics cards are tested by volunteers. If you have an NVIDIA,
AMD, Apple silicon or Rockchip machine, see [TESTERS.md](TESTERS.md): one script tests X-Ray on your hardware in a throwaway
container and writes a report to paste back. Pull requests that add face recognition on AMD cards (for example with
MIGraphX), NVIDIA video decoding (NVDEC) or Rockchip video decoding (RKMPP) are very welcome too. Start with `GpuFaceAnalyzer.cs`, `GpuProvider.cs` and
`FfmpegOptions.cs` in `src/XRay.Core`.

## Fix a wrong name

Pause the video and click **Fix names** under the list of people. Each row shows one person found in the title; pick who
it really is. An admin's change applies at once. Anyone else's waits under **Name fixes** on the dashboard's
**X-Ray** page. Fixing one row changes that person's name everywhere in the title, but not in other episodes. Names can
only be fixed once the full analysis is done.

When a video file is replaced, the title is analysed again and the fixes are repeated by recognising the same faces, so a
different cut or audio language does not matter. Fixes that match nobody clearly are listed under **Name fixes**. Titles
analysed by version 0.1.7 or older have to be analysed again before their fixes can be kept: delete the title's
`.xray.json` file and run the analysis.

## Use it in your own app

Other Jellyfin apps can show X-Ray too, usually with a single request. See the
[API guide](https://jobinlawrance.github.io/jellyfin-xray/) and its
[reference](https://jobinlawrance.github.io/jellyfin-xray/reference.html).

## Several versions of a title

If Jellyfin groups several files under one title, such as a 4K copy or another cut, each is analysed by itself and the
player shows the names for the one being played. Fixing a name in one version fixes it in the others too.

## Build it yourself

Run `./package.sh` (needs the .NET 9 and .NET 10 SDKs, Node.js and Python 3) and copy the
`X-Ray_<version>` folder for your server from `dist/` into Jellyfin's `plugins` folder.

Results are saved beside each video as `<name>.xray.json`, or in Jellyfin's data folder if the media is read-only.

## Try it on a file without Jellyfin

Needs the .NET 9 and .NET 10 SDKs and ffmpeg 7 or newer.

1. Make a folder with one portrait per cast member, named after them. A leading number sets billing order:
   `01 Cary Grant.jpg`, `02 Audrey Hepburn.jpg`.
2. Run:

   ```
   dotnet run -c Release --project src/XRay.Cli -- <video> <portraits-folder> <models-folder> <output-folder>
   ```

   The first run downloads about 290 MB of face models into the models folder.
   An Intel GPU is used for video and face recognition when there is one (Linux, with the `intel-media-va-driver` and
   `intel-opencl-icd` drivers that Jellyfin's Docker image already includes). Anything the GPU can't handle falls back
   to the CPU. Add `--cpu` to turn the GPU off.
3. Open `report.html` in the output folder. Each row is one detected person, and every picture in a row should be the
   same face. Grey rows would be hidden from viewers. `xray.json` holds the raw result.

## How it works

1. If Jellyfin has trickplay images for a title (the pictures shown while scrubbing), they give a rough result in under
   a minute. Every title gets this first, and viewers see it until the full result replaces it.
2. The full analysis reads the video once, looking at a frame every two to four seconds. It decodes only keyframes where
   the file has enough of them. A film takes about four minutes on an Intel UHD 730. While anyone is watching something,
   analysis pauses so playback and transcoding keep the server's full power (or slows to about a quarter of full speed,
   under **Settings → Performance**). If Jellyfin restarts, it carries on from where it was.
3. SCRFD finds faces and ArcFace turns each into an identity vector.
4. Faces are grouped across the title. Two faces in one frame are never grouped.
5. Frames that look alike and sit close together are joined into scenes. People are listed from when they appear until
   about 15 seconds after they leave.
6. An episode's intro and recap are left out where Jellyfin knows them, for example from the Intro Skipper plugin. It
   does not matter whether they are found before or after the analysis.
7. Groups are matched to this title's cast only. Side profiles that match no portrait can borrow a name from a group
   they clearly resemble. Anyone else stays unidentified.

## Development

`dotnet test` runs the tests; they need ffmpeg on the path.

The API guide is in `docs/`, which GitHub Pages serves from `main`. When the API changes, update `docs/openapi.yaml` too.

To release, set `BaseVersion` in `Directory.Build.props`, commit, and push a matching tag such as `v0.1.0`. GitHub
then builds both packages and the manifest that Jellyfin reads.

`logo.png` is `logo.svg` drawn at 512 x 512 in the middle of a black 1024 x 576 picture, because Jellyfin needs a bitmap
and crops it to 16:9.

## Contributing

Bug reports, ideas and pull requests are welcome. Please open an issue before starting on a pull request, and say
whether AI tools helped: see [CONTRIBUTING.md](CONTRIBUTING.md). Security problems go through
[SECURITY.md](SECURITY.md), not public issues.

## Licence

Code and logo: GPL-3.0. The InsightFace models are, in InsightFace's words, "available for non-commercial research purposes only" ([licence](https://github.com/deepinsight/insightface#license)), and are downloaded, not included.
