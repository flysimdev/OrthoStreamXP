# Installation

[User guide](README.md) › Installation

## What you need

- **Windows 10 or 11 (x64)** or **macOS 14 or later** (Apple Silicon or Intel).
- **X-Plane 12.**
- **Scenery packages** for the regions you fly: the terrain (the mesh) that OrthoStreamXP adds the photos to. Three ways to get them:
    1. **Build your own in OrthoStreamXP** from X-Plane's Global Scenery, during the setup or later on the **Packages** page: pick the areas on a map, and each tile is built in a few seconds. See [Packages › Build own packages](packages.md#build-own-packages).
    2. **Download a region in OrthoStreamXP** on the **Packages** page (Europe, North America...); see [Packages › Download kubilus1 packages](packages.md#download-kubilus1-packages).
    3. **Use your own.** Packages made by Ortho4XP, OrthoStudio XP, AutoOrtho or XPME work. Each package is a folder that contains an `Earth nav data` folder. Put all of them in **one parent folder**, for example:

        ```
        D:\OrthoPackages\
            Europe\
                Earth nav data\
                terrain\
                ...
            Asia\
                Earth nav data\
                ...
        ```

        The equivalent Mac folder could be `/Users/name/OrthoPackages`, with the same `Europe` and `Asia` subfolders. Choose the parent **OrthoPackages** folder in the app. Keep it outside X-Plane's **Custom Scenery**.

- **A filesystem driver.** Use WinFsp on Windows, or FUSE-T or macFUSE on macOS.
- **An internet connection** for areas you have not flown yet.
- **Disk space for the cache.** Each new 1° × 1° area you fly can take up to about 2 GB at Balanced, 8 GB at Sharp and 30 GB at Ultra or Extra. 25 GB is a reasonable minimum; a fast SSD is best.
- **A graphics card** with enough memory for the quality you choose (see [Settings › Quality](settings.md#quality)).

## 1. Install the filesystem driver { #1-install-winfsp }

- **Windows.** Download the latest [WinFsp installer](https://winfsp.dev/rel/) and run it with the default options.
- **macOS.** Install [FUSE-T](https://github.com/macos-fuse-t/fuse-t/releases) or use [macFUSE](https://macfuse.github.io/) as an alternative. Follow the driver's prompts for approval or a restart. On the setup Welcome step, use **Check again** after installing the driver.

## 2. Install OrthoStreamXP

On **Windows**, run `OrthoStreamXP-Setup.msi` from the [Releases page](https://github.com/flysimdev/OrthoStreamXP/releases). The installer adds the .NET 10 desktop runtime if your PC needs it.

On **macOS**, open **Apple menu › About This Mac** and look for the chip or processor.

| Your Mac | Installer | ZIP |
|---|---|---|
| Apple chip, such as M1 or M4 | `OrthoStreamXP-osx-arm64-Setup.pkg` | `OrthoStreamXP-osx-arm64.zip` |
| Intel processor | `OrthoStreamXP-osx-x64-Setup.pkg` | `OrthoStreamXP-osx-x64.zip` |

Open the matching PKG, or extract the matching ZIP and move **OrthoStreamXP.app** into **Applications** before opening it. Keep one installed copy. The app includes its runtime and needs only the separate filesystem driver for mounting.

### Windows SmartScreen warning

The Windows MSI is unsigned. When you have verified that the download is from the official Releases page, SmartScreen offers **More info › Run anyway**.

### macOS Gatekeeper

Use the Developer ID signed and notarized files from the official Releases page. Compare the downloaded file's SHA-256 with `SHA256SUMS` from the same release if you need to verify the download. If macOS reports an unidentified developer or a damaged file, check the source and download the matching file again. [Apple's Gatekeeper guidance](https://support.apple.com/en-us/102445) explains each alert.

## 3. Restart your computer

Restart Windows after installing WinFsp. On macOS, follow the installed driver's restart instructions.

## 4. Open OrthoStreamXP

Open it from the Windows Start menu or from Applications in Finder. The first launch opens the [first setup](first-setup.md).

Next: [First setup](first-setup.md)
