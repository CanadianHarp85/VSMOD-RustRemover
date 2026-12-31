# RustRemover

Standalone Vintage Story 1.23.0-rc.1 add-on with a hard dependency on RetroTale 0.10.14. The Drifter King belongs to this add-on. The design excludes the Drifter Underlord.

## Factions and threat

| Faction | Leader class | Units |
| --- | --- | --- |
| Rust | Drifter King | Drifters, Shivers, Bowtorns, their organized units, and Bulk |
| Machine | Gearbound Hivequeen | Locusts, Bells, Minibells, Eidolon, Locust Grunts, and Radopo |
| Insect | Broodmother Kuleyda | Kuleyda, Nihlium Kuleyda, Felmites, Lankbugs, Red Scarabs, Logimar Beetles, and Infantrybugs |
| Void | Void Monarch | Crumb, Crumb Gloop, Heist, Tamper, Thieflet, Witness |
| Haunting | Archfelkoy | Ponder, Dark Seraph, Archfelkoy, Wish, and Zoyette |
| Fungal | Shroomlord | Glirt, Sod, Tiollic, Royal Razorback, and Pudcap |
| Temporal | High Archvalkoyev of Light, High Archvalkoyev of Life, High Archvalkoyev of Time | High Archvalkoyev of Creation, Archvalkoyev, Valkoyev, Resolute Valkoyev, Tungster, Evergrowth Seraph, and Seraph Survivor |

Ponder is a RetroTale creature concept from Losting. Its reference art shows a tall, bark-like figure with branch tips, a vertical red eye, and a hollow torso.

Dark Seraph has an all-black body speckled with dark- and medium-gray spots in a white-noise pattern.

Archfelkoy is an evil Archvalkoyev variant in the Haunted faction.

Wish is a small flying mob that looks like a black dot and occasionally flickers white or dark gray. It has 1 HP and deals 1 damage per hit. Wishes linger around light sources. When five Wishes gather around the same light source, they destroy it.

Zoyette has a horse-sized body and a dog's head. It has 12 HP and deals 0.5 damage per hit at five times a Drifter's attack rate. It deals double damage to all animals, fights wolves and bears, and actively hunts and eats smaller prey such as goats, rabbits, chickens, and swine.

Around a player, Zoyette keeps a short distance and sometimes backs away. Once per minute it has a 1-in-20 chance to suddenly charge the player and begin attacking. After taking 10 damage or dealing 15, it flees at charging speed, then turns and waits. If the player follows, Zoyette commits to fighting the player to the death and stops retreating.

In the overworld, Zoyette rarely spawns within 50 blocks of a redwood log, and Wish rarely spawns near lily pads. Both spawn at normal rates in Haunted Discs without the overworld habitat requirements.

### Haunted Disc trees

- **Reaching Pine** grows as tall as a redwood with a 1×1-block trunk. Harvested trunk blocks drop firewood.
- **Weeping Duskwood** has dark reddish wood and an oak-like shape with a shorter trunk. Its canopy is 100% branchy leaves, and Bramblevine grows from those leaves.

Weeping Duskwood joins the vanilla wood registry. Its logs and boards work in generic wood recipes and have Duskwood outputs where the vanilla recipe preserves the wood species, including plank blocks, slabs, stairs, doors, trapdoors, fences, gates, signs, and furniture.

Both trees grow naturally in Haunted Discs and are available as seeds and saplings. The Dynamic Transplanar focus uses eight rot, four bones, and four charcoal. The starting visit lasts 27 minutes.

The tracker uses a rolling weighted total per player and faction, pooling kills of that faction's units. The highest qualifying tier applies and can fall as kills age out. Ordinary kills count once, Tier 1 units count twice, and Tier 2 units count four times. Higher-tier weights remain open.

At Rust Tier 1, occasional nighttime patrols introduce Drifter Soldiers, Shiver Troops, and Bowtorn Soldiers. At Tier 2 and up, patrols have two to five organized units and one ordinary escort. Grouped organized units count as Tier 2 kills.

