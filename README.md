# Jellyfin X-Ray

Shows which actors are on screen, and when, for movies and TV episodes. Everything is computed locally.

**Status:** early. The plugin analyses films and episodes and shows who is in the current scene in Jellyfin's web player.
Correcting wrong names is not built yet. Other apps (Android TV, Infuse, Swiftfin) show nothing.

## Install the plugin

Needs Jellyfin 12.4 or 10.11.11 on 64-bit Intel/AMD Linux.

1. In Jellyfin, add the repository `https://www.iamparadox.dev/jellyfin/plugins/manifest.json` and install
   **File Transformation**. X-Ray uses it to add its panel to the web player.
2. Add the repository `https://github.com/jobinlawrance/jellyfin-xray/releases/latest/download/manifest.json` and
   install **X-Ray**. Jellyfin 12 lists plugins you have not installed under **Available**.
3. Restart Jellyfin, open **Dashboard > Plugins > X-Ray** and choose the libraries to analyse.
4. Click **Save and analyse now**, or wait: analysis also runs at 2:00 every night.
   The **X-Ray** entry in the dashboard's side menu shows what it is doing.

To build it yourself instead, run `./package.sh` (needs the .NET 9 and .NET 10 SDKs, Node.js and Python 3) and copy the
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

1. ffmpeg's `scdet` filter splits the title into shots.
2. A frame is sampled about every two seconds within each shot, with at least one per shot.
3. SCRFD finds faces and ArcFace turns each into an identity vector.
4. Faces are followed through each shot, then grouped across the title. Two faces in one frame are never grouped.
5. Shots that look alike and sit close together are joined into scenes. Everyone seen in a scene is listed for all of it.
6. Groups are matched to this title's cast only. Side profiles that match no portrait can borrow a name from a group
   they clearly resemble. Anyone else stays unidentified.

## Development

`dotnet test` runs the tests; they need ffmpeg on the path.

To release, set `BaseVersion` in `Directory.Build.props`, commit, and push a matching tag such as `v0.1.0`. GitHub
then builds both packages and the manifest that Jellyfin reads.

## Licence

Code: GPL-3.0. The InsightFace models are for non-commercial use only and are downloaded, not included.
