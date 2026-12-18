#!/bin/sh
# Builds the plugin for each supported Jellyfin version into dist/jellyfin-<version>/X-Ray_<plugin version>/, ready to
# copy into Jellyfin's plugins folder, and zips it.
set -eu
cd "$(dirname "$0")"
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
dotnet build src/Jellyfin.Plugin.XRay -c Release
rm -rf dist

package() { # <.NET version> <Jellyfin series> <oldest Jellyfin version it works on>
    out="dist/jellyfin-$2/X-Ray_$version"
    mkdir -p "$out"
    # An explicit list: shipping a second copy of anything the server provides breaks plugin loading.
    for file in Jellyfin.Plugin.XRay.dll XRay.Core.dll Microsoft.ML.OnnxRuntime.dll System.Numerics.Tensors.dll \
        libonnxruntime.so libonnxruntime_providers_shared.so; do
        cp "src/Jellyfin.Plugin.XRay/bin/Release/$1/linux-x64/$file" "$out/"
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
  "targetAbi": "$3"
}
JSON
    (cd "$out" && python3 -m zipfile -c "../X-Ray_$version.zip" ./*)
    echo "Built $out"
}

package net9.0 10.11 10.11.11.0
package net10.0 12 12.4.0.0
