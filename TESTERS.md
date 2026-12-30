# Hardware testers

GitHub's build machines have no GPU and are not real ARM boards, so X-Ray's graphics card and board support can only be
tested on real machines. Testers run X-Ray's own end-to-end test on their hardware when a build needs it, and paste the
report back.

## What we need most

| Hardware | Why |
|---|---|
| NVIDIA cards (driver 580 or newer) | Face recognition with CUDA is built but has never run on a real card ([#8](https://github.com/jobinlawrance/jellyfin-xray/issues/8)) |
| ARM Linux (Raspberry Pi, NAS) | Tested only on GitHub's ARM64 machines so far, not on a real board ([#15](https://github.com/jobinlawrance/jellyfin-xray/issues/15)) |
| Apple silicon Macs running Jellyfin natively | Tested on the maintainer's M1 Pro, on the CPU and on Apple's GPU and Neural Engine through CoreML ([#25](https://github.com/jobinlawrance/jellyfin-xray/issues/25)). Other chips (M2 to M4, base and Max) still help, tested by hand for now (see below) |
| Rockchip boards (RK3588, RK3568) | Video decoding on the chip's video engine is planned ([#28](https://github.com/jobinlawrance/jellyfin-xray/issues/28)); a test on the CPU now gives the baseline |
| AMD cards | Video decoding works; face recognition on the GPU through Vulkan is being built ([#38](https://github.com/jobinlawrance/jellyfin-xray/issues/38)), so more cards than one help |
| Windows, Jellyfin installed natively | Faces are recognised on the CPU only, and so far only GitHub's Windows machines have run it. A real server helps, tested by hand for now (see below) |
| Intel GPUs | Already tested, but more generations help catch regressions |

## How to test a build

You need Docker, Python 3 and curl (and NVIDIA's container toolkit for NVIDIA cards). Then:

```sh
git clone https://github.com/jobinlawrance/jellyfin-xray.git
cd jellyfin-xray
tools/hardware-test.sh --gpu amd                    # or intel, nvidia
tools/hardware-test.sh --gpu none                   # Rockchip and other ARM boards, or any machine without a GPU
tools/hardware-test.sh --gpu nvidia --zip <url>     # a test build linked from an issue
```

The script runs Jellyfin's Linux Docker image. On a Mac or a Windows PC, Docker runs that in a Linux virtual machine,
so it tests the Linux build, not X-Ray on a Jellyfin installed on macOS or Windows. Until the script can test those
(a Mac mode is planned), install the build in your own Jellyfin, let it analyse a title, and paste the plugin's
diagnostics (**Dashboard → Plugins → X-Ray → Settings → Report a problem**) into a Hardware test issue.

The script:

1. Starts a throwaway Jellyfin container. Your own Jellyfin, media and settings are never touched.
2. Installs the latest release, checked against the catalogue's checksum, or the test build you name.
3. Analyses a 3-minute clip of *Night of the Living Dead* (1968, public domain), with the GPU passed to the container.
4. Checks that the actors are named, and writes `xray-hardware-report.md`.
5. Removes the container. The clip and the face models (about 200 MB) stay in `~/.cache/xray-hardware-test` for next
   time.

Read the report through, then paste it into a
[Hardware test issue](https://github.com/jobinlawrance/jellyfin-xray/issues/new?template=hardware_test.yml). It holds
X-Ray's diagnostics and log lines about the test clip, your CPU architecture and core count, and your GPU's vendor ID
or model; nothing about your own library.

## Join the list

Comment on an issue labelled
[`needs-hardware-test`](https://github.com/jobinlawrance/jellyfin-xray/issues?q=is%3Aopen+label%3Aneeds-hardware-test),
or open a Hardware test issue with a first report, and say you'd like to be listed. Builds that need your hardware
will mention you.

## Testers

| Tester | Hardware | System | Jellyfin |
|---|---|---|---|
| [@erstenor](https://github.com/erstenor) | AMD Radeon RX 6750 XT, AMD Ryzen 5 5600X | Linux, Docker | 12.4 |

## Running a GitHub Actions runner (later, by invitation)

GitHub can run workflows on a volunteer's machine (a self-hosted runner). It isn't open yet. On a public repository a
runner can be reached by workflow code from pull requests, so it would only run a dedicated hardware-test workflow,
started by hand or by a release (never by pull requests), on single-use runners in an isolated VM or container. If you
would like to help set that up, say so in a Hardware test issue.
