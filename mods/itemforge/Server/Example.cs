namespace ItemForge;

/// <summary>edits/example.toml.txt: every setting of everything that can be edited. A line that starts with a single # is an example that works
/// once the # is gone; ## starts an explanation.</summary>
public static class ExampleFile
{
    public const string Text = """"
        ## ITEM FORGE: EVERYTHING AN EDIT CAN CONTAIN
        ##
        ## The server doesn't read this file and writes it again at every start, so keep nothing of your own in it.
        ## Put your changes in your own file in this folder with a name that ends in .toml (any name, any number of files).
        ##
        ## - Every unique with its current values is in ../reference/uniques, one file for each kind of item, and every gem
        ##   in ../reference/gems,
        ##   every skill only items give in ../reference/item_skills, every passive in ../reference/passives, every mastery
        ##   choice in ../reference/masteries.
        ##   Base items, modifiers, map_modifiers, scarabs and attributes have a folder each too. ../reference/legacy has how
        ##   uniques, gems, passives and masteries were in past versions of the game.
        ##   Copy the [header] and only the lines to change: a line left out stays as the game has it.
        ## - A saved file applies within a few seconds. title, flavor_text and what the tooltip of a gem or passive says show
        ##   after the game is restarted.
        ## - Items you already have keep their modifiers and rolls; new ones get the change. title, flavor_text and
        ##   level_requirement also change on the items you have.
        ## - A unique, gem or passive with a mistake stays as the game has it, and the mistake is shown at the main menu.
        ## - Below, ## starts an explanation and a single # an example: remove that # from every line of it to use it.

        ## ==== A SMALL EDIT ==========================================================================================

        [uniques.darkness_enthroned]
        title = "Darkness Unbound"
        level_requirement = 30
        mods = [
            "Has 1 Abyssal Socket",
            "(75-150)% increased Effect of Socketed Abyss Jewels",
            "+(60-80) to maximum Life",
        ]

        ## ==== EVERY SETTING =========================================================================================

        ## The header is the unique's name in small letters, _ for spaces, no apostrophes: Kaom's Heart is kaoms_heart.
        ## When several uniques share a name, the others have their base added; the reference files have the exact header.
        ## Each unique can be written once, in one file.
        #[uniques.starforge]

        ## title: the name shown. Capitals are kept. It changes on every unique of that name.
        #title = "Starforge Reborn"

        ## base: the base type, by its name. It brings its own size, damage or defences, implicits and attribute
        ## requirements. Uniques that have variants can't change theirs.
        #base = "Exquisite Blade"

        ## item_level: 1 to 100. Only for where nothing else sets one: a drop has the item level of what dropped it.
        #item_level = 86

        ## level_requirement: 0 to 100.
        #level_requirement = 60

        ## influence: any of "Shaper", "Elder", "Crusader", "Redeemer", "Hunter", "Warlord". [] removes it.
        #influence = ["Shaper", "Elder"]

        ## tags: "corrupted" and "mirrored" are the only two. [] removes them. Fractured is set on a modifier (see below).
        #tags = ["corrupted"]

        ## implicits: the list replaces the base's implicits. [] removes them all.
        #implicits = [
        #    "(30-50)% increased Global Physical Damage",
        #]

        ## enchants: shown as enchantments. Other numbers than the game's own need the core patch (see the mod's README).
        #enchants = [
        #    "10% increased Movement Speed",
        #]

        ## sockets: 0, 1, 2, 3 or 6, at most what the item can hold. The game has no modifier for 4 or 5.
        ## white_sockets: true makes them all white; it can't go with linked. Other colours can't be chosen.
        #sockets = 6
        #white_sockets = true

        ## mods: the list replaces ALL of the unique's modifiers, so repeat the ones to keep. [] removes them all.
        #mods = [
        #    "(500-600)% increased Physical Damage",
        #    "+(90-100) to maximum Life",
        #    "+1 to Level of all Skill Gems",
        #]

        ## flavor_text: use three quotes for several lines.
        #flavor_text = """
        #The end is written
        #into the beginning."""

        ## item_art: another item's art, as item_art in the reference files has it. The 3D model comes with it.
        ## item_art and flavor_text can't both change on one unique.
        #[uniques.headhunter]
        #item_art = "Art/2DItems/Belts/DarknessEnthroned"

        ## linked: true gives the most sockets the base can have at this item level, all linked. With sockets it only works
        ## when that is the number asked for. The sockets can then not be changed with currency.
        #[uniques.belly_of_the_beast]
        #linked = true

