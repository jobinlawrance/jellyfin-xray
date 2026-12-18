# Jellyfin X-Ray

Shows which actors are on screen, and when, for movies and TV episodes. Everything is computed locally.

**Status:** the core analysis works and runs from the command line. The Jellyfin plugin has not been started.

## Try it on a file

Needs the .NET 9 SDK and ffmpeg 7 or newer.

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

## Licence

Code: GPL-3.0. The InsightFace models are for non-commercial use only and are downloaded, not included.
