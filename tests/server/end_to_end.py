"""Runs X-Ray in a fresh Jellyfin server through its HTTP API, from the startup wizard to the names in a scene.

Used by .github/workflows/windows-test.yml on Windows and by hand against a Docker container. Only the standard
library, so it runs wherever Python does. The server must already have the plugin in its plugins folder and a folder
holding "Night of the Living Dead (1968)/<a clip>.mp4", which Jellyfin's TMDb plugin knows the cast of.

    python end_to_end.py http://127.0.0.1:8096 /path/the/server/sees/to/movies
"""

import json
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

PLUGIN = "4ad3cb05-0b52-4a3c-93a5-6f0f1a0c7f0e"
CLIENT = 'MediaBrowser Client="xray-test", Device="test", DeviceId="xray-test", Version="1"'
USER, PASSWORD = "admin", "test-only"


class Server:
    def __init__(self, base):
        self.base = base.rstrip("/")
        self.token = None

    def call(self, method, path, body=None, query=None, raw=False):
        url = self.base + path + ("?" + urllib.parse.urlencode(query) if query else "")
        header = CLIENT + (f', Token="{self.token}"' if self.token else "")
        data = json.dumps(body).encode() if body is not None else (b"" if method == "POST" else None)
        request = urllib.request.Request(url, data=data, method=method, headers={"Authorization": header, "Content-Type": "application/json"})
        with urllib.request.urlopen(request, timeout=120) as response:
            text = response.read().decode()
            return text if raw else (json.loads(text) if text else None)


def step(text):
    print(f"\n== {text}", flush=True)


def wait(what, check, seconds, every=5):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        try:
            found = check()
            if found:
                return found
        except (urllib.error.URLError, ConnectionError, TimeoutError, ValueError):
            pass
        time.sleep(every)
    sys.exit(f"Timed out waiting for {what}")


def main(base, movies):
    server = Server(base)
    step("Waiting for Jellyfin")
    # While starting, Jellyfin can answer without the server's details.
    info = wait("the server", lambda: (lambda i: i if isinstance(i, dict) and "Version" in i else None)(server.call("GET", "/System/Info/Public")), 300)
    print(f"Jellyfin {info['Version']}, {info.get('OperatingSystem') or 'unknown system'}")

    if not info.get("StartupWizardCompleted"):
        step("Startup wizard")
        server.call("POST", "/Startup/Configuration", {"UICulture": "en-US", "MetadataCountryCode": "US", "PreferredMetadataLanguage": "en"})
        server.call("GET", "/Startup/User")
        server.call("POST", "/Startup/User", {"Name": USER, "Password": PASSWORD})
        server.call("POST", "/Startup/Complete")

    server.token = server.call("POST", "/Users/AuthenticateByName", {"Username": USER, "Pw": PASSWORD})["AccessToken"]

    step("Plugin")
    plugin = next((p for p in server.call("GET", "/Plugins") if p["Id"].replace("-", "") == PLUGIN.replace("-", "")), None)
    if plugin is None or plugin["Status"] != "Active":
        sys.exit(f"X-Ray is not loaded: {plugin}")
    print(f"X-Ray {plugin['Version']} {plugin['Status']}; API says {server.call('GET', '/XRay/Info')}")

    step("Library")
    folders = server.call("GET", "/Library/VirtualFolders")
    library = next((f for f in folders if f["Name"] == "Films"), None)
    if library is None:
        server.call("POST", "/Library/VirtualFolders", query={"name": "Films", "collectionType": "movies", "paths": movies, "refreshLibrary": "true"})
        library = wait("the library", lambda: next((f for f in server.call("GET", "/Library/VirtualFolders") if f["Name"] == "Films"), None), 120)

    last_scan = [time.monotonic()]

    def film():
        items = server.call("GET", "/Items", query={"recursive": "true", "includeItemTypes": "Movie", "fields": "People"})["Items"]
        # The scan started with the library can run before the library is ready and find nothing: start it again.
        if not items and time.monotonic() - last_scan[0] > 45:
            print("  no film yet, scanning again", flush=True)
            server.call("POST", "/Library/Refresh")
            last_scan[0] = time.monotonic()
        return next((i for i in items if len([p for p in i.get("People", []) if p.get("PrimaryImageTag")]) >= 2), None)

    movie = wait("the film's cast and photos from TMDb", film, 600, every=10)
    print(f"{movie['Name']}: {', '.join(p['Name'] for p in movie['People'][:5])}")

    step("Analysis")
    config = server.call("GET", f"/Plugins/{PLUGIN}/Configuration")
    config["LibraryIds"] = [library["ItemId"]]
    config["UseGpu"] = False
    server.call("POST", f"/Plugins/{PLUGIN}/Configuration", config)
    task = next(t for t in server.call("GET", "/ScheduledTasks") if t["Key"] == "XRayAnalysis")
    server.call("POST", f"/ScheduledTasks/Running/{task['Id']}")
    wait("the analysis to start", lambda: server.call("GET", f"/ScheduledTasks/{task['Id']}")["State"] != "Idle", 60, every=2)

    def finished():
        state = server.call("GET", f"/ScheduledTasks/{task['Id']}")
        status = server.call("GET", "/XRay/Status")
        print(f"  {status['Stage']} {status.get('Title') or ''} {round(100 * status.get('TitleProgress', 0))}%", flush=True)
        return state if state["State"] == "Idle" else None

    state = wait("the analysis to finish", finished, 3000, every=15)
    print(f"Task ended: {state.get('LastExecutionResult', {}).get('Status')}")

    step("Result")
    timeline = server.call("GET", f"/XRay/Items/{movie['Id']}")
    named = sorted({timeline["People"][i]["Name"] for scene in timeline["Scenes"] for i in scene["People"]})
    print(f"Preview: {timeline['Preview']}; {len(timeline['Scenes'])} scenes; named: {', '.join(named) or 'nobody'}")

    step("Diagnostics")
    print(server.call("GET", "/XRay/Diagnostics", raw=True))

    if not named:
        sys.exit("Nobody was named")


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