        ## limit: how many of this jewel can be on your passive tree, 1 to 100, for a jewel the game has no limit for too. It
        ## counts for the jewels you have. The game itself lets you after a restart. Timeless and Survival jewels count together
        ## and can't have one.
        #[uniques.the_light_of_meaning]
        #limit = 2

        ## radius: "small" (800), "medium" (1200), "large" (1500), "very large" (2000) or "massive" (2400, the most).
        ## Thread of Hope's rings can't change. A jewel you have gets it from a Divine Orb.
        #[uniques.unnatural_instinct]
        #radius = "very large"

        ## ==== MODIFIERS =============================================================================================

        ## Used in mods, implicits and enchants. Any modifier of the game or of another mod works on any unique, as many as
        ## you like. Write it as the item shows it; the numbers can be anything. Lines that the
        ## game has on no one modifier together, or only on something else than items, work too.
        #[uniques.mageblood]
        #mods = [
        ## A fixed number, and a range that is rolled on each item:
        #    "20% increased Movement Speed",
        #    "+(50-100) to maximum Life",
        #    "(10-25)% increased Damage",
        ## Several numbers:
        #    "Adds (10-15) to (20-30) Fire Damage to Attacks",
        ## The long form { } takes these flags, in any combination that makes sense:
        ##   mod       = "..."   the text
        ##   id        = "..."   the game's own id of one exact modifier, for when several read the same. With id, mod can be
        ##                       left out to keep the game's numbers. The reference files show ids where they are needed.
        ##   fractured = true    a fractured modifier. Only in mods; fractured ones are listed first on the item.
        ##   hidden    = true    works but isn't shown. In mods or implicits. Other numbers need the core patch.
        #    { mod = "+(30-40) to Strength", fractured = true },
        #    { mod = "+(60-80) to maximum Mana", id = "IncreasedMana6" },
        #    { id = "IncreasedLife7" },
        #    { mod = "10% increased Attack Speed", hidden = true },
        #]

        ## ==== RANDOM MODIFIERS ======================================================================================

        ## Some uniques take some of their modifiers from a list, as Watcher's Eye does. Each [[...random]] is one such
        ## list. Writing one replaces all the unique has; random = [] under its [header] removes them. This one always has
        ## one modifier of its own and 3 of the 4 in the list:
        ##   count            how many of the list each item gets
        ##   high_level, high_level_count   from this item level on it gets that many instead
        ##   section          "implicit" or "enchant" when they go there instead of the normal modifiers
        ##   modifiers        the list. The long form takes weight = 3: three times as likely as one with weight 1
        ## Other numbers than the game's own need the core patch.
        #[uniques.the_anvil]
        #mods = ["+(100-200) to maximum Life"]
        #[[uniques.the_anvil.random]]
        #count = 3
        #modifiers = [
        #    "+(30-40) to Strength",
        #    "+(30-40) to Dexterity",
        #    "10% increased Movement Speed",
        #    { mod = "(20-30)% increased Damage", weight = 3 },
        #]

        ## ==== FOULBORN ==============================================================================================

        ## foulborn: what the Foulborn version of a unique can have instead of its own modifiers. The list replaces the
        ## game's; [] means it has no Foulborn version. replaces is one of the unique's modifiers (its new text when mods
        ## changes it). Uniques of one name share it. Needs the core patch.
        #[uniques.abyssus]
        #foulborn = [
        #    { replaces = "+(20-25) to all Attributes", with = "+(150-200) to maximum Life" },
        #]

        ## ==== GEMS ==================================================================================================

