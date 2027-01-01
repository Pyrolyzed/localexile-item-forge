# Item Forge

A [LocalExile](https://github.com/LocalExile/LocalExile) mod for changing the game's items, modifiers, maps, gems, passives
and characters in plain text files. Buff them, nerf them, rename them or bring back how they once were. No coding needed.

```toml
[uniques.kaoms_heart]
mods = [
    "+1000 to maximum Life",
    "10% increased Movement Speed",
]

[uniques.the_light_of_meaning]
limit = 2
radius = "very large"

[passives.resolute_technique]
effects = [
    "Your hits can't be Evaded",
    "10% increased Attack Speed",
]

[passives.avatar_of_fire]
effects = [
    "100% of Physical, Cold and Lightning Damage Converted to Fire Damage",
    "Deal no Non-Fire Damage",
]

[modifiers.IncreasedLife12]
effects = ["+(200-250) to maximum Life"]
weights = { body_armour = 500, ring = 100 }

[bases.diamond_flask]
effects = ["All hits are Critical Strikes", "30% increased Movement Speed"]

[item_types.abyss_jewel]
max_prefixes = 4
max_suffixes = 4

[item_skills.starfall]
attack_damage = 120
cooldown = 0.1
effects = ["Trigger this Skill on Melee Critical Strike", "Fires +40 Projectiles"]

[attributes.strength]
life = "1 per 1"
```

| | What you can change |
|---|---|
| Uniques | Modifiers and their rolls, random modifiers (Watcher's Eye), Foulborn versions, name, base, level, sockets, influence, art, and a jewel's limit and radius |
| Base items | Implicits, defences, damage, critical chance, attack speed, block, requirements, and all of flasks and tinctures |
| Item types | The most prefixes and suffixes (0-10) a rare item can have, for each type: wands, rings, abyss jewels, maps... |
| Item modifiers | Effects, rolls, weights, level and affix name of every prefix, suffix, implicit, enchantment and unique modifier, for all kinds of items |
| Map modifiers | The same for maps, Heist contracts, logbooks and other things that change an area |
| Scarabs | Effects, how many a map takes, the map level they need, how often monsters drop them |
| Attributes | What a point of Strength, Dexterity or Intelligence gives, and bonuses of your own for every so many points |
| Gems | Costs, damage, effects and other numbers at every level, quality, name, description, tags, skill types (which supports fit) |
| Item skills | The same numbers for skills only items give: Starfall, Penance Mark, aspects, aegises, harbingers, glove enchantments... |
| Passives | Small passives, notables and keystones of the skill tree, ascendancies, cluster jewels and Atlas tree |
| Masteries | What each choice of a mastery does |
| Base stats | Stats every character has of its own, for all classes or for one class or ascendancy |

## Install

You need LocalExile 0.9.0-beta or newer and [Waypoint](https://github.com/LocalExile/Waypoint), its launcher.

1. Close Path of Exile and stop LocalExile.
2. In Waypoint, open **Settings** and find **LECE (LocalExile Client Extender)**. If it isn't installed yet, click
   **Install & enable LECE**. With Item Forge installed, the server only lets you into the game with it.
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

Three things need a small change to LocalExile itself: editing Foulborn versions, changing the numbers of random, hidden and
enchant modifiers, and changing the numbers of some keystones, such as Pain Attunement's 30%. Skip this if you don't need them. You need [Git](https://git-scm.com/downloads) and the
[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

1. Close Path of Exile and stop LocalExile.
2. On this page, click **Code**, then **Download ZIP**, and extract it.
3. Open the extracted `core-patch` folder, right-click an empty spot and choose **Open in Terminal**.
4. Run this with the path of your own LocalExile folder:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install-core-patches.ps1 -LocalExile "C:\Path\To\LocalExile"
   ```

The patches fit LocalExile 0.9.0-beta and 0.9.1-beta. Run it again after every LocalExile update. Add `-Restore` to remove them.
If you run LocalExile from source, use `git apply` on `foulborn-overlay-hook.patch` and `keystone-numbers.patch` and build instead.
For source newer than 0.9.1-beta, take `main/keystone-numbers.patch`.

## Make your first change

1. Open `data\mods\itemforge\reference`. It lists everything that can be changed with its current values, in a folder
   for each kind. `reference\legacy` has past versions to copy from (see below).
2. Find the one to change and copy its `[header]` and the lines you want to edit.
3. Paste them into a new file in `data\mods\itemforge\edits`, such as `my-changes.toml`. The name must end in `.toml`.
4. Edit the lines and save. The server uses them within a few seconds.
5. Restart the game to see new effects, names, flavour texts, tooltips and roll ranges (Alt).

Lines you leave out keep the game's values. A list such as `mods` or `effects` replaces the whole list, so keep the lines
you still want. `edits\example.toml.txt` explains every setting with examples.

Write effects as the game words them. Any effect of the game works on any modifier, implicit, flask, unique, gem or passive.
Words that aren't quite the game's are refused, with the nearest that is.

If you make a mistake, that entry keeps the game's values and the main menu shows the file and line to fix. The pop-up needs
DirectX 12 or Vulkan; the server log always has it.

### Past versions

`reference\legacy` has how things were before, ready to copy: about 1,400 versions of uniques, gems league by league since
3.9, keystones, notables and ascendancies since 2.6, and masteries since 3.16. `gems\before_release.toml` has gems that were
shown with other numbers than they came out with, such as Kinetic Rain. What the game can't do any more is there as a comment.

## Good to know

- Items you already have keep their modifiers and rolls, also when you give a modifier other effects: only new ones get those.
- A jewel's `limit` counts for the jewels you have, in the game after a restart (the second one right after
  installing or updating Item Forge). Timeless and Survival jewels can't have one.
  Its `radius` is small (800), medium (1200), large (1500), very large (2000) or massive (2400, the most); a jewel you
  have gets it from a Divine Orb. Thread of Hope, Timeless Jewels and Impossible Escape keep theirs.
- Items you already have take the new defences, damage, block and flask numbers of their base; their implicits keep what they rolled.
- A modifier's change counts for everything that has it. To change it on one unique only, write it in `[uniques]`. An
  implicit given other numbers in `[bases]` changes on every base that shares it, and the server log says which.
- `[item_types]` limits count for rare drops, currency and crafting. If both together are higher than the game's, new and rerolled
  items get that many more modifiers. If they are lower, items just never go over them. A base that allows more or fewer by
  itself, such as Simplex Amulets, does so from your limit. Cluster jewels go with jewels.
- Some things don't go by those limits:
  - Magic items can have one prefix and one suffix, and keep them when made rare.
  - What an essence, Awakener's Orb or veiled item guarantees comes even past the limit.
  - Genesis Tree items get no extra modifiers, and Eldritch Chaos Orbs, the Recombinator and Rog's rerolls of one side give at
    most three of a kind. Exalted Orbs can add the rest.
  - Items with a number of their own keep it, such as eight-modifier corrupted maps. Maps that always have six fill
    your limits instead.
  - Merrick's Ducat takes abyss jewels with four modifiers or fewer and adds one, up to three of a kind, whatever your limits.
- With both limits at 0, a rare has no prefixes or suffixes, and currency such as an Orb of Alchemy is still used up.
- `weights` are for drops, currency and unveiling. The crafting bench and essences have none, but take new numbers.
- A modifier's `level` also sets the character level its items need (4/5 of it), for items you have too.
- What a league adds to an area by itself keeps the game's numbers and weights, even where the game then shows yours: Delirium,
  Ritual, Betrayal, Expedition relics and logbook implicits, Heist wings, strongboxes, Labyrinth and an area's own modifiers.
  Those of eldritch altars can't be changed.
- A base can't get a kind of defence or damage it doesn't have. An implicit can give it some.
- The game knows every effect, but the server doesn't use all of them everywhere: a map effect does nothing on a ring. Try it.
- Where several of the game's stats have the same words, Item Forge takes what fits best. If two fit equally, the server log
  says which it took, and `stats` can name the other.
- Items with an effect of your own need Item Forge. **Before you remove or disable it, get rid of those items**: LocalExile doesn't
  load a character or stash with a modifier it doesn't know. Installing Item Forge again brings them back.
- Such effects also need the game in English: in other languages the client doesn't know them.
- There is room for 1,024 effects of your own. When it is full, the one unused for longest makes way and the server log says so.
- The crafting bench and essence tooltips can still show a modifier's old effects.
- What the game makes from a modifier by its name goes without the new effects: an Orb of Conflict does nothing to an Eldritch
  implicit that has some. An Orb of Dominance does nothing to items you already have with a modifier you gave other effects.
- An implicit you list in `[bases]` stays as the game has it, even if `[modifiers]` gives that modifier other effects.
- The first time you give a flask another effect, its buff shows it from the second start of the game on.
- If the server stops with "Rebuild the merged cache", disable and enable Item Forge in Waypoint: it then makes those files again.
- `drop_weight` of scarabs only counts for monsters, not for chests, shops or rewards.
- Mercenaries and golems have attribute bonuses of their own. Of `[attributes]`, mercenaries only take the melee damage.
- Where another mod gives a base item its own defences, damage or flask effects, those win over yours.
- New affixes, base items, gems and passives can't be added, and a gem or passive only does what the game already has rules for.
- A gem's `tags` decide which gem level bonuses count for it, `skill_types` which supports fit. They don't change the
  skill's own numbers or give it new behaviour. Restart the game after changing them.
- `skill_types` can't add or remove Projectile or Pact, nor a few others on some bow and wand skills. Types such as Channel or
  Trapped can stop a skill from working: the server log warns you, and LocalExile needs a restart after you undo one.
  Monsters and mercenaries that use the same skill change too.
- A skill an item shares with a gem changes with the gem, in `[gems]`. Death Aura and Blinding Aura are there too.
  The other skills items give are in `[item_skills]`. Skills only passives give can't be changed, nor supports only items give and
  the skills those bring (Doom Blast).
- LocalExile plays some triggered item skills with an area or timing of its own (the bursts of Shield Shatter, Penance Mark's one
  second between phantasms). Those can't be changed, whatever the skill's text says: damage, cooldown and projectiles usually can.
  Unseen Strike, Summon Void Spawn and Feast of Flesh also keep their own timers, so a cooldown does nothing for them.
- The chance to trigger an item's skill is in some cases the item modifier's, not the skill's: change it in `[uniques]` or `[modifiers]`.
- Drops, shops, vendor recipes, divination cards and crafting still go by the game's own gem tags.
- A keystone's own numbers can change too, as whole numbers: write its lines as the game has them, with yours. This works for
  Ancestral Bond, Avatar of Fire, Crimson Dance, Divine Shield, Eldritch Battery, Elemental Equilibrium, Ghost Dance, Glancing
  Blows, Hollow Palm Technique, Magebane, Mind Over Matter, Minion Instability, Runebinder, Solipsism, Versatile Combatant, Wicked
  Ward and, in LocalExile newer than 0.9.1-beta, Lone Messenger. Some numbers only go up, such as Divine Shield's 3%; a mistake
  message says how far.
- With the core patch this also works for Acrobatics, Arrow Dancing, Blood Magic, Call to Arms, Disciple of Kitava, Elemental
  Overload, Eternal Youth, Hex Master, Imbalanced Guard, Lethe Shade, Nature's Patience, Pain Attunement, Point Blank, Precise
  Technique, Roiling Tempest, Supreme Ego, The Agnostic, The Impaler, Veteran's Awareness, Voracious Flame and Wind Dancer, and for
  the other numbers of Crimson Dance, Ghost Dance, Hollow Palm Technique and Versatile Combatant. Chaos Inoculation's can't change.
- A keystone's changed numbers count wherever you have it from, also from an item, whose own tooltip keeps the game's text.
  Mercenaries and minions that have the keystone themselves mostly use the game's numbers, but not for the Energy Shield recharge
  of Eldritch Battery and Wicked Ward, nor for some of the numbers that need the core patch. With Versatile Combatant, no more than 80% maximum Chance to Block is possible.
- Which choices a mastery offers, the Genesis Tree, timeless jewels, Impossible Escape and That Which Was Taken can't be changed.
- Changed names and flavour texts of uniques and gems, gem tags and skill types, and changed mastery tooltips and keystone numbers, only show in English.
  So may the names, texts and roll ranges of modifiers, base items, scarabs and attributes: the server uses them in any language.
- `[player]` stats count like the class's own life and attributes, not as a buff. The character sheet shows the totals.
- A mod that multiplies masteries (Pyro's Tweaks) multiplies edited choices too, in game and in their tooltips.
- While Pyro's Tweaks changes passives (its multipliers, Genesis Tree or Restored Nerfs), a changed passive's tooltip shows
  from the second start of the game on. The same goes for the first start after adding or removing Raider Ascendancy.
- Holding Alt shows your range from the second start after a change on. For a unique's modifier that other uniques have too, it
  shows the game's range, or the one of `[modifiers]`. Items and Divine Orbs always use yours.

## evryBuild

Item Forge also leaves your changes for evryBuild Sync, a mod that isn't out yet: with it, evryBuild (Path of Building for LocalExile)
will calculate with most of them. The Atlas tree and maps aren't covered.

## Build

`.\build.ps1` needs the .NET 10 SDK and LECE's `LocalExile.Client.Sdk.dll`. It writes `out\itemforge` for
**Install from folder…** and the release zip. `tools/legacy/build-legacy.ps1` makes most of
`reference/legacy` from a clone of Path of Building, and `tools/gen_effect_rows.py` the empty modifiers that new effects go into.

## License

Public domain, under the [Unlicense](LICENSE), except:

- `core-patch/*.patch` change LocalExile's source, so they stay under LocalExile's GPL-2.0 license.
- `mods/itemforge/reference/legacy` is made from the data of [Path of Building Community](https://github.com/PathOfBuildingCommunity/PathOfBuilding),
  under its MIT license, which its README.txt has. The game's texts belong to Grinding Gear Games.
