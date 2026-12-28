# Troubleshooting

[User guide](README.md) › Troubleshooting

When something goes wrong, Home shows a notice that says what happened, usually with a button for the fix.

## Common problems

| Notice or symptom | What to do |
|---|---|
| **No photos in X-Plane** | Make sure OrthoStreamXP was running **before** X-Plane started. If Home says **Restart X-Plane**, quit X-Plane and start it again. |
| **Windows. WinFsp is needed** or **WinFsp could not show the scenery** | Use **Get WinFsp** to install or repair WinFsp. Restart Windows and click **Start** again. |
| **macOS. The filesystem driver is unavailable** | Use **Get FUSE-T** or install macFUSE. Follow the [driver installation instructions](installation.md#1-install-winfsp) and check **About** for the detected driver. If About says the bridge could not load, reinstall the package matching this Mac. |
| **A scenery folder is in the way** | Quit X-Plane and the other streaming tool, then stop OrthoStreamXP and inspect **Open Custom Scenery**. Move or rename a duplicate ordinary folder only after checking that it contains your files and is not a mounted volume. |
| **The scenery could not be unmounted** | Quit X-Plane and close any Finder or Explorer windows using the scenery. Click **Stop** again. If a mount still appears, inspect the session log and include it in a bug report. |
| **Your scenery packages were not found** | The packages folder is missing or empty. Click **Open settings** and choose the parent folder that holds your packages |
| **A setting needs attention**, saying every scenery package is switched off, or only overlay packages are | All your regions are switched off under **Scenery packages** on Home. Switch at least one region back on there, then click **Start** again (see [Flying › Leaving a package out](flying.md#leaving-a-package-out)). |
| **X-Plane was not found** | The X-Plane folder has no `Custom Scenery` folder. Choose the folder X-Plane is installed in. |
| **A folder cannot be written** | Choose a writable cache folder in your user folder, or check the access permissions and connection for the selected external volume. |
| **A setting needs attention** | A value in the settings file is not valid. The notice names it; click **Open settings** to fix it. |
| **Setup is not finished** | Click **Run setup**. |
| **X-Plane could not be started** | **Start and fly** could not start X-Plane. The photo scenery is ready: start X-Plane yourself. |
| **Restart OrthoStreamXP to use your new settings** | The settings file changed while OrthoStreamXP was running. Click **Restart now** to use the new values. |
| **Downloads are failing** | Check your internet connection. OrthoStreamXP keeps trying; **Open log** shows the details. |
| **Blurry ground for a while** | A new area takes a few minutes the first time. If it happens often, try a lower preset or apply the tuning suggestions after your flight (see [Flying](flying.md#tuning-suggestions)). |
| **Photos look too bright next to X-Plane's own scenery** | Lower **Exposure** in [Settings › Colours](settings.md#exposure). |
| **Noisy, speckled ground up close** | X-Plane's grass and dirt detail is drawn over the photos. Lower **Ground detail** (30 % is the lowest) in [Settings › Quality](settings.md#ground-detail). |

## The Log page

![The Log page](images/log.png)

The Log page lists the main steps and any problems of this session; it stays empty until you start OrthoStreamXP on the Home page. Type in **Search the log** to filter the list. **Open log folder** opens the full, detailed logs in `%LOCALAPPDATA%\OrthoStreamXP\logs` on Windows or `~/Library/Logs/OrthoStreamXP` on macOS. Copy selected log text using **Ctrl+C** on Windows or **Command+C** on macOS.

## The About page

![The About page on macOS with the driver install button](images/about.png)

The About page shows your version, the driver detected on this computer and the install button when the driver is unavailable, where the settings file is, the imagery credits, and a link to the project page on GitHub.

## Updates

OrthoStreamXP checks for updates when it opens and from time to time while it runs, and downloads a new version in the background. To look straight away, click **Check for updates** at the top of the Home page; if there is nothing new, OrthoStreamXP tells you that you already have the newest version, or why it could not look. When the update is ready, Home shows **OrthoStreamXP x.y.z is ready to install** at the top of the page, above the status card. If the scenery is streaming, finish your flight and stop it first; then click **Update and restart**. Your settings, cache and flight history stay.

On macOS the updater may ask for administrator approval to replace the app in Applications. If you decline, reopen the existing app and retry when you are ready. If it still cannot restart, download the installer for the same architecture and reinstall.

## Uninstalling

- **Windows.** Use **Settings › Apps**. OrthoStreamXP asks whether to remove your settings and downloaded scenery. Choose **No** to keep them for a later install.
- **macOS.** Quit X-Plane, stop OrthoStreamXP and quit it. Move **OrthoStreamXP.app** from Applications to the Trash. Settings, flight history and the cache stay available for a later install. Use the driver's own instructions to remove FUSE-T or macFUSE separately.

## Reporting a bug

Open an issue on the project's [GitHub page](https://github.com/flysimdev/OrthoStreamXP/issues/new/choose) and choose a form: **Bug report** when something fails or X-Plane does not load, **Scenery looks wrong** for blurry or missing photos and wrong colours, or **Feature request** for an idea. The form asks for:

- **What happened:** what you saw, and what you expected instead.
- **Steps to reproduce:** what you did before the problem appeared, for example the area you were flying over and your quality preset.
- **Your system:** OrthoStreamXP version (on the About page), X-Plane version, OS version, CPU architecture, graphics card, and filesystem driver with its version.
- **The session log:** the log file of that session. On the Log page, click **Open log folder** and drag the file into the form.
- **X-Plane's Log.txt**, from your X-Plane folder, for loading problems, freezes and crashes. X-Plane rewrites it at every start, so copy it before you start X-Plane again.
- **A screenshot and the exact place**, for a scenery problem.

Next: [Questions and answers](faq.md)