Drifters hunt chickens and mechanical creatures, including Mechhelpers and Locusts. A Drifter that kills one stops to feed for ten seconds before hunting again. Outpost patrols and raiders use the same feeding period.

Pudcap is a red-capped Fungal creature with 16 HP and a three-damage headbutt. It spawns in Mycodoms with weight 2 and a cap of four per dimension within the shared population limit. It drops a puffball mushroom.

| Tier | Required score | Window | Response |
| --- | ---: | ---: | --- |
| 0 | 0 | | Normal behavior |
| 1 | 10 | 10 game days | Occasional Drifter Soldier, Shiver Troop, or Bowtorn Soldier |
| 2 | 20 | 10 game days | Organized units in groups of 2–5, with more Tier 0 units |
| 3 | 30 | 15 game days | Raids begin. Tier 1 units have a 1-in-20 chance to be capable of breaking wood, including doors and trunks. Tier 0 units can break light sources after spending more than 4 continuous seconds within 3 blocks of both the light and a Tier 1+ unit. |
| 4 | 50 | 20 game days | Drifter Priests and Shivering Tamers join the escalation. |
| 5 | 250 | 30 game days | The faction leader appears with a few guards. |

At Tier 5, the Rust leader arrives at the completed outpost with Tier 4 escorts.

### Temporal leaders

The High Archvalkoyev of Light, Life, and Time each have 10% greater linear scale than a standard Archvalkoyev, including their hitboxes, 150 additional maximum HP, and 1 additional damage per hit on their inherited attacks.

Every Archvalkoyev deals double damage to members of the Rust, Machine, and Fungal factions. RustRemover recognizes the entity code `archvalkoyev` and codes beginning with `archvalkoyev-` from any mod domain. It uses the attack's attributed source, including the owner of RetroTale's returning spear. For the three RustRemover outpost leaders, the multiplier applies to inherited attacks and Smite.

**Smite** is exclusive to these RustRemover variants. For two seconds, a large beam of temporal-colored light descends from the sky while a handful of smaller beams move around it. The central beam and every smaller beam deal heavy damage. One central beam and five orbiting beams pulse for two seconds.

## Rituals

Use the Tome of Ritual on an upright beacon placed on two vertically stacked blocks of matching glass. Demented Glass with an Instability Beacon summons a Nightmare Drifter. Enlightened Glass with a Stability Beacon summons a Valkoyev. Each summon consumes the beacon and both glass blocks. The tome is reusable for these summons, and neither requires a completed ritual.

The Creation ritual uses an upside-down Stability Beacon below the Metal Idol, with Demented Glass on its four horizontal faces. Charge it with the Tome of Ritual and sacrifice two Drifters within six blocks to summon the High Archvalkoyev of Creation.

The **Juxtiel the Demon of Discs** altar has a metal idol between two five-block glass crosses. The upper cross is Demented Glass with an upright Empowered Stability Spike on top. The lower cross is Enlightened Glass with an upside-down Empowered Instability Spike underneath. Use the Tome of Ritual on the central Temporal Field block after completing both the Thunderlord and Creation rituals in that world. Sacrifice one Archvalkoyev and one Archrursia within six blocks, in either order. The ritual consumes the entire altar just before summoning Juxtiel. His arrival breaks light-emitting blocks within nine blocks of where he appears and opens a Rusted Rift, Resolute Rift, Sanzu Rift, fungal ground rift, and a Void Hole roughly 16 blocks away where terrain allows.

Archrursia is a Rust bear-drifter with protruding rusted metal and glowing red eyes. Players can find it in newly opened Rustworld Discus destinations. A rift has a 1-in-50 chance to spawn one if it has enough clearance and either a storm is active or a placed Instability Beacon is within six blocks.

Juxtiel is a seven-times-scale Seraph with four heads and four arms. It uses a returning spear, electrical strikes, Great Hand, rotating red lightning, a spectral fist smash, and a 12-block area burst. Leave enough room around the altar for it to appear.