        ## Skill and support gems, by the name the gem has: Vaal gems and transfigured gems have a header of their own.
        ## ../reference/gems appears once the game has been started with Item Forge. A change counts for gems you have.
        ##
        ## Every number can be different at each level. All of these work for any of them:
        ##   cast_time = 0.5                          the same at every level
        ##   crit_chance = "(5-9)"                    even steps from level 1 to the gem's highest level by itself (20 for
        ##                                            most), and on at the same pace for levels from modifiers
        ##   crit_chance = { 1 = 5, 10 = 6, 20 = 9 }  these levels, with even steps between them
        ##   crit_chance = [5, 5, 5.1, 5.3]           uneven steps: one number for each level (here 4; a gem has 20, or 40 with
        ##                                            the levels from modifiers)
        ## In a text, even steps stand in it: "Deals (10-200) to (20-400) Fire Damage". For uneven ones write # for each
        ## number and give values in the same order, each as any of the above:
        #[gems.fireball]
        #name = "Ball of Fire"
        #description = "Throws a ball of fire that explodes."
        ## cost: "... Mana", "... Life", "... Energy Shield", "... Rage", "...% Mana", "... Mana per second" and the like.
        ## Two costs: ["5 Mana", "5 Life"]. None: "none".
        #cost = "(5-20) Mana"
        #level_requirement = "(1-70)"
        ## Seconds; attacks take theirs from the weapon.
        #cast_time = 0.6
        #crit_chance = "(6-9)"
        ## % of added damage it uses, and for attacks attack_damage and attack_speed: % of the weapon's.
        #added_effectiveness = "(300-490)"
        ## tags: what the gem says it is, which decides the bonuses that count for it, as "+1 to Level of all Fire Skill
        ## Gems". A list replaces them all; add and remove change only those. The ones in small letters aren't shown on the
        ## gem. Bonuses for Strength, Dexterity or Intelligence gems go by the gem's colour, which can't be changed; the
        ## tags "strength", "dexterity" and "intelligence" only add those to "Socketed Strength Gems" and the like. The
        ## transfigured versions of a Vaal gem change with it and keep the tags only they have, unless remove names them.
        ## The tag Exceptional counts for the gem's level; drops, shops and crafting go by the game's own. Brandsurge's
        ## explosion on a brand deals the elements the brand's tags name.
        #tags = { add = ["Cold"], remove = ["Fire"] }
        ## skill_types: what the game takes the skill for, first of all which supports fit. For attacks also whether
        ## "increased Area Damage" and the like count; spells go by their stats for that, as "is_area_damage". Written as
        ## tags are; the reference files show the names. They say what a skill is and don't give it anything new: Cold
        ## doesn't change its damage (effects does). Area also decides how far a melee attack reaches. Types that go with
        ## how a skill works (Channel, Trapped, SummonsTotem, Vaal...) can stop it, or a monster's or mercenary's version of
        ## it, from working: the server log warns of all that might, and LocalExile needs a restart after undoing one.
        ## Projectile and Pact can't be added or removed. Skills that fire the weapon's own projectiles, as Frenzy and many
        ## bow skills do, need Attack and none of Area, Channel, Rain, Melee and Vaal: a change that turns that on or off is
        ## a mistake. Monsters and mercenaries with the same skill, and a few gems that share it, change too. Supports have
        ## no skill_types. Restart the game after a change to tags or skill_types.
        #skill_types = { add = ["Cold"], remove = ["Fire"] }
        ## effects: the list replaces all of the gem's lines, so repeat the ones to keep. A line is any the game has for
        ## skills; whether the skill uses it is up to the game.
        #effects = [
        #    "25% chance to Ignite enemies",
        #    { text = "Deals # to # Fire Damage", values = [{ 1 = 10, 10 = 200, 20 = 2000 }, { 1 = 20, 10 = 300, 20 = 3000 }] },
        #    "Base radius is (1-2) metres",
        #]
        ## quality_effects: the same, worded for 20% quality. Only for gems that have some already.
        #quality_effects = ["10% increased Fire Damage"]
        ## stats and quality_stats: what the game has no words for, by its id. Only the ones written change. 0 turns one off.
        #stats = { "base_is_projectile" = 1 }

        ## Others: cooldown and soul_gain_prevention (seconds), uses, attack_time (seconds), mana_reservation,
        ## mana_reservation_percent, life_reservation, life_reservation_percent, vaal_souls, vaal_uses.
        #[gems.added_fire_damage_support]
        ## Supports: % of the skill's cost.
        #cost_multiplier = 110

        ## ==== SKILLS OF ITEMS =======================================================================================

        ## Skills only items give: Starfall, Penance Mark, aspects, aegises, harbingers, the enchantments of gloves and so on.
        ## ../reference/item_skills has them all with the items they are on and the level those give. They are written as gems
        ## are, without level_requirement, tags and quality. Where the game has one level only, give one number. The header can
        ## also be the skill's id ([item_skills.TriggeredStarfall]). A change counts for every item with the skill.
        #[item_skills.penance_mark]
        #cost = "10 Mana"
        #effects = [
        #    "Can be Attached for a total Duration of 6 seconds",
        #    "Cursed Enemies spawn 4 Shackled Phantasms when Hit, no more than once per second.",
        #]
        #[item_skills.starfall]
        #cooldown = 0.1
        #attack_damage = 120
        #effects = ["Trigger this Skill on Melee Critical Strike", "Fires +40 Projectiles"]

        ## ==== PASSIVES ==============================================================================================

