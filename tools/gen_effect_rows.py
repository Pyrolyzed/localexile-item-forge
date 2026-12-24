"""Writes mods/itemforge/content/patches/itemforge.datpatch.json: the empty rows of the game's Mods table that hold effects of
the player's own making.

    py tools/gen_effect_rows.py [--localexile D:\\Games\\LocalExile\\LocalExile-Dev]

The client counts a modifier's stats from its own table and an item keeps one value for each, so a row's number of stats never
changes: there are some of every size from 1 to 8, named ItemForgeEffect<size>x<number>. Until Item Forge fills one in, its
stats are one that shows nothing. Nothing rolls them.

Items name their modifiers by HASH16. The rows have none here: one that another mod's row has too would fail the merge of every
mod. The merger gives them free ones, which can be others once more mods are installed; Item Forge keeps the hash of each row it
filled in and puts it back (Slots.cs). A row that takes a hash another mod's row had before would change that mod's items, so this
patch names the known mods as ones to merge first: a mod that isn't installed is left out of that by itself.
"""
import argparse
import json
import sqlite3
from pathlib import Path

OUT = Path(__file__).resolve().parent.parent / 'mods' / 'itemforge' / 'content' / 'patches' / 'itemforge.datpatch.json'
CLONE = 'LocalNoAttributeRequirementsUnique__1'
COUNTS = {1: 320, 2: 320, 3: 160, 4: 96, 5: 48, 6: 32, 7: 24, 8: 24}
EMPTY = 'dummy_stat_display_nothing'
AFTER = ['all-the-commands', 'crucible', 'equipmentfusion', 'excitingitems', 'expandedcurrencies', 'foreknowledge', 'harvestheartofthegrove', 'idols',
         'mercenaries326', 'phreciaascendancies', 'prestige', 'pyrostweaks', 'pyrostweaks-core', 'qol', 'raiderascendancy', 'siphon-orb', 'spectremanager',
         'survivors', 'thirdringslot', 'uniqueemporium']


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--localexile', default=r'D:\Games\LocalExile\LocalExile-Dev')
    args = parser.parse_args()
    db = sqlite3.connect(f"file:{Path(args.localexile) / 'data' / 'client.db'}?mode=ro", uri=True)
    empty = db.execute('select _row from Stats where Id = ?', (EMPTY,)).fetchone()[0]
    lines = []
    for size, count in COUNTS.items():
        for n in range(1, count + 1):
            key = f'ItemForgeEffect{size}x{n:03}'
            fields = {'Id': key, 'Name': '', 'Level': 1, 'Domain': 1, 'GenerationType': 3}
            for i in range(1, 9):
                fields[f'StatsKey{i}'] = empty if i <= size else None
                if i <= size:
                    fields[f'Stat{i}Min'] = fields[f'Stat{i}Max'] = 0
            fields.update({name: [] for name in (
                'Families', 'TagsKeys', 'ImplicitTagsKeys', 'GrantedEffectsPerLevelKeys', 'SpawnWeight_TagsKeys', 'SpawnWeight_Values',
                'GenerationWeight_TagsKeys', 'GenerationWeight_Values', 'CraftingItemClassRestrictions')})
            lines.append(json.dumps({'key': key, 'cloneFromId': CLONE, 'fields': fields}, separators=(',', ':')))
    OUT.parent.mkdir(parents=True, exist_ok=True)
    head = json.dumps({'schemaVersion': 1, 'modId': 'itemforge', 'depends': AFTER})
    OUT.write_text(head[:-1] + ', "tables": {"Mods": {"append": [\n' + ',\n'.join(lines) + '\n]}}}\n', encoding='utf-8', newline='\n')
    print(f'{len(lines)} rows -> {OUT}')


if __name__ == '__main__':
    main()