Archfelkoy uses a weaker red Smite with seven strikes rotating around it and a spectral fist smash. It shares the returning spear, electrical strikes, and Great Hand with Juxtiel.

A Resolute portal within six blocks of a placed Stability Beacon rolls once for a 1-in-50 chance to spawn a standard Archvalkoyev.

Run `/rustthreat` to see your current threat tier for all seven factions.

## Difficulty

On first startup, the server writes `ModConfig/rustremover.json` with `"Difficulty": "medium"`. Edit that value and restart the server to change presets.

| Preset | Starting threat tier for each faction | Initial mob spawn rate |
| --- | ---: | ---: |
| `easy` | 0 | 35% of normal |
| `medium` | 0 | 100% of normal |
| `cutthroat` | 1 | 110% of normal |

The starting tier acts as a floor for rolling threat scores. The multipliers adjust natural runtime spawn chances for faction creatures. A player receives a notification when a kill increases their threat tier.

## Raids

A raid wave shares one objective in the defending player's stronghold. Raiders spread out around the target and isolated members can regroup with allies who are closer to it. When there is no suitable fixture, the wave can turn on its defending player within the stronghold area. Specialists retain their siege and support roles.

The targeted player's raid bar shows the faction, shared objective, and number of raiders left. It fills as raiders are defeated. Reinforcements join the count, and raiders in unloaded chunks stay on it until the wave ends. The bar displays **Raid cleared** when every raider is defeated and **Raid ended** when surviving raiders expire or are dismissed.

To test a Tier 5 raid immediately, stand in the Overworld with open ground nearby. With server admin privileges, run `/rrtestraid rust`, `machine`, `insect`, `fungal`, `haunting`, `temporal`, or `void` as the faction argument. The command uses a nearby stronghold or your standing position as the test target. It refreshes your PlayerRegion and bypasses outpost progression and raid scheduling. Remove the optional standalone raid test helper to use the built-in command.

Run `/rrtestraid all` to start seven waves in the order listed above, with a 15-second break between waves. Use `/rrtestraid all 45` to set a 45-second break for that run, or `/rrtestraid all 0` to run waves without a timed break. The raid bar shows the next wave number, faction, and countdown. Use `/rrtestraid break 30` between waves to set the current countdown to 30 seconds. It stays paused if it was paused, and later breaks use the length chosen at the start of the run. Use `/rrtestraid pause` to hold the countdown and `/rrtestraid resume` to continue from the time left. The raid bar shows when the countdown is paused. Use `/rrtestraid next` between waves to start immediately while near the original target, including during a manual pause. The countdown also pauses if you leave the target area. The raid bar shows the current wave number, faction, and raiders left during combat. The sequence posts the combined report after the last wave. Use `/rrtestraid clear` to despawn your loaded test raiders and cancel any remaining waves.

Use `/rrtestraid status` to list your loaded test raiders, their current objectives, and which ones have reached the PlayerRegion. The report distinguishes a rejected approach from a possible stall, which it flags after eight seconds without meaningful movement during a movement task.

Use `/rrtestraid report <faction>` after a test wave ends or after clearing it. The report lists each raider's PlayerRegion entry, blocks broken by type, and recorded path failures or possible stalls with world coordinates. The world save keeps each admin's latest completed report for each faction. Run `/rrtestraid report` without a faction to see your most recently completed wave.

Run `/rrtestraid report all` to compare the latest completed wave for all seven factions. Each row shows how many raiders reached your PlayerRegion, total blocks broken, and how many distinct raiders had a recorded movement stall. A plus sign marks a minimum when an older report has truncated pathing details.

Each of the seven factions can raid an Overworld player near their stronghold when that faction reaches Tier 3. At Tiers 3 and 4, each faction has a one-game-day cooldown per player. At Tier 5, the faction leader schedules waves from the outpost. Groups of three to five arrive together on nearby surface ground. Raiders use the nearest stronghold site and look for points of interest in its PlayerRegion. They try a different approach when a path fails and need an unobstructed line to strike. Surviving raiders expire after ten real minutes. The spawn validator checks for a walkable path to the surface within 20 steps and treats doors as traversable.

