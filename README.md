# OrthoStreamXP

![OrthoStreamXP: free, open-source photo scenery for X-Plane 12, streamed as you fly](docs/images/banner.jpg)

**Fly over real-world aerial imagery in X-Plane 12 — without downloading entire regions in advance.**

OrthoStreamXP streams photo scenery as you fly, loading the areas around your aircraft first and keeping downloaded imagery ready for your next flight.

No scenery preparation before takeoff. No complicated configuration files. Just choose your quality preset, start OrthoStreamXP, and fly.

**Free. Open source. No subscriptions or accounts.**

[![Donate with PayPal](https://img.shields.io/badge/Donate-PayPal-00457C?style=for-the-badge&logo=paypal&logoColor=white)](https://www.paypal.com/donate/?hosted_button_id=KHUJKNM8PXR7E)

OrthoStreamXP will always be free. If it has given you a flight worth remembering, like a sunrise over the Alps or a final approach into your home airport, please think about supporting its development. Every donation buys more time for sharper textures, smoother loading and more natural colours. Thank you, and blue skies! ✈️

> **Beta software:** OrthoStreamXP is functional and has been used in real flights, but it is still under active development. You may encounter rough edges. Feedback and bug reports are welcome.

## Why OrthoStreamXP?

### Fly more. Prepare less.

Traditional photo scenery often requires downloading and building large areas before you can use them. OrthoStreamXP takes a different approach.

- **Scenery on demand** — download imagery as X-Plane needs it, instead of preparing entire regions in advance.
- **Scenery packages for anywhere** — pick the areas you fly on a map, and OrthoStreamXP builds their packages from X-Plane's own Global Scenery in seconds per tile, with no mesh to download.
- **Less disk space wasted** — keep the areas you fly and automatically remove older scenery when your cache reaches its limit.
- **Better scenery ahead** — OrthoStreamXP follows your aircraft and downloads upcoming areas before you reach them.
- **Simple quality settings** — choose Balanced, Sharp, Ultra, or Extra without learning dozens of technical parameters.
- **Sharp, crisp textures** — up to 8192 px, keeping all the detail of the imagery, sharpened a little and given a touch of contrast, as aerial photos are often hazy.
- **Settings that adapt to your setup** — test your connection before the first flight to get a recommended preset, and after a sufficiently long flight, get recommendations based on how the scenery performed on your PC and internet connection. You decide whether to apply them.
- **Seasonal colours** — optionally give summer imagery a more autumnal or winter appearance, based on the simulated date and location, with grass and fields optionally coloured by NASA's satellite record of how green each place really was.
- **Clean photos up close** — X-Plane's procedural grass and dirt speckles are kept faint on the aerial photos by default, or set to the strength you like, without changing your scenery packages.
- **Towns lit at night** — optionally give the photo scenery street lamps and the light of the houses along X-Plane's roads, so towns glow after dark as on X-Plane's own scenery. You can also skip the detailed photos at night to save downloads, keeping the lights.
- **Exposure and a live preview** — tone down photos that look too bright next to X-Plane's own scenery, and see any colour change on a photo from your cache before you fly.
- **See what happened during your flight** — review download performance, scenery loading, and your flight route.
- **Your scenery list, without Notepad** — switch X-Plane's scenery packages on or off and drag them into order on the X-Plane Custom Scenery page (with a search box for long lists), and leave any of your photo scenery packages out of a flight with one switch on the Home page.
- **Level airports** — an airport that sits on a bump or in a hollow of the photo scenery's ground can be flattened on the Airports page, one at a time, without changing the airport's own files. Undo puts it back.
- **Free add-ons in one click** — install, update or remove FlySimDev's free X-Plane plugins and liveries on the Add-ons page, without unpacking zips or looking for the right folder. Home tells you when one has a new version or a new one is added, and you see what's new before you update.

### Designed for everyday flying

| Instead of… | You get… |
|---|---|
| Spending hours preparing scenery | Start flying with minimal preparation |
| Downloading huge regions you may never visit | Download only the scenery you need |
| Guessing which settings work best | Four straightforward quality presets |
| Manually tuning settings after every problem | Flight-based recommendations you can accept or reject |
| Keeping every downloaded area forever | A cache limit and a visual cache manager |

## What you need

Before installing OrthoStreamXP, make sure you have:

- **Windows 10 or 11 (x64)** or **macOS 14 or later** (Apple Silicon or Intel)
- **X-Plane 12**
- **A filesystem driver**. Use WinFsp on Windows or FUSE-T or macFUSE on macOS. The first setup checks for your driver.
- **Scenery packages** for the regions you want to fly over: built in OrthoStreamXP from X-Plane's own Global Scenery, a region's mesh downloaded from within OrthoStreamXP, or your own.
- **An internet connection** for downloading new scenery.
- **Disk space for the scenery cache** — 25 GB is a reasonable starting point; more space lets you keep more areas available.
- A graphics card with enough memory for your chosen quality preset.

The Windows MSI installs the .NET 10 desktop runtime if needed. The Mac downloads include their runtime.

**Important:** OrthoStreamXP streams imagery onto scenery packages. There are three ways to get them:

1. **Build your own from X-Plane's Global Scenery:** pick the areas you fly on a map, during setup or later on the **Packages** page, and OrthoStreamXP makes their packages on your PC in a few seconds per tile, keeping X-Plane's relief, water, roads, forests and buildings. Nothing to download but the photos.
2. **Download a region from within OrthoStreamXP:** a whole region's mesh (Europe, North America, ...) from the **Packages** page. The few tiles AutoOrtho's collection lacks (around Portland, Oregon, and in Tonga) are added to their region from [OrthoStreamXP's own collection](https://github.com/flysimdev/orthostreamxp-scenery).
3. **Use your own packages:** compatible packages can come from tools such as Ortho4XP, OrthoStudio XP, AutoOrtho, and XPME. You can select an existing package folder during setup.

## Installation

### Windows

1. Install [WinFsp](https://winfsp.dev/rel/).
2. Download and run `OrthoStreamXP-Setup.msi` from the [Releases page](https://github.com/flysimdev/OrthoStreamXP/releases).
3. Restart Windows after installing WinFsp, then open OrthoStreamXP from the Start menu.

#### Windows SmartScreen warning

The Windows installer is unsigned. If you verified that your download came from the official [Releases page](https://github.com/flysimdev/OrthoStreamXP/releases), SmartScreen offers **More info › Run anyway**.

### macOS

1. Open **Apple menu › About This Mac**. Choose `OrthoStreamXP-osx-arm64-Setup.pkg` for an Apple chip or `OrthoStreamXP-osx-x64-Setup.pkg` for an Intel processor.
2. Install [FUSE-T](https://github.com/macos-fuse-t/fuse-t/releases) or [macFUSE](https://macfuse.github.io/) and follow the driver's approval and restart instructions.
3. Run the matching installer from the [Releases page](https://github.com/flysimdev/OrthoStreamXP/releases), or extract the matching ZIP and move **OrthoStreamXP.app** to **Applications**. Open the app from Applications.

On either platform, complete the first-run setup, then click **Start and fly**. Always start OrthoStreamXP before X-Plane. If X-Plane is already running, restart it after starting OrthoStreamXP.

The [user guide](docs/README.md) covers setup, flying, settings, the cache and troubleshooting.

## Choose your scenery quality

OrthoStreamXP provides five presets:

- **Balanced** — prioritises a balance between visual detail and resource use.
- **Sharp** — the recommended starting point for most systems.
- **Ultra** — for systems with more graphics memory available.
- **Extra** — the highest preset, intended for systems with greater resources.
- **Dynamic** — Extra near the ground, Sharp from 5,000 ft and Balanced from 25,000 ft above it. High up, X-Plane still asks for full detail it cannot show, so Dynamic saves about half the downloads in a climb and cruise. On a descent it returns to full detail early, before the ground comes close. Its **Base** can be Ultra or Sharp instead of Extra, for a slower connection.

Each preset also has a **Resolution**: **Full** keeps all the detail of the imagery, **Medium** halves the textures away from airports and **Low** halves them all, to fit a smaller graphics card from the same imagery.

You can change presets in Settings. OrthoStreamXP also reports graphics memory usage from your flights and warns when the measured scenery requirements exceed your card's available memory.

After flights of at least 10 minutes, OrthoStreamXP may suggest adjustments based on observed performance. Each recommendation includes an explanation, and **nothing changes until you approve it**.

## Keep your scenery under control

The Cache page helps you manage the imagery stored on your computer.

- Set a cache limit from 25 GB up to 1 TB.
- View cached areas on a full-width map you can zoom and drag.
- Select and delete areas you no longer need.
- Identify areas you have not flown over recently.

When the cache exceeds its limit, OrthoStreamXP removes older areas automatically. Deleted scenery can be downloaded again the next time you visit.

## Make the seasons feel right

Most aerial imagery was captured during warmer months, so a winter flight can otherwise look unexpectedly green.

Turn on **Colour the scenery for the season** (Settings › Colours) to adjust the appearance of vegetation and fields according to X-Plane's simulated date and the location you're flying over.

- **Spring:** fresh greens return.
- **Summer:** the imagery as it was photographed.
- **Autumn:** deciduous vegetation takes on yellow, orange, and rust tones.
- **Winter:** deciduous trees appear bare, while fields shift towards brown and olive.

Water, roads, buildings, rock, and sand retain their original colours. Seasonal colouring does not generate snow; snow remains part of X-Plane's weather.

Choose **Satellite** as the season to colour the grass and fields by NASA's satellite record of the last year instead of the calendar alone: Atlantic and Mediterranean coasts stay green in a mild winter, fields dry out in a dry summer, and the tropics show their dry season. Trees keep the calendar. It downloads about 2 MB once a year for each area of about 500 km you fly over.

## Known limitations

OrthoStreamXP is currently in beta. Please keep the following in mind:

- **Scenery packages are required:** build them from X-Plane's Global Scenery on the Packages page, download a region's mesh (6 to 33 GB per region) there, or bring your own.
- **Internet required for new areas:** scenery loads from the internet on first use; subsequent flights can reuse cached imagery.
- **Imagery varies by location:** quality, capture date, colours, and transitions between imagery sources may differ.
- **Performance depends on your setup:** connection speed, disk performance, and graphics memory affect the experience.
- **Start order matters:** start OrthoStreamXP before X-Plane.
- **Beta changes:** settings and cache behaviour may evolve between releases.

## Imagery and licensing

OrthoStreamXP is free software released under the **GNU General Public License v3 (GPL-3.0)**. It includes Intel's [ISPC Texture Compressor](https://github.com/GameTechDev/ISPCTextureCompressor) (MIT) to encode textures.

The aerial imagery is provided by external services, including Bing Maps, Esri World Imagery, and Geoportal for Poland. The imagery is not part of the OrthoStreamXP software and remains subject to each provider's terms of use.

Imagery is intended for personal flight simulation use under the applicable provider terms. Do not redistribute downloaded imagery.

## Updates and support

OrthoStreamXP checks for updates when launched and periodically while running, and downloads a new version in the background. When it is ready, choose **Update and restart** on the Home page; it takes only a moment. Stop scenery streaming before installing an update.

Your settings, cache, and flight history are preserved during normal updates and reinstalls.

On Windows, uninstall from **Settings › Apps** and choose whether to keep your settings and downloaded scenery. On macOS, stop the scenery, quit OrthoStreamXP and move the app to the Trash. Your settings, imagery cache and flight history remain available for a later install. Follow the driver's own removal instructions if you also want to remove it.

If you encounter a problem, please [open an issue](https://github.com/flysimdev/OrthoStreamXP/issues/new/choose) and choose the form that fits: **Bug report**, **Scenery looks wrong**, or **Feature request**. The forms ask for:

- **What happened:** what you saw, and what you expected instead.
- **Steps to reproduce:** what you did before the problem appeared (for example, the area you were flying over and your quality preset).
- **Diagnostic info:** your OrthoStreamXP and X-Plane versions, OS version, CPU, graphics card and filesystem driver.
- **The session log:** the log file of the session where the problem occurred, from `%LOCALAPPDATA%\OrthoStreamXP\logs` on Windows or `~/Library/Logs/OrthoStreamXP` on macOS, plus X-Plane's `Log.txt` for loading problems and crashes.
- **A screenshot and the exact place** for a scenery problem.

Feedback is especially valuable during beta development.

## For developers and contributors

OrthoStreamXP is open source, and contributions are welcome.

On Windows, install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and WinFsp with its **Developer** component.

```powershell
dotnet build OrthoStreamXP.slnx
dotnet test --solution OrthoStreamXP.slnx
```

On macOS, install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and Xcode Command Line Tools (`xcode-select --install`). Packaging also uses `jq`. A live mount needs FUSE-T or macFUSE installed on the host.

```bash
dotnet build OrthoStreamXP.slnx
dotnet test --solution OrthoStreamXP.slnx
dotnet run --project src/OrthoStreamXP
bash build-installer-macos.sh --rid osx-arm64 --sign adhoc
bash build-installer-macos.sh --rid osx-x64 --sign adhoc
```

The Mac package commands place the ZIP, PKG and testable app under `artifacts/releases/<rid>/`.

To contribute, fork the repository, branch from `develop`, include tests for your changes, and submit a pull request against `develop`.

---

**Ready to fly?** Download the latest release from the [Releases page](https://github.com/flysimdev/OrthoStreamXP/releases), configure your scenery packages once, and explore the world from above.
