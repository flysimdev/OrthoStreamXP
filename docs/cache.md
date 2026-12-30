# Cache

[User guide](README.md) › Cache

The cache holds the pictures OrthoStreamXP downloads and the textures it builds. Areas you have flown before load from the cache at once, without the internet. Anything you delete is downloaded again the next time you fly there.

![The Cache page](images/cache.png)

## Folder and limit

- The top card shows the cache folder, how much it uses and the free space on that drive.
  - **Open folder** opens the cache folder in Explorer.
  - **Change folder** chooses another cache folder.
  - The round arrow refreshes the figures.
- **Cache limit** caps the space the textures may take: *No limit*, 25 GB, 50 GB, 100 GB, 200 GB, 500 GB or 1 TB. When the textures take more than the limit, OrthoStreamXP deletes the areas you flew longest ago as it starts or stops, until they take 90 % of the limit. The low-zoom base and the logs do not count and stay.

## Areas

The map shows each 1° × 1° area you have flown, pictured from its own textures. Faded squares were not flown for a month; the cache limit removes those first.

The map uses the full width of the window. Scroll to zoom in and out around the pointer, and drag to move the map. The buttons at its side zoom in, zoom out and **Show all areas**. Latitude and longitude lines, labelled along the top and left edges, help you find a place; they come closer together as you zoom in.

To free space by hand:

1. Click the areas you want to remove, or click **Select not flown for a month**.
2. Click **Delete selected**. OrthoStreamXP shows how much space the selected areas take and asks you to confirm. The textures are deleted in every quality. **Clear** empties the selection.

Areas can be deleted only while OrthoStreamXP is stopped, because X-Plane may be reading them.

## Imagery corrections

Stop streaming and close X-Plane before editing textures. Open **Replace imagery** to select textures on the map. Choose Bing, Esri, or an Esri Wayback release. Use **Live preview** to check the replacement, colour adjustments and blend before selecting **Save replacement**. Each selected texture uses the saved source at every level of detail. To use the same source for future downloads across an entire area, select **Use this source for entire selected areas, including future downloads**.

- **Deep imagery correction** searches more Wayback releases for parts of an image covered by clouds or their shadows. On the Cache page it processes selected areas. In **Replace imagery** it processes selected textures. With no selection it checks the cache.
- **Repair with selected source** tests the Wayback release you picked for cloud and shadow repair.
- **Remove auto correction** clears cloud and shadow repairs from the selected textures, including deep correction and repairs made with a selected release. **Reset to default** restores the default imagery source for the selection.
- **Manual correction** exports PNGs for editing. Keep the names and dimensions, then select the textures on the map and choose **Apply edits**. **Use as sample** exports reference PNGs. **Remove manual correction** removes the applied edits and their editable PNGs.

Provider selections and automatic repair decisions are stored separately from the texture cache. When a texture is downloaded again, OrthoStreamXP can reuse the saved repair if the source imagery still matches.

## By quality

![Cache by quality](images/cache-quality.png)

Each quality preset keeps its textures in its own folder, so switching presets never throws textures away. This list shows how much each one takes:

- **One row per preset you have flown with** (for example *Extra*), with its texture sizes and number of files. While OrthoStreamXP runs, the preset you fly with, the low-zoom base and the logs are marked **In use** and cannot be deleted. Delete a preset you no longer use to free its space.
- A preset used at a lower [resolution](settings.md#resolution) keeps those textures in a folder of their own, listed as, for example, *Ultra, Medium resolution*.
- When an update changes a preset's texture sizes (as 1.5.0 did), the textures built before it stay in their old folder. They are listed as a second row for the same preset, with the old sizes, and OrthoStreamXP no longer uses them, so you can delete that row.
- **Low-zoom base:** coarse pictures that distant scenery is drawn from. All presets share it. If you delete it, distant scenery is a plain colour at the start of a flight until these pictures are downloaded again.
- **Logs:** the log files of earlier runs.
- A folder left by an older version of OrthoStreamXP, from before each preset had its own folder, is listed too. OrthoStreamXP no longer uses it, so you can delete it.

Each row has a folder button that opens it in Explorer and a bin button that deletes it after you confirm.

The maps and tree heights that [world objects](packages.md#world-objects) are built from are not part of the cache. Delete them on the **Packages** page, under the Build tab's **Options**.

Next: [Packages](packages.md)