Each Rust wave has one named Tier 1 soldier or troop with a 1-in-20 chance to break wood. Tier 0 raiders can break a light after more than four continuous seconds within three blocks of both the light and a Tier 1 raider from the same wave. Organized Rust units can attack equipment such as bloomeries, beacons, and storage vessels. Organized raiders from the other factions can also attack wooden points of interest. A raider that breaks a lit bloomery catches fire.

Drifter Priests wear red and join Tier 4 raids. They sacrifice themselves within seven blocks of an anvil in an enclosed room, a chest in a greenhouse, or a storage vessel in a cellar. A bed can trigger a sacrifice within six blocks, a bloomery within ten, and a resonator within fifteen. Walls do not block the trigger. A Priest's Rusted Rift lasts up to two game hours. At most two Priest-created rifts may be active world-wide, and a Priest may spawn at most once every 12 real minutes across the world.

At Rust Tier 4, one Shivering Tamer joins the raid. It approaches the stronghold anchor and releases four Rustwolves once it gets inside the stronghold and finds four walkable spaces. Rustwolves are wolf-sized Rust creatures with rusted spikes through their shoulders and backs. The pack immediately pursues the raid's target. Tamers only release Rustwolves during an active raid.

A Rustmoose can join larger Rust raids. It is 20% larger than a normal moose and has rusted spikes and red eyes. Its charge must cover seven blocks before it can break an obstacle. It can ram dirt and wood at any tier, cobble and cracked rock at Tier 3, and ordinary stone and stone brick at Tier 5. It never breaks ore.

The red Drifter Infiltrator is 70% of a normal Drifter's size and can join larger raids starting at Tier 3. It digs through soil around short blocked passages and covers its entrance with Camoscrap. It goes back outside to retrieve nearby Rust creatures and escorts them through the concealed entrance. At Tier 5 it instead lays and lights a vanilla rock bomb beside the obstruction.

## Player Stronghold

Craft a Home Beacon from plain glass, a lit torch, and granite cobblestone. Sleeping within 16 blocks of a placed beacon restores 0.1 HP per second. The world saves each player's placed beacons, latest bed used, and latest 10×10 area occupied for more than three minutes. Enclosed rooms and nearby trunks are recorded as evidence. The stronghold anchor prefers the latest placed beacon, then the most recent bed, then the activity site.

Raid points of interest include watermills, waterwheels, light sources, beds, doors, anvils, storage vessels, chests, trunks, crates, livestock, Home Beacons, and bloomeries. The stronghold survey records nearby block types when it saves a beacon, bed, or activity site. A mob that destroys a bloomery catches fire if the bloomery was lit at the time it was destroyed.

PlayerRegions combine detected room footprints with nearby stronghold fixtures and extend their horizontal boundary by five blocks. Fixtures include anvils, querns, storage vessels, chests, trunks, beds, armor stands, resonators, bloomeries, forges, ovens, stoves, and fruit presses. The server schedules each known player for a refresh at in-game noon in player-ID order, with two in-game seconds between slots. Natural rifts cannot form in any saved region. Priests, rituals, and deliberately placed rifts can still open there.

Drifters target robots and chickens. After a kill, they spend time eating before acquiring another target.

## Insect creatures

**Felmite.** A small, black insect with features of both a spider and a caterpillar. It has 1 HP, deals 2 damage per hit, and attacks in groups of 3–4. Felmites spawn wherever Kuleyda spawn, including habitats with Nihlium Kuleyda.

**Lankbug.** A thin insect with ten long, stick-like legs and large, drooping eyes. An adult is 1.5 blocks wide, 3 blocks long, and 1 block tall. Lankbugs attack in self-defense and have a smaller baby variant. They spawn alongside Felmites and Kuleyda. When no immediate threat such as a player is nearby, Felmites and Kuleyda may turn on Lankbugs.

