# Item Forge

A [LocalExile](https://github.com/LocalExile/LocalExile) mod for changing the game's uniques, gems, passives and your
characters' own base stats in plain text files. Buff them, nerf them, rename them or give them modifiers from other items. No coding needed.

```toml
[uniques.kaoms_heart]
mods = [
    "+1000 to maximum Life",
    "10% increased Movement Speed",
]

[passives.resolute_technique]
effects = [
    "Your hits can't be Evaded",
    "10% increased Attack Speed",
]

[player]
effects = ["+50 to maximum Life"]
```

| | What you can change |
|---|---|
| Uniques | Modifiers and their rolls, random modifiers (Watcher's Eye), Foulborn versions, name, base, level, sockets, influence, art |
| Gems | Costs, damage, effects and other numbers at every level, quality, name, description, tags, skill types (which supports fit) |
| Passives | Small passives, notables and keystones of the skill tree, ascendancies, cluster jewels and Atlas tree |
| Masteries | What each choice of a mastery does |
| Base stats | Stats every character has of its own, for all classes or for one class or ascendancy |

## Install

You need LocalExile 0.8.0-beta or newer and [Waypoint](https://github.com/LocalExile/Waypoint), its launcher.

1. Close Path of Exile and stop LocalExile.
2. In Waypoint, open **Settings** and find **LECE (LocalExile Client Extender)**. If it isn't installed yet, click
   **Install & enable LECE**. Item Forge needs it to show your changes in the game.
3. Open **Mods**, then the **Browse** tab.
4. Click the **⋮** button and choose **Add repository…**
5. Paste this address and confirm. Waypoint warns you that the repository isn't an official one.

   ```
   https://github.com/Pyrolyzed/localexile-item-forge
   ```

6. Find **Item Forge** in the list and click **Install**.
7. Open **My Mods** and check that the box next to Item Forge is ticked.
8. Start the game from Waypoint and wait for the login screen. Item Forge now creates its files in your LocalExile folder,
   under `data\mods\itemforge`.

To update, click **Update** next to Item Forge in **My Mods**. Your edits are kept.

### Without adding the repository

1. Download `itemforge-<version>.zip` from the [latest release](https://github.com/Pyrolyzed/localexile-item-forge/releases/latest).
2. Extract it into a new, empty folder named `itemforge`.
3. In Waypoint, open **Mods**, then **My Mods**. Click **⋮**, choose **Install from folder…** and pick that folder.
4. Continue from step 7 above.

### Optional: core patch

Two things need a small change to LocalExile itself: editing Foulborn versions, and changing the numbers of random, hidden
and enchant modifiers. Skip this if you don't need them. You need [Git](https://git-scm.com/downloads) and the
[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

1. Close Path of Exile and stop LocalExile.
2. On this page, click **Code**, then **Download ZIP**, and extract it.
3. Open the extracted `core-patch` folder, right-click an empty spot and choose **Open in Terminal**.
4. Run this with the path of your own LocalExile folder:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install-core-patches.ps1 -LocalExile "C:\Path\To\LocalExile"
   ```

Run it again after every LocalExile update. Add `-Restore` to remove the patch. If you run LocalExile from source, use
`git apply` on `foulborn-overlay-hook.patch` and build instead.

## Make your first change

1. Open `data\mods\itemforge\reference`. It lists every unique, gem, passive and mastery choice with its current values,
   and the classes' base stats.
2. Find the one to change and copy its `[header]` and the lines you want to edit.
3. Paste them into a new file in `data\mods\itemforge\edits`, such as `my-changes.toml`. The name must end in `.toml`.
4. Edit the lines and save. The server uses them within a few seconds.
5. Restart the game to see new names, flavour texts, and gem and passive tooltips.

Lines you leave out keep the game's values. A list such as `mods` or `effects` replaces the whole list, so keep the lines
you still want. `edits\example.toml.txt` explains every setting with examples.

If you make a mistake, that entry keeps the game's values and the main menu shows the file and line to fix. The pop-up needs
DirectX 12 or Vulkan; the server log always has it.

## Good to know

- Items you already have keep their modifiers and rolls.
- New modifiers, gems and passives can't be made, and a gem or passive only does what the game already has rules for.
- A gem's `tags` decide which gem level bonuses count for it, `skill_types` which supports fit. They don't change the
  skill's own numbers or give it new behaviour. Restart the game after changing them.
- `skill_types` can't add or remove Projectile or Pact, nor a few others on some bow and wand skills. Types such as Channel or
  Trapped can stop a skill from working: the server log warns you, and LocalExile needs a restart after you undo one.
  Monsters and mercenaries that use the same skill change too.
- Drops, shops, vendor recipes, divination cards and crafting still go by the game's own gem tags.
- Which choices a mastery offers, the Genesis Tree, timeless jewels, Impossible Escape and That Which Was Taken can't be changed.
- Changed names and flavour texts of uniques and gems, gem tags and skill types, and changed mastery tooltips, only show in English.
- `[player]` stats count like the class's own life and attributes, not as a buff. The character sheet shows the totals.
- A mod that multiplies masteries (Pyro's Tweaks) multiplies edited choices too, in game and in their tooltips.
- Holding Alt can show a different range than the one you set. Items and Divine Orbs use yours.

## Build

`.\build.ps1` needs the .NET 10 SDK and LECE's `LocalExile.Client.Sdk.dll`. It writes `out\itemforge` for
**Install from folder…** and the release zip.

## License

Public domain, under the [Unlicense](LICENSE), except `core-patch/*.patch`: they change LocalExile's source, so they stay
under LocalExile's GPL-2.0 license.
