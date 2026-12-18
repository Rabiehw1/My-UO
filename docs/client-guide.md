# LordBritishKW Client guide

Choose the folder containing your Ultima Online data files in the launcher. Check the configured version against the installed Ultima Online client if the data fails to load. Report the LordBritishKW Client version shown at login and the UO data version separately when [reporting a problem](https://github.com/Rabiehw1/My-UO/issues).

Use the search field in Options to find a setting by its label.

## Controller

In Movement, enable controller input after connecting your gamepad. Adjust Mouse Sensitivity to change how quickly the pointer moves.

## Journal

Under Chat, choose the journal style, background color and opacity. Set the maximum number of journal entries to control how much text stays in view. Enable Save journal to file if you need a persistent record.

## Housing

Search for housing transparency in Misc. Adjust the transparency while standing near a house to check how much of the terrain behind it remains visible.

## Tooltips

Open Tooltip Overrides to match an item description and change how it displays. Test the matching rule against several items before applying a broad replacement. You can exclude mobiles from overrides.

## Paperdoll

Search for the modern paperdoll in Options. Switch between the alternate and original layouts and reopen the paperdoll to check the result.

## Scaling

Adjust global scaling in Video to resize the interface. Use the separate container scale if only item grids are too small.

## Grid containers

In Containers, enable grid containers and choose a scale for the item cells. Disable “Open new containers in the original view” to use the grid by default.

## Grid highlighting

Under Containers, add a highlight rule and select a color. Check a matching item and a nonmatching item in the same grid to verify the rule.

## Fonts

Open Fonts to choose a TrueType font for the journal. Test it with the characters used by your shard before changing other text settings.

## Spell indicators

Choose Import spell indicators and keep the value `bundled` to reload the defaults shipped with this version. This works offline. Entering a custom URL retrieves the supplied configuration instead. Importing replaces your current configuration.

## Legion scripts

The client installs its bundled editor stub into `LegionScripts/API.py` on the first world entry after a version change. Run `-updateapi` to refresh it offline. Keep your own code in a separate file.

Open the public script browser with `-sb` to see [project examples](script-examples). Review the example before running it. The [scripting API](../src/ClassicUO.Client/LegionScripting/docs/LegionAPI.md) lists the available methods.