**Logimar Beetle.** A siege beetle three blocks wide, two high, and four long. It accelerates to three times normal sprint speed by eight blocks and needs a twelve-block run-up to ram. It fells trees, shatters cracked rock, and breaks one to four intact rock or stone-brick blocks in a five-by-five impact plane while cracking the rest. It recovers for ten seconds after impact and may back up two to four blocks. One can guard a completed Tier 4 Insect nest or join a raid wave when the terrain has room.

**Infantrybug.** A two-block-long, half-block-tall cockroach that bites for two damage and retreats. It takes double fire damage and ignites when hit by fire. Each newly spawned Logimar Beetle and Red Scarab brings one Infantrybug. Each Broodmother separately releases one brood of ten when threatened. Spawns wait for room nearby.

## Radopo

A slow, four-legged rusted machine shaped like a beetle. Its collision footprint is 2.5×2.5 blocks and its height is 2.75 blocks. A reddish glow comes from the internal furnace. One Radopo guards the yard of a completed Tier 4 Machine outpost. Machine waves bring one when the terrain has enough room.

- At 62% health or below, it hunkers down and heals 6 HP per second for up to eight seconds. Direct hits to its belly deal triple damage.
- Flexes to emit fire from the joints in every direction and has a separate swipe attack.
- Headbutts stone and can breach a 3×3 layer. Stone takes 30 seconds, cobblestone takes 40, and brick takes 60. Mixed layers take as long as their hardest material.
- Lifts its front legs to help allied mobs climb up and over a barrier.

## Implementation status

The threat tracker credits player-attributed kills and saves recent history with the world. If a saved history cannot be read, the tracker preserves the original bytes under a separate world-data key before writing fresh history.

### Faction outposts

Tier 2 starts construction on an unedited, unclaimed chunk 20–30 chunks from the target PlayerRegion and at least 12 chunks from every other PlayerRegion. Ruins reaching within 20 blocks of the local ground surface rule out the site. The camp starts by clearing trees one chunk out and completes its first building after two game days. Stage 2 takes three more days and adds a fence, an entrance, and guards. Stage 3 requires Tier 3 and four more days, adds taller walls and sheds, and extends clearing to four chunks. Overhung cave mouths are partly capped with packed dirt.

Stage 1 patrols contain three Tier 1 units and range out two chunks. Stage 2 adds a Tier 2 unit and increases the range to three chunks. Stage 3 patrols contain four Tier 2 and two Tier 3 units. Tier 4 adds one Tier 4 member and upgrades the garrison. Patrols hunt animals and harvest ripe wild berries on their routes.

Rust uses wood for the buildings and walls with packed-earth foundations. Machine uses corroded iron for floors, walls, and roofs, with riveted iron on its full fortifications. Machine patrols use Locust Grunts, Sentries, Enforcers, Royal Guards, and Minibells. Its Tier 5 leader is the Gearbound Hivequeen, who stays in the keep with three Tier 4 escorts and sends Machine waves on the same schedule as the King. Machine and Rust camps track each player separately. New outpost materials are breakable and yield occasional firewood or metal scrap. Existing construction retains its original blocks. Tier 0 drifters take damage from palisades and spikes. Tier 1 drifters gain immunity, and completed Tier 2 Rust camps build palisades and stakes around their approaches.

Both campaigns reset to Tier 0 when the leader falls. After 15–40 game days, two Tier 3 units and a Tier 4 keeper occupy the outpost. Defeating its keeper unlocks the next tier. Tiers 6, 8, and 10 reuse the previous outpost. Tiers 7 and 9 build at a new site. Machine's Tier 9 encounter is four double-health Hivequeen Envoys and ends when all four die. The Tier 10 Hive Overlord brings six double-health guards with 5% faster movement. Defeating her permanently ends the targeted player's Machine campaign.

Insect outposts are built mostly from barren soil and low-fertility soil, with wooden supports and woven leaf trim. The roofs and exposed nest caps use forest floor in every biome. These breakable nest blocks yield little salvage. Felmites, Kuleyda, Nihlium Kuleyda, and Broodguards fill the patrol and garrison ranks. Red Scarabs perch at the entrance when available. The Broodmother Kuleyda arrives at Tier 5 with three Broodguards and sends Insect waves. The same recovery, rebuild, and Tier 6–10 rules apply. Insect outposts activate when RetroTale provides the required creatures.

