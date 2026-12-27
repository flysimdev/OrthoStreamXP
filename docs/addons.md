# Add-ons

[User guide](README.md) › Add-ons

The **Add-ons** page in the sidebar lists FlySimDev's free plugins and liveries for X-Plane 12. Each card shows the add-on's picture, a short description and its version. Click **Install** and OrthoStreamXP puts the add-on in the right place in your X-Plane folder: it is ready at **X-Plane's next start**.

## What the page shows

- The tabs **All**, **Plugins** and **Liveries** choose which cards are shown.
- Under each name is its kind: *Plugin*, or *Livery* with its aircraft, for example *Livery · Cessna 172 SP*.
- The line under the description says where the add-on stands: its version and download size, *Installed · version …*, or *Update available: … → …*. **Installed** next to the name means you have the newest version.
- **GitHub page** opens the add-on's own page, with its instructions.
- The page needs the **X-Plane folder** to be set in [Settings › Folders](settings.md#folders); until then it says *Choose your X-Plane folder in Settings first*.
- The text under the title says where the add-ons go: plugins under `Resources/plugins`, and liveries under their aircraft's folder, for example `Aircraft/Laminar Research/Cessna 172 SP/liveries`. **Open the plugins folder** opens it in Explorer or Finder.

## Installing and updating

- **Install** downloads the add-on and puts it in place. The card shows the download's progress; **Stop** halts it, and the next **Install** carries on where it stopped.
- **Update** appears when a newer version is out. It first shows what's new in that version; nothing is downloaded until you click **Update** there. A plugin keeps the settings it saved in its folder.
- **Update** also appears for an add-on that is there but was not installed by OrthoStreamXP, for example one you unpacked by hand (*Installed, not by OrthoStreamXP*), as its version is unknown. It puts the newest version in its place.
- **A livery needs its aircraft.** If X-Plane does not have it, the card says *Needs the … aircraft, which is not in your X-Plane*. If you have the aircraft more than once, for example X-Plane's own Cessna 172 SP and a copy made by SimCoders' REP, the card has a list of them: choose the aircraft first, and the buttons act on that one.

## New versions and new add-ons

You don't need to open this page to find out what is new. OrthoStreamXP looks shortly after its window opens, and every 6 hours while it stays open. Home then shows a notice with an **Open Add-ons** button, and a blue dot marks **Add-ons** in the sidebar, when:

- **an add-on you installed has a new version.** The notice and the dot go once you have updated it. An add-on you unpacked by hand is not checked, as its version is unknown.
- **a new plugin or livery was added to the list.** They go once you have opened this page.

Nothing is installed or updated until you click.

## Removing

The bin button on an installed card asks *Remove …?* on the card itself. **Remove** deletes the add-on's folder; for a plugin, that includes the settings it kept there. **Cancel** keeps it.

## When X-Plane is running

X-Plane loads plugins and liveries when it starts, so a change shows from its next start. A plugin can be installed while X-Plane runs, and the page reminds you of this. Close X-Plane before updating or removing a plugin. Plugin binaries must match your operating system and the architecture X-Plane runs as. Check each plugin's release for the supported platforms. Liveries are aircraft textures and use the same files on either platform. PilotTabletXP supports browser use on macOS, while its in-simulator tablet window requires Windows. [PilotTabletXP compatibility](https://github.com/flysimdev/PilotTabletXP#compatibility)

The page works whether OrthoStreamXP is running or stopped.

## Where the add-ons come from

The list comes from FlySimDev's add-ons collection on GitHub (the **Source** link at the bottom of the page), and each add-on from the newest release on its own GitHub page. The list is read when you open the page and kept for an hour; **Refresh** reads it again at once. The pictures are downloaded once and kept. An add-on is downloaded only when you click **Install** or **Update**.

Next: [Troubleshooting](troubleshooting.md)