        ## Small passives, notables and keystones of the skill tree, the ascendancies and bloodlines, cluster jewels and the
        ## Atlas tree. Those of Legacy of Phrecia are in phrecia_ files of their own. Keystones and notables go by name; small ones, and names that several share, by the game's id, as
        ## their header in ../reference/passives has it.
        #[passives.resolute_technique]
        #name = "Irresolute Technique"
        ## effects: the list replaces all of the passive's lines, so repeat the ones to keep. A line is any the game has for
        ## passives or items. Numbers are fixed, without ranges, and a passive holds 5 of them.
        #effects = [
        #    "Your hits can't be Evaded",
        #    "10% increased Attack Speed",
        #]
        ## A keystone's own numbers: its lines as the game has them, with yours. Some are fixed; a mistake message says which.
        #[passives.avatar_of_fire]
        #effects = [
        #    "100% of Physical, Cold and Lightning Damage Converted to Fire Damage",
        #    "Deal no Non-Fire Damage",
        #]
        ## The text under the effects, which keystones have.
        #flavor_text = "Strike true, and fast."
        ## The icon of any passive, as its entry has it.
        #icon = "Art/2DArt/SkillIcons/passives/KeystoneAcrobatics.dds"

        ## Skill points it gives when taken (0-100).
        #[passives.shield_mastery34]
        #points = 1

        ## stats: what the game has no words for, by its id, as for gems.
        #[passives.lava_lash]
        #stats = { "melee_splash_area_of_effect_+%" = 30 }

        ## Some do something else in Ruthless. That part stands by itself, with name, effects, stats and points.
        #[passives.underground_kingdom.ruthless]
        #effects = ["Your Maps have +5% chance to contain an Abyss"]

        ## A cluster jewel's small passives: every jewel with that theme changes.
        #[passives.affliction_axe_and_sword_damage]
        #effects = ["20% increased Damage with Axes", "20% increased Damage with Swords"]

        ## ==== MASTERIES ===========================================================================================

        ## What a choice of a mastery does, by the game's id, as ../reference/masteries has it. effects and stats work as for
        ## passives; a choice holds 3 numbers. Which choices a mastery offers stays.
        #[masteries.Life3]
        #effects = ["+50 to maximum Life"]

        ## ==== BASE STATS OF THE CHARACTERS ==========================================================================

        ## Stats every character has of its own, as it has its class's 38 life and its attributes: no buff, item or
        ## passive. They count with everything else and the character sheet shows the totals. ../reference/player lists the
        ## classes and ascendancies.
        #[player]
        #effects = ["+50 to maximum Life", "+10% to all Elemental Resistances"]
        #stats = { base_maximum_mana = 20 }
        ## More for one class or one ascendancy, on top of [player].
        #[player.marauder]
        #effects = ["+20 to Strength"]
        #[player.necromancer]
        #effects = ["+1 to maximum number of Raised Zombies"]

        ## ==== ATTRIBUTES ============================================================================================

        ## What the attributes give. "1 per 2" is 1 for every full 2 points, 3 alone is 3 for each point, 0 is nothing.
        ## life, accuracy and mana are flat amounts; melee_physical_damage, evasion and energy_shield are percentages.
        #[attributes.strength]
        #life = "1 per 1"
        #melee_physical_damage = "1 per 5"
        ## More of them: effects (or stats) once for every full so many points. They can't raise attributes.
        #[[attributes.strength.bonus]]
        #per = 50
        #effects = ["1% increased Attack Speed"]
        #[attributes.dexterity]
        #accuracy = 3
        #evasion = "1 per 5"
        #[attributes.intelligence]
        #mana = "1 per 2"
        #energy_shield = "1 per 5"

        ## ==== BASE ITEMS ============================================================================================

        ## Every base of weapons, armour, jewellery, jewels, flasks and tinctures, by name as in ../reference/bases. It can
        ## only have what its entry there has: a sword gets no armour. [100, 120] is rolled on each item.
        #[bases.vaal_regalia]
        #level = 60
        #str_requirement = 0
        #dex_requirement = 0
        #int_requirement = 150
        #energy_shield = [200, 240]
        #[bases.exquisite_blade]
        #physical_damage = [60, 110]
        #critical_chance = 6.5
        #attacks_per_second = 1.4
        #range = 14
        #[bases.titanium_spirit_shield]
        #block = 28
        #[bases.divine_life_flask]
        #life = 3000
        #duration = 5
        #charges_per_use = 10
        #max_charges = 50
        ## effects: what a utility flask gives while it lasts, any effect the game has. The list replaces its own, so repeat
        ## the ones to keep.
        #[bases.diamond_flask]
        #effects = ["All hits are Critical Strikes", "30% increased Movement Speed"]
        ## implicits: the list replaces the base's own, and any effect works. One the base has already, with other numbers,
        ## changes on every base that shares it. Several lines of one implicit: "first\nsecond". [] removes them all.
        #[bases.leather_belt]
        #implicits = ["+(50-80) to maximum Life", "Cannot be Frozen"]