Fungal outposts use soil and Rotpile mushroom beds. Glirts and Tiollic Sentries patrol the outpost, and Shroomlord arrives with three escorts at Tier 5. The Fungal campaign uses the shared recovery and succession rules through Tier 10. Sod remain in the discs and do not join waves, outposts, or Fungal Holes.

Haunting outposts start as breakable Duskwood structures with packed-earth foundations and add heavier timber fortifications at Stage 3. Dark Seraphs patrol and guard them, with a Wish at the gate when available from RetroTale. Archfelkoy and three Tier 4 Dark Seraph escorts arrive at Tier 5. Archfelkoy keeps the red Smite and spectral fist through succession. Defeating the leader pauses Haunting raids until the next keeper is defeated. Tiers 7 and 9 rebuild elsewhere, while 6, 8, and 10 reuse the last outpost.

Temporal outposts begin at Tier 2 and use breakable pale stone with inlay, with sparse salvage. Temporal Seraph Sentries, Valkoyev Troopers, Tungster Guards, and Resolute Vanguards staff the outpost. The High Archvalkoyev of Light arrives at Tier 5 with three Tier 4 Vanguards. Life succeeds at Tier 6 and Time at Tier 7. Light returns at Tier 8, four Envoys together serve as the Tier 9 encounter, and Time closes the campaign with six elite guards at Tier 10.

Void outposts begin at Tier 2 with breakable shale walls. Stage 2 opens straight, 30-block defensive shafts around the first wall, and Stage 3 adds a wider ring outside the outer wall. The north gate approach and gaps between shafts stay walkable. Shafts avoid wet columns, block entities, and bedrock. Thieflet Scouts, Void Skirmishers, Void Sentinels, and Monarch Guards staff the outpost. The Void Monarch arrives at Tier 5 with three Tier 4 Monarch Guards and leads Void waves. Succession follows the same rebuild and reuse schedule through Tier 10.

At Tier 5, a completed Rust camp adds the Drifter King and three Tier 4 escorts. The King is a modest boss who stays in the keep. His first stronghold wave is eligible after half a game day, with successive waves at least three quarters of a day apart. Waves assemble near the target stronghold while its player is nearby. Killing a leader clears that player's Rust threat and stops organized attacks. After 15–40 game days, two Tier 3 specials and a Tier 4 keeper occupy the outpost. The targeted player can defeat the keeper to unlock the next tier. Tiers 7 and 9 build new outposts. Tiers 6, 8, and 10 reuse the old one. Tier 9's Envoy encounter ends when all four double-health units fall. Tier 10's Overlord brings six double-health escorts with 5% faster movement and ends the player's Rust campaign permanently when defeated.

A Void Hole has a 5% chance to open as an Electric Void Hole, including holes opened by Juxtiel. Regular holes release Void creatures. Electric holes release installed Haunted creatures.

Juxtiel has 12,000 HP. His Sanzu Rift releases one wild animal or, 10% of the time, a trader. The visitor despawns after 15 minutes.

### Rotpiles

Craft one Rotpile by putting two rot in each slot of a 3×3 crafting grid. Bury a connected batch with solid blocks closing its exposed faces, except for a full water source directly above one pile. Leave it sealed and watered for 18 game hours. Opening a side or removing the water restarts the timer. The pit shrinks to 25–50% of its original size, with integer rounding for very small batches. Each resulting soil block has a 5% chance of being Terra Preta. Otherwise it becomes High Fertility Soil.

Nearby mushrooms spread to exposed Rotpiles within one game day when they have room to grow. New Mycodom terrain and Fungal outposts include Rotpiles.

Place firewood piles next to all four horizontal sides of a Rotpile. Each pile becomes a full block of blackened Rotwood and the center Rotpile stays in place. Breaking a Rotwood block drops one grub (75%), termite (20%), or earthworm (5%).
