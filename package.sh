#!/bin/sh
# Builds the plugin for each supported Jellyfin version into dist/jellyfin-<version>/, ready to copy into Jellyfin's
# plugins folder. Also writes the zips and the manifest.json that Jellyfin installs from.
# Usage: package.sh [address the zips will be downloaded from] [manifest of the previous release]
# Versions in the previous manifest are kept, so that an older one can still be installed from Jellyfin.
set -eu
cd "$(dirname "$0")"
base=$(sed -n 's:.*<BaseVersion>\(.*\)</BaseVersion>.*:\1:p' Directory.Build.props)
address=${1:-https://github.com/jobinlawrance/jellyfin-xray/releases/download/v$base}
previous=${2:-}
dotnet build src/Jellyfin.Plugin.XRay -c Release
# ONNX Runtime for Windows comes from our own build without telemetry (.github/workflows/onnxruntime-windows.yml), not
# from Microsoft's package. Its files are kept in the release onnxruntime-win-<version> and must match the checksums in
# onnxruntime-windows.sha256.
ort=$(sed -n 's:.*Include="Microsoft.ML.OnnxRuntime" Version="\([^"]*\)".*:\1:p' src/XRay.Core/XRay.Core.csproj)
windows="obj/onnxruntime-win-x64-$ort"
if ! (cd "$windows" 2>/dev/null && sha256sum --quiet -c ../../onnxruntime-windows.sha256); then
    rm -rf "$windows"
    mkdir -p "$windows"
    for file in onnxruntime.dll onnxruntime_providers_shared.dll; do
        curl -fsSL --retry 3 -o "$windows/$file" \
            "https://github.com/jobinlawrance/jellyfin-xray/releases/download/onnxruntime-win-$ort/$file"
    done
    (cd "$windows" && sha256sum -c ../../onnxruntime-windows.sha256)
fi
dotnet publish src/XRay.GpuWorker -c Release
rm -rf dist
mkdir dist
[ -z "$previous" ] || cp "$previous" dist/manifest.json

package() { # <.NET version> <plugin version> <Jellyfin series> <oldest Jellyfin version it works on>
    out="dist/jellyfin-$3/X-Ray_$2"
    mkdir -p "$out"
    # An explicit list: shipping a second copy of anything the server provides breaks plugin loading.
    for file in Jellyfin.Plugin.XRay.dll XRay.Core.dll Microsoft.ML.OnnxRuntime.dll System.Numerics.Tensors.dll \
        libonnxruntime.so libonnxruntime_providers_shared.so; do
        cp "src/Jellyfin.Plugin.XRay/bin/Release/$1/linux-x64/$file" "$out/"
    done
    # Each system loads its own library by name (libonnxruntime.so on Linux, onnxruntime.dll on Windows) from the
    # plugin's folder, so one zip serves both. xray-gpu, the Intel GPU helper, is Linux only and unused on Windows.
    cp "$windows/onnxruntime.dll" "$windows/onnxruntime_providers_shared.dll" "$out/"
    cp src/XRay.GpuWorker/bin/Release/net10.0/linux-x64/publish/xray-gpu "$out/"
    cp logo.png "$out/"
    python3 - "$out" "$2" "$4" "$address" "$3" <<'PY'
import datetime, hashlib, json, pathlib, sys, zipfile

folder, version, abi, address, series = pathlib.Path(sys.argv[1]), *sys.argv[2:]
about = {
    "guid": "4ad3cb05-0b52-4a3c-93a5-6f0f1a0c7f0e",
    "name": "X-Ray",
    "description": "Shows who is in the current scene in the web player, worked out on this server. Needs the File Transformation plugin.",
    "overview": "Shows who is in the current scene",
    "owner": "jobinlawrance",
    "category": "General",
}
now = datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
# Jellyfin loads every .dll in the folder as .NET code unless told which ones are, and Windows' onnxruntime.dll is not:
# it would disable the plugin.
assemblies = ["Jellyfin.Plugin.XRay.dll", "XRay.Core.dll", "Microsoft.ML.OnnxRuntime.dll", "System.Numerics.Tensors.dll"]
(folder / "meta.json").write_text(json.dumps({**about, "imagePath": "logo.png", "version": version, "targetAbi": abi, "timestamp": now, "assemblies": assemblies}, indent=2))

package = pathlib.Path("dist") / f"x-ray_{version}.zip"
with zipfile.ZipFile(package, "w", zipfile.ZIP_DEFLATED) as archive:
    for file in sorted(folder.iterdir()):
        archive.write(file, file.name)

# Jellyfin shows this picture in its list of plugins, before and after installing.
about["imageUrl"] = "https://raw.githubusercontent.com/jobinlawrance/jellyfin-xray/main/logo.png"
manifest = pathlib.Path("dist/manifest.json")
plugins = json.loads(manifest.read_text()) if manifest.exists() else [{**about, "versions": []}]
plugins[0].update(about)
plugins[0]["versions"] = [v for v in plugins[0]["versions"] if v["version"] != version]
plugins[0]["versions"].insert(0, {
    "version": version,
    "changelog": f"For Jellyfin {series}. See the release notes on GitHub.",
    "targetAbi": abi,
    "sourceUrl": f"{address}/{package.name}",
    "checksum": hashlib.md5(package.read_bytes()).hexdigest(),  # Jellyfin only supports MD5 here.
    "timestamp": now,
})
manifest.write_text(json.dumps(plugins, indent=2))
PY
    echo "Built $out"
}

package net9.0 "$base.9" 10.11 10.11.11.0
package net10.0 "$base.10" 12 12.4.0.0
