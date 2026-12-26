<img src="logo.svg" alt="" width="96">

# Jellyfin X-Ray

Shows which actors are on screen, and when, for movies and TV episodes. Everything is computed locally.

**Status:** early. The plugin analyses films and episodes and shows who is in the current scene in Jellyfin's web player.
Anyone can suggest a fix for a wrong name, and admins approve it. Other apps are listed under [Apps](#apps).

**Names can be wrong or missing.** People are recognised by machine learning, which is not perfect. Faces that are
masked, turned away, dark or small are often missed. See [Fix a wrong name](#fix-a-wrong-name).

Developed largely with AI assistance (Claude), reviewed and tested by the maintainer.


| <img width="361" height="396" alt="image" src="https://github.com/user-attachments/assets/819fa8b7-fd1b-4778-9746-e0f3645dcdbd" /> | <img width="1384" height="744" alt="image" src="https://github.com/user-attachments/assets/ed3f0319-0cfc-48ca-a7da-922c2d9451be" /> |
| --- | --- |

## Apps

| App | Status | Pull request |
|---|---|---|
| Jellyfin in a web browser | Works | Part of this plugin |
| [Litefin](https://github.com/MoazSalem/litefin) (Samsung and LG TVs, Android TV, Fire TV, desktop) | Merged, coming in the next release after 2.12.0 | [#739](https://github.com/MoazSalem/litefin/pull/739), merged |
| [Swiftfin](https://github.com/jellyfin/Swiftfin) (iPhone, iPad, Apple TV) | Not planned: Swiftfin [does not support third-party plugins](https://github.com/jellyfin/Swiftfin/issues/2550#issuecomment-8005696535) | None |
| [Wholphin](https://github.com/damontecres/Wholphin) (Android TV) | Built; asking the maintainer first | None yet |
| [Streamyfin](https://github.com/streamyfin/streamyfin) (iPhone, iPad, Apple TV, Android, Android TV) | In review | [#2795](https://github.com/streamyfin/streamyfin/pull/2795) |
| [Moonfin](https://github.com/Moonfin-Client/Moonfin-Core) (Android, Android TV, iPhone, iPad, Apple TV, Mac) | Built; the maintainer asked for mockups and a player button first ([issue #3019](https://github.com/Moonfin-Client/Moonfin-Core/issues/3019)) | None yet |

Every app needs the plugin on your server. Apps that are not listed show nothing yet. [APPS.md](APPS.md) has
screenshots of each app, and links to the forks with the changes, for apps that haven't taken them (yet). To add
X-Ray to another app, see [Use it in your own app](#use-it-in-your-own-app).

## Install the plugin

Needs Jellyfin 12.4 or 10.11.11 (or newer) on 64-bit Intel/AMD Linux or Windows (Windows is new and
uses the CPU only, see [Graphics cards](#graphics-cards)). Jellyfin 12.0 to 12.3 are offered the build
for 10.11 instead, which should work but is not tested there: update Jellyfin to 12.4 to get the one made for 12.

1. In Jellyfin, add the repository `https://www.iamparadox.dev/jellyfin/plugins/manifest.json` and install
   **File Transformation**. X-Ray uses it to add its panel to the web player.
2. Add the repository `https://github.com/jobinlawrance/jellyfin-xray/releases/latest/download/manifest.json` and
   install **X-Ray**. Jellyfin 12 lists plugins you have not installed under **Available**.
3. Restart Jellyfin, open **X-Ray** in the dashboard's side menu, choose the libraries to analyse under **Settings** and
   save.
4. Click **Analyse now**, or wait: analysis also runs at 2:00 every night. The same page shows what it is doing and
   which titles are done.

Turning on **trickplay** for a library in Jellyfin gives its titles a rough X-Ray much sooner.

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
| Intel | GPU | GPU |
| AMD | GPU, untested | CPU |
| NVIDIA | CPU, untested | CPU |

X-Ray works without a GPU, only slower. Whatever the GPU can't do runs on the CPU. The table is for Linux: on Windows
everything runs on the CPU for now.

On Windows, X-Ray ships ONNX Runtime (the library that runs the face models) built from Microsoft's source without
telemetry, because Microsoft's own Windows build reports usage to Microsoft as it starts.

**Help wanted:** we have no NVIDIA or AMD card, so X-Ray has never run on a real one. If you have one, please
[open an issue](https://github.com/jobinlawrance/jellyfin-xray/issues) to say whether it works, with your card's model and
the lines from Jellyfin's log that mention `XRay`. Pull requests that add face recognition on these cards (for example with
CUDA or MIGraphX) or NVIDIA video decoding (NVDEC) are very welcome. Start with `GpuFaceAnalyzer.cs`, `GpuProvider.cs` and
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
   the file has enough of them. A film takes about four minutes on an Intel UHD 730, and slows down while anyone is
   watching something. If Jellyfin restarts, it carries on from where it was.
3. SCRFD finds faces and ArcFace turns each into an identity vector.
4. Faces are grouped across the title. Two faces in one frame are never grouped.
5. Frames that look alike and sit close together are joined into scenes. People are listed from when they appear until
   about 15 seconds after they leave.
6. An episode's intro and recap are left out where Jellyfin knows them, for example from the Intro Skipper plugin. It
   does not matter whether they are found before or after the analysis.
7. Groups are matched to this title's cast only. Side profiles that match no portrait can borrow a name from a group
   they clearly resemble. Two groups seen in one frame get the same name only if they look nearly identical, as when
   one actor plays twins. Anyone else stays unidentified.

## Development

`dotnet test` runs the tests; they need ffmpeg on the path.

The API guide is in `docs/`, which GitHub Pages serves from `main`. When the API changes, update `docs/openapi.yaml` too.

To release, set `BaseVersion` in `Directory.Build.props`, commit, and push a matching tag such as `v0.1.0`. GitHub
then builds both packages and the manifest that Jellyfin reads.

`logo.png` is `logo.svg` drawn at 512 x 512 in the middle of a black 1024 x 576 picture, because Jellyfin needs a bitmap
and crops it to 16:9.

## Licence

Code and logo: GPL-3.0. The InsightFace models are for non-commercial use only and are downloaded, not included.
