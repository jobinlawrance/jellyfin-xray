#!/bin/sh
# Builds the plugin into dist/X-Ray_<version>/, ready to copy into Jellyfin's plugins folder, and zips it.
set -eu
cd "$(dirname "$0")"
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
out="dist/X-Ray_$version"
dotnet build src/Jellyfin.Plugin.XRay -c Release
rm -rf "$out" "$out.zip"
mkdir -p "$out"
# An explicit list: shipping a second copy of anything the server provides breaks plugin loading.
for file in Jellyfin.Plugin.XRay.dll XRay.Core.dll Microsoft.ML.OnnxRuntime.dll System.Numerics.Tensors.dll \
    libonnxruntime.so libonnxruntime_providers_shared.so; do
    cp "src/Jellyfin.Plugin.XRay/bin/Release/net9.0/linux-x64/$file" "$out/"
done
cat > "$out/meta.json" <<JSON
{
  "guid": "4ad3cb05-0b52-4a3c-93a5-6f0f1a0c7f0e",
  "name": "X-Ray",
  "description": "Shows who is on screen, worked out on this server.",
  "overview": "Prime Video-style X-Ray",
  "owner": "jellyfin-xray",
  "category": "General",
  "version": "$version",
  "targetAbi": "10.11.11.0"
}
JSON
(cd "$out" && python3 -m zipfile -c "../X-Ray_$version.zip" ./*)
echo "Built $out"
