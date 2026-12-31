# Packages

[User guide](README.md) › Packages

OrthoStreamXP streams photos onto scenery packages: the ground's shape (the mesh) for each area. The **Packages** page has two ways to get them, one on each tab:

- **Build own packages** (the first tab): make tiles for streaming for any part of the world from X-Plane's own Global Scenery, world objects (buildings, forests, roads...) from OpenStreetMap, or both, here on your PC.
- **Download kubilus1 packages**: download the mesh of a whole region (Europe, North America...) made by AutoOrtho's author.

You can also use packages of your own. Whichever you use, keep each source in a folder of its own (see [One folder per source](#one-folder-per-source)).

## Build own packages

![The Build own packages tab: 9 tiles around Portland picked on the map, among tiles already built](images/packages-build.png)

Check what to make at the top, pick the tiles on the map, and build. **Tiles for streaming** and **World objects** work alone or together:

- **Tiles for streaming** (checked at first): the ground OrthoStreamXP covers with photos as you fly.
- **World objects**: buildings, forests, roads, railways, power lines and more, to stand on the tiles for streaming built here.

With both checked, the tiles for streaming also get better shores (see [Corrected water](#corrected-water)).

**How it works** opens a short guide with the steps and what each option is for; it can stay open while you build. Hold the mouse over a checkbox to read what it makes. **Options** opens the settings of what is checked.

![The options of the tiles for streaming and the world objects](images/packages-options.png)

### Tiles for streaming

The tiles for streaming are made from the Global Scenery installed with your X-Plane (the `X-Plane 12 Global Scenery` and `X-Plane 12 Demo Areas` folders). It is only read, never changed. Each 1° tile keeps X-Plane's relief, water and coastlines; its ground gets the photo textures, with finer photos near the runways, and X-Plane's roads, forests and buildings go into an overlay package beside it. A tile takes a few seconds to build. Choose your X-Plane folder in [Settings › Folders](settings.md#folders) first if the page asks for it.

**Folder of the tiles for streaming**, under **Options**, shows the folder their packages are built in. It is your scenery packages folder (see [Settings › Folders](settings.md#folders)) unless you choose another.

- **Choose…** picks another folder to build in.
- **Open** opens the folder in Explorer.
- **Stream from here** makes this folder your scenery packages folder, so OrthoStreamXP streams the packages built in it. It shows under the checkboxes only while the folder is a different one, and works while OrthoStreamXP is stopped. Until then the page warns that *OrthoStreamXP will not stream the packages built here*.

Keep this folder for the built packages only: don't build them into a folder with downloaded regions or packages from other tools (see [One folder per source](#one-folder-per-source)).

The packages are named after their continent and end in `_XP` (made from X-Plane's own scenery), so you can tell them from the downloaded regions (`OrthoStream_Eur`...). One overlay package holds the roads, forests and buildings of them all:

| Continent | Package |
|---|---|
| Europe | `OrthoGlobal_Europe_XP` |
| North America | `OrthoGlobal_NorthAmerica_XP` |
| South America | `OrthoGlobal_SouthAmerica_XP` |
| Africa | `OrthoGlobal_Africa_XP` |
| Asia | `OrthoGlobal_Asia_XP` |
| Australia and the Pacific | `OrthoGlobal_AustraliaPacific_XP` |
| Roads, forests and buildings | `OrthoGlobal_Overlays_XP` |

#### Corrected water

X-Plane's own lakes, rivers and coasts are coarse: beside the photos, the water often stops short of the shore or runs over the land. Build the tiles for streaming with **World objects** checked too, and they get the map's shorelines instead, by themselves:

- seas, lakes, rivers and harbours follow the shores in OpenStreetMap, and waters X-Plane lacks are added (from about 1000 m²);
- lakes are level, and rivers flow downhill evenly;
- a strip of sand softens the shore, and walls and quays get an edge of stone; docks, canals and buildings have neither.

The first build downloads the map of the region, the same one the world objects use: often 100 MB to 1 GB for a tile, once. After that, corrected water adds some 15 seconds to a tile, more where the map is large.

- **Tiles you built before** without world objects are built again, with corrected water, when you build them with both checked.
- **Tiles that have corrected water** keep it when you later build tiles for streaming alone.
- **If the map cannot be used** (no connection, or a coastline with gaps), the tile keeps X-Plane's own water and the log says why. A tile that already has corrected water keeps it.
- **World objects** built for such a tile follow its new shores by themselves. If you built its world objects before, build them again.
- At the border between a corrected tile and one that is not, the shores may not meet exactly. Build neighbouring tiles the same way.

### World objects

World objects are still in beta. Build the areas you fly: huge areas are not worth building yet, as later versions will improve the objects and you would build them all again.

World objects are made from OpenStreetMap, with trees where satellite measurements of their height show them. They are tested with tiles for streaming built here by OrthoStreamXP; with other packages, such as the downloaded kubilus1 (AutoOrtho) ones, they may not fit as well. They go into X-Plane's `Custom Scenery` folder as `OrthoLife_*` packages, one for each kind (buildings, forests, roads...), which hide X-Plane's own of that kind. OrthoStreamXP lists them in `scenery_packs.ini` in the order they need.

The landmarks that X-Plane brings itself stay: the Empire State Building, the Statue of Liberty and the others in its `X-Plane Landmarks` packages. No world object is built in their places, and OrthoStreamXP moves those packages above the world objects in the list, which would hide them otherwise. If you switch one of them on or off, build the tiles there again.

Large buildings follow the place too. Where the map doesn't say what their walls are made of, they get those usual in the country: brick, limestone and glass in North America, mostly white and cream in Brazil. At night some are nearly dark and others have many lit windows.

Churches follow the place: low and wide in North America, with domes in Greece, with onion domes in Ukraine, and so on. If the map says which faith a church belongs to, or how high it is, that counts first.

Under **Options**:

- **Tree detail** sets how many single trees are found, and how much is downloaded for a tile: from about 70 MB (coarse) to 1.8 GB (finest). Medium, about 200 MB, is chosen at first and suits most.
- **Buildings missing in OpenStreetMap** adds buildings that Microsoft and Google found on satellite pictures, where OpenStreetMap has none. It is off by default, and matters most in Latin America, Africa and Asia.
  - **Low** adds those from 100 m², **Medium** from 75 m² and **High** from 50 m². More buildings mean more for X-Plane to load and draw. Start with Medium in large cities, and choose Low if X-Plane runs slower.
  - They are downloaded once for a tile, up to several hundred MB. The download is the same for every level, so trying another one only builds the tile again.
  - Their heights are estimated, so tall buildings may come out too low. A few may not be buildings at all.
  - Build the tiles again after changing it. With **Off** the added buildings are gone again.
- **Lights on every road and railway** puts lamps along all roads and railways, open country included. It is off by default: then lamps stand only where the map says a road is lit, where houses stand, and on X-Plane's own lit streets. It means many more lamps, so X-Plane may run slower at night. Stretches that have lamps already get no more, bridges and tunnels get none, nor do private drives. Build the tiles again after changing it.
- **Rebuild unchanged tiles** makes everything anew. Otherwise only what changed is made again.
- **Downloaded maps**, **Downloaded tree heights** and **Downloaded extra buildings** show how much space the downloads take. They are kept for the next build. **Delete…** frees the space after you confirm: the tiles you built stay, and what a later build needs is downloaded again.

To bring world objects you built before up to date, click **Check for newer maps** under the map. It asks Geofabrik which built tiles have a newer map, without downloading it. Choose how much newer it has to be (there is a new map every day, whether or not anything changed in a tile), click **Pick these tiles**, and build as usual. Picking them replaces the tiles picked before, and building them downloads their newer maps. Every other build uses the maps you already have.

When an update of OrthoStreamXP improves the world objects themselves (its release notes say so), pick your tiles and build them again. You don't need **Rebuild unchanged tiles** or newer maps for that.

The maps and tree heights are downloaded once; a tile then takes a minute or so. Close X-Plane before you build world objects.

#### How long it takes

- **The first build** of an area takes the longest, because the maps, tree heights and extra buildings are downloaded. They are kept, so building the same area again is much quicker.
- **Your internet speed** decides most of the first build; a lower **Tree detail** downloads less. The data comes from free public servers, which can be slow or busy even when your connection is fast.
- **Your PC and the place** decide the rest: an older processor and large cities take longer. Try a few tiles first to see how long it takes for you.

#### Flying without them

To leave the world objects out for a while, switch their `OrthoLife_*` packages off on the [X-Plane Custom Scenery](custom-scenery.md) page. Each kind is a package of its own, so you can also switch off only the forests, for example.

### Picking the tiles

Only the tiles your X-Plane has scenery for can be picked; tiles of open sea cannot.

- **By region or country:** in the search above the map, type a continent, subregion, country, region or state, such as *Germany*, *Bavaria* or *Western Europe*, choose it in the list and click **Pick** (or press Enter). Every tile it touches that X-Plane has scenery for is picked, borders included, and the map shows them. **Unpick** drops its tiles again.
- **Along your flight:** type your SimBrief username or Pilot ID once under **Settings**, **Other**. Then choose above the map how many tiles either side of the route you want, and click **Get SimBrief route**. OrthoStreamXP reads your latest SimBrief flight plan, draws the route on the map and picks the tiles along the whole way, from departure to arrival. Tiles that already have everything checked at the top are left out, and the route's tiles take the place of those picked before. SimBrief is asked only when you click. To build tiles again that are built already, for example after an update, pick them on the map or by region instead.
- **On the map:** click a tile to pick or drop it, Shift+drag to pick a rectangle, Ctrl+drag to drop one. Drag to move the map and scroll to zoom. Zoomed in, the runways and the finer textures around them show. The buttons at the top right zoom in, zoom out and show the picked tiles.
- **Unpick All**, beside **Pick** and **Unpick**, drops every picked tile.

The legend at the top of the map shows the tiles **In X-Plane** (outlined), **Picked**, **Built**, **Building** and **Failed**, and the **Airports**. Zoomed in, the airports show their ICAO codes, those with the longest runways first; closer still, small airfields without one show the id X-Plane gives them. A tile shows as **Built** when it has everything checked at the top; one that is built and picked again is blue-green. Hovering over a tile names it, says which kinds it has, and names the package of its tile for streaming. At the map's bottom left, **Street map** shows OpenStreetMap under the tiles (downloaded as you look, kept for two weeks), and **City names** names the cities.

The page remembers the picked tiles for the next start.

### Building

Click **Build the picked tiles**. With corrected water, the map is read for all the tiles first. With both kinds checked, all the tiles for streaming are made first, then the world objects. The progress bar and the line beside the buttons show how far it is, and the tiles turn from **Building** to **Built** on the map. The list below the map logs each tile, and the same lines go to OrthoStreamXP's log.

- **Stop** ends the build. The tiles already built are kept. If you close the window during a build, OrthoStreamXP asks first, and keeps them too.
- **Building again** skips the tiles that are already up to date, so you can add more areas at any time.
- **While OrthoStreamXP runs**, you can build tiles for streaming, but they are streamed from its next start: stop and start OrthoStreamXP, with X-Plane closed.

The packages are made from your own X-Plane installation and are not for redistribution. World objects and corrected water use map data © OpenStreetMap contributors (ODbL) and tree heights © Meta and World Resources Institute (CC BY 4.0). Buildings missing in OpenStreetMap come from the Overture Maps Foundation (ODbL), with data from Microsoft and Google Open Buildings (CC BY 4.0).

## Download kubilus1 packages

![The Download kubilus1 packages tab: the regions to download, with their sizes](images/packages.png)

The meshes are downloaded from a public collection on [GitHub](https://github.com/kubilus1/autoortho-scenery). Six regions are offered:

| Region | Package | Download (with roads, forests and buildings) |
|---|---|---|
| Europe | `OrthoStream_Eur` | about 16 GB |
| North America | `OrthoStream_NA` | about 24 GB |
| South America | `OrthoStream_SA` | about 9 GB |
| Africa | `OrthoStream_Afr` | about 12 GB |
| Asia | `OrthoStream_Asi` | about 31 GB |
| Australia and the Pacific | `OrthoStream_AusPac` | about 6 GB |

The page shows the exact sizes of the current release.

### Tiles AutoOrtho lacks

AutoOrtho's collection is missing a few tiles, for example 9 in Oregon, around Portland and along the coast (North America) and one in Tonga
(Australia and the Pacific). OrthoStreamXP keeps these tiles in [its own collection](https://github.com/flysimdev/orthostreamxp-scenery).
It adds them to the region they belong to, so there is no extra package:

- **Installing a region** adds its missing tiles as part of the install.
- **A region you installed before** gets them when OrthoStreamXP starts, for example the first start after an update.
  Home shows the progress in the notice **Adding the tiles AutoOrtho lacks**, then **Tiles AutoOrtho lacks were added**.
  You can stream meanwhile; X-Plane then sees the new tiles from OrthoStreamXP's next start.
- **Until they are added**, the region shows **Update available** with the number of tiles, and **Update** downloads
  only those (about 225 MB for North America, about 2 MB for Australia and the Pacific), even while OrthoStreamXP runs.

The region's details on the **Download kubilus1 packages** tab list these tiles, for example *+ 9 tiles AutoOrtho lacks, from OrthoStreamXP*.

These tiles never replace a file of AutoOrtho's. If they cannot be downloaded, the region is installed without them, and
they are added at a later start.

### Where they go

Each region is installed as a package of its own in the **scenery packages folder** chosen in [Settings › Folders](settings.md#folders), shown at the top of the tab. **Open the folder** opens it in Explorer, and **Refresh** reads the folder and the list of releases again. Before you download a region, check that it is your folder for downloaded regions, not your own packages' folder or the one you build packages in. Don't have one yet? Choose a new, empty folder in [Settings › Folders](settings.md#folders), then install. Home warns that no scenery packages were found until the first region is in it.

Leave about 1.7 times the download size free on the drive: the files take more room once they are unpacked.

### Roads, forests and buildings

A square of a downloaded mesh no longer shows X-Plane's own roads, forests and buildings. **Roads, forests and buildings** downloads them with each region, into one shared package, `OrthoStream_Overlays`. Turn it off if another package of yours already brings them. The choice applies to the next region you install or update.

### Downloading, stopping and resuming

![Asia downloading, with its progress and speed](images/packages-downloading.png)

- **Install** starts the download. While one region downloads, the others wait: one install runs at a time. The progress and speed show under the region.
- **Stop** stops it. What was downloaded is kept: **Resume** continues from there, even after OrthoStreamXP was closed.
- A region is used from OrthoStreamXP's next start, and never half-installed: it appears in your packages folder only when all of it is there.
- When a newer release comes out, the region says **Update available**. Updating downloads it again in full. (An update that only adds the [tiles AutoOrtho lacks](#tiles-autoortho-lacks) downloads just those.)
- **Delete** removes the region and its roads, forests and buildings. Another region's stay. A region is up to two million
  small files, so this takes minutes: the row says how many are deleted so far.
- To fly without a region for a while, without deleting it, switch it off under **Scenery packages** on the Home page (see [Flying › Leaving a package out](flying.md#leaving-a-package-out)).

You can install a new region while OrthoStreamXP runs. Updating or deleting a region needs OrthoStreamXP stopped, because X-Plane has its files open while it runs. Adding the tiles AutoOrtho lacks is the exception: it only adds files, so it works while OrthoStreamXP runs.

## One folder per source

Keep the packages you build in a folder of their own, the downloaded regions in another, and the packages of each other tool (Ortho4XP, OrthoStudio XP, XPME, AutoOrtho) in theirs. For example:

```
D:\Scenery\OrthoGlobal\    <- the packages built in OrthoStreamXP
D:\Scenery\OrthoStream\    <- the regions downloaded in OrthoStreamXP
D:\Scenery\Ortho4XP\       <- your Ortho4XP tiles
D:\Scenery\OrthoStudio\    <- your OrthoStudio XP packages
```

Why:

- **No doubled scenery.** Packages from two sources for the same area bring two meshes, and often two sets of roads, forests and buildings, which can show twice. A downloaded region covers a whole continent, so it overlaps any package you build there.
- **Each tool keeps its own folder.** Ortho4XP, OrthoStudio XP and the others update and delete their packages in their folders. Mixed with packages from elsewhere, it is easy to delete or overwrite the wrong one, and hard to tell which tool a package (and a problem with it) comes from.
- **Easy to switch.** To fly with another source, choose its folder in [Settings › Folders](settings.md#folders) (or click **Stream from here** on the **Build own packages** tab), with the scenery stopped. Your packages stay as they are, and each keeps its textures in the cache.

OrthoStreamXP uses one scenery packages folder at a time, so you fly with one source at a time.

Next: [X-Plane Custom Scenery](custom-scenery.md)