        ## ==== HOW MANY MODIFIERS A TYPE OF ITEMS CAN HAVE ===========================================================

        ## The most prefixes and suffixes (0-10) of a rare item, by type as in ../reference/item_types. Where the two together
        ## are more than the game's, new and rerolled items get that many more: abyss jewels with 4 and 4 have 7 or 8.
        ## Where they are fewer, items only never go over them. Magic items keep one of each, also when made rare.
        ## Items you have keep what they have. The README has what doesn't go by these.
        #[item_types.abyss_jewel]
        #max_prefixes = 4
        #max_suffixes = 4
        #[item_types.wand]
        #max_prefixes = 2
        #max_suffixes = 2

        ## ==== MODIFIERS OF ITEMS AND MAPS ===========================================================================

        ## Every prefix, suffix, implicit, enchantment and unique modifier, by the game's id: ../reference/modifiers has a
        ## file for each kind (item_prefixes, flask_suffixes, cluster_jewel_prefixes...), and ../reference/map_modifiers
        ## those of maps and other areas. A change counts for everything with the modifier. Items keep what they rolled.
        ## What a league adds to an area by itself (Delirium, Ritual, Expedition, Heist wings, strongboxes...) can keep the
        ## game's numbers, also where the game then shows yours. The README has the full list.
        #[modifiers.IncreasedLife12]
        ## The affix's name, shown on magic items and with Alt.
        #name = "Prime"
        ## The item level it needs (0-100). A character needs 4/5 of it to wear the item, also for items you have: to stop
        ## a modifier from coming, use weights. max_level: the highest item level it still comes at.
        #level = 80
        ## effects: other numbers, or other effects altogether: any the game has, up to 8 stats. The list replaces its own, so
        ## repeat the ones to keep. With other effects, items you have keep the modifier as it was.
        #effects = ["+(200-250) to maximum Life", "(5-10)% increased Movement Speed"]
        ## How often it comes, by the tag of the item: the first tag the item has counts, default is for the rest. Tags left
        ## out stay, a tag it didn't have goes first, 0 is never. The tags of an item are above its entry in ../reference/bases.
        #weights = { body_armour = 500, ring = 100, default = 0 }
        ## generation_weights: % of its own weight, by tag too (0-1000): 100 is all of it, 0 is never. They also
        ## see the tags that other modifiers give the item, for which often only 0 counts.
        ## stats: any stat of the game by its id, also what it has no words for: { "some_stat" = 5 } or [5, 10]. The ones left
        ## out stay, 0 takes one away.
        #[map_modifiers.MapMonsterLife3MapWorlds]
        #weights = { top_tier_map = 0 }

        ## ==== SCARABS AND FRAGMENTS =================================================================================

        ## By name, as in ../reference/scarabs. limit: how many of it a map takes. area_level: the least level of the map.
        ## drop_weight: how many times as often monsters drop it; 0 is never. effects: any the game has for maps.
        #[scarabs.abyss_scarab]
        #effects = ["Area contains 3 additional Abysses"]
        #limit = 2
        #area_level = 1
        #drop_weight = 2

        ## ==== REQUIREMENTS ==========================================================================================

        ## level_requirement sets the level. Strength, Dexterity and Intelligence come from the base type: change it for
        ## every item of that base in [bases], take another base, or use a modifier that changes them.
        #[uniques.kaoms_heart]
        #level_requirement = 1
        #mods = [
        #    "+1000 to maximum Life",
        #    "50% reduced Attribute Requirements",
        #]

        ## ==== NOT POSSIBLE ==========================================================================================

        ## - The tags split and synthesised, and synthesised marks on modifiers.
        ## - A gem's attribute requirements, art, visual effects and behaviour, and new gems.
        ## - Where a passive is on the tree and what it connects to, new passives, which choices a mastery offers and the Genesis Tree. A skill or
        ##   buff that a passive gives besides its effects stays.
        ## - str_requirement, dex_requirement and int_requirement of one unique (see REQUIREMENTS).
        ## - New affixes beside the game's (change one of those instead), new base items, monsters' modifiers, and the movement speed of armour.
        ## - Chosen socket colours, other than all white.
        ## - radius: a jewel's radius is one of its modifiers.
        ## - item_model: it comes with item_art.
        ## - The modifiers of timeless jewels, Impossible Escape and That Which Was Taken.
        ## - null: leave a line out to keep the game's value.

        """";
}
