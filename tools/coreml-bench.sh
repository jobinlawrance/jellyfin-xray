#!/usr/bin/env bash
# Times face recognition on this Mac: on the CPU, then through CoreML (GPU and Neural Engine).
# Temporary, for issue #25. Everything goes in ~/xray-coreml-test; delete that folder afterwards.
set -euo pipefail

# Everything is in main, called on the last line, so that with "curl | bash" the whole script is read before it runs.
main() {

[ "$(uname -s)-$(uname -m)" = "Darwin-arm64" ] || { echo "This needs a Mac with Apple silicon."; exit 1; }

dir="$HOME/xray-coreml-test"
mkdir -p "$dir/cast"
cd "$dir"
release=https://github.com/jobinlawrance/jellyfin-xray/releases/download/coreml-probe
img=https://image.tmdb.org/t/p/w500

if [ ! -x xray-cli/xray ]; then
  echo "== X-Ray's command-line tool (about 50 MB)"
  curl -fL# -o xray-cli.tar.gz "$release/xray-cli-osx-arm64.tar.gz"
  rm -rf xray-cli && tar -xzf xray-cli.tar.gz
fi

# Jellyfin's own ffmpeg, as the plugin uses inside Jellyfin: other builds (mise, for one) can answer differently.
if [ ! -x ffmpeg/ffprobe ]; then
  echo "== Jellyfin's ffmpeg for Macs (33 MB)"
  curl -fL# -o ffmpeg.tar.xz \
    https://repo.jellyfin.org/files/ffmpeg/macos/latest-8.x/arm64/jellyfin-ffmpeg_8.1.3-2_portable_macarm64-gpl.tar.xz
  echo "d898cc819e7c4e9219d6410ddbdaada0838f14bec6ff89e283639915394cb43f  ffmpeg.tar.xz" | shasum -a 256 -c -
  rm -rf ffmpeg && mkdir -p ffmpeg && tar -xJf ffmpeg.tar.xz -C ffmpeg
fi
export PATH="$dir/ffmpeg:$PATH"

# A clip ffprobe can't read (left by an interrupted download) is fetched again.
if [ -z "$(ffprobe -v error -select_streams V:0 -show_entries stream=codec_name -of csv=p=0 clip.mp4 < /dev/null 2>/dev/null)" ]; then
  echo "== Ten minutes of Night of the Living Dead (public domain, about 60 MB)"
  curl -fL# -o clip.part "$release/night-10min.mp4"
  mv clip.part clip.mp4
fi
for person in "01 Judith O'Dea:cCZfWRio05U5qVbQBfUgncdAMHJ" "02 Duane Jones:6IKcAo7UwByTM3U8awBBuJlHAQs" \
  "03 Marilyn Eastman:qQqJ6tUNHHJWTrUJNR3D5xYFf28" "04 Karl Hardman:vs5xLO71stUS3Cn1UD1EWeGAa7b"; do
  [ -s "cast/${person%%:*}.jpg" ] || curl -fsSL -o "cast/${person%%:*}.jpg" "$img/${person##*:}.jpg"
done

echo "== Checking the clip"
ffprobe -v error -select_streams V:0 -show_entries stream=codec_name,width,height -of compact clip.mp4 < /dev/null | grep . \
  || { echo "The clip can't be read. Delete $dir/clip.mp4 and run this again."; exit 1; }

results="$dir/results.txt"
{
  echo "X-Ray CoreML test, $(date -u +%Y-%m-%dT%H:%MZ)"
  echo "$(sysctl -n machdep.cpu.brand_string), $(sysctl -n hw.ncpu) cores, $(($(sysctl -n hw.memsize) / 1073741824)) GB, macOS $(sw_vers -productVersion)"
} > "$results"

run() {
  echo "== $1"
  rm -rf out
  if XRAY_COREML="$2" ./xray-cli/xray clip.mp4 cast models out ${3:+"$3"} < /dev/null > log.txt 2>&1; then
    {
      echo "--- $1"
      grep -E "Recognising faces|frames watched|clusters|Analysed in" log.txt | sed -E 's/^\[[0-9:]+\] Information: //'
      grep -E "^#[0-9]+ +[A-Z]" log.txt | head -4
    } | tee -a "$results"
  else
    { echo "--- $1: failed"; grep -vE "^\s+at |^---" log.txt | tail -5; } | tee -a "$results"
  fi
}

# The first run downloads the face models (about 280 MB) into ~/xray-coreml-test/models.
run "CPU" "" --cpu
run "CoreML, all units (first run compiles the models)" ALL,MLProgram ""
run "CoreML, all units" ALL,MLProgram ""
run "CoreML, CPU and GPU" CPUAndGPU,MLProgram ""
run "CoreML, CPU and Neural Engine" CPUAndNeuralEngine,MLProgram ""
run "CPU again" "" --cpu

echo
echo "Done. Please paste everything in $results"
}

main "$@"
