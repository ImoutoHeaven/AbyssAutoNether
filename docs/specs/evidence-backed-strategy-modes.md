# Automation Behavior Specification

This is the normative contract for Equipment and Research automation. Terms are defined in the [glossary](../../CONTEXT.md); runtime boundaries and verification gates are defined in the [architecture guide](../design/autonether-architecture.md).

## Evidence and ownership

Decisions require current server state, native master data, party and ability models, buff rules, and exact popup/controller ownership. Hidden floors, translated descriptions, guessed probabilities or battle tiers, and stale snapshots provide no authority. Native Code power is permitted only as the bounded Equipment fallback below.

Missing evidence excludes the smallest dependent candidate, option, inventory row, or branch. Structural ambiguity or the absence of a proven legal action pauses automation. Every mutation uses the current native callback or task, occurs once, and is reconciled before another decision. Raw API fallbacks are outside this contract.

## Configuration and run boundaries

`StrategyMode` is explicit and defaults to `Equipment`. Validate settings before mutation: positive maximum depth, erosion limit 1–99 for Nether1 and 1–999 for Nether2 (default 999), HP threshold 0–1000 permille (default 300; `0` disables the threshold, `1–1000` is a soft preference with graceful fallback), nonnegative reroll reserve, and defined enum values. Research requires a primary family and permits an optional secondary; Rush/Impact and Safe/Risk pairs are invalid.

- **Equipment:** target the first authoritative Boss at or above `MaximumDepth` (`Nether2MaximumDepth` in Nether2), or the deepest Boss when the request exceeds the map. Start at the highest unlocked ten-floor elevator checkpoint below the target in Nether1, using live recovery-floor authority; Nether2 starts at floor zero with the configured `Nether2DifficultyLevel`.
- **Research:** use `ResearchMaximumDepth` (default 70) in Nether1 or `Nether2MaximumDepth` (default 30) in Nether2, resolved up to the next authoritative Boss, as the ceiling. In Nether1, settle at the next Boss when all configured research objectives are complete or Code capacity is reached; otherwise settle at the ceiling. In Nether2, continue upgrading owned non-happening Codes below `MaxLevel` until the target Boss, settling early only when Code capacity is full and every owned non-happening Code is already at `MaxLevel`. Missing Boss evidence blocks the run.

Across both modes, exact `BattleBoss` (`type=2`) `MNetherMapFloors` templates placed strictly above `max_floor_num` (e.g. Nether 2 event-only trial stage `id=918`, `order=[200, 200]`, `60s` stage duration, referenced by `ToDamageCheckBattle=16` on `max_floor_num=30`) are excluded from normal progression Boss boundaries and BattleResult upcoming-Boss duration lookups provided that map still has at least one in-range progression Boss; ranged or `< 1` Boss orders and maps whose only Boss rows exceed `max_floor_num` still fail closed.

Nether1 battle quest type is `110` and Nether2 is `111`. Play resources use `TicketCount` in Nether1 and `FreeStack + TicketCount` in Nether2, consuming `FreeStack` before `TicketCount`. Nether2 erosion may exceed 100% up to `Nether2MaxErosionLimit`; crossing a new 100%-multiple peak of `MaxErosionPoint` triggers a Happening Code offer. Code effects, powers, and upgrade targets resolve from `MNetherCodeLevelEffects` at the target level, falling back to `MNetherCodes` when no level row exists. The playable maximum level is `max(1, maxTableLevel - 1)`, excluding the sentinel `MaxLevel + 1` row; a Code already at `MaxLevel` is never an eligible in-place upgrade. BattleResult offers resolve the upcoming Boss stage duration (`time_limit`) from the nearest upcoming Boss floor on the current map (`snapshot.Floors`, falling back to `MNetherMapFloors` when floor snapshots are absent or ambiguous).

Interactive floors include `Event` (4), `Recovery` (5), `Shop` (6), `Treasure` (7), `Roulette` (9), and `GreedAltar` (10). Zero-effect exit parts (`NoOp`) carry zero resource delta; `OpaqueLotteryReward` parts reconcile with monotone Gold/Key bounds. `NetherErosionCautionPopup` is handled cancel-only fail-closed; `AbyssCodeLevelUpPopup` confirms through the received-code acknowledgement path; standalone non-cancelable `Replace` lists execute `CodeOverflowReplace` while respecting `CanSelectAsReplaceRemoveTarget`.

Normal settlement preserves rewards. Ordinary Retreat and intentional defeat are not successful completion paths; Lost Signal is not a planned exit.

## Code offers

An offer requires an unambiguous portfolio, distinct candidate identities, and current popup ownership. Select, replace, reroll, and decline are separate owned transactions. Candidate-local rejection ends in native decline when the reroll policy is exhausted; it is not `BindingUnavailable`.

Both modes reject a proven incompatible uniform crest grant. Resolve the exact target scope and each living recipient's crest dependency; every recipient must match the granted crest. Serialized full-domain target bitmasks match unfiltered scopes. A valid target filter matching zero living party members (`PartyCoverage == 0`) resolves as a known zero-combat-value candidate rather than a mechanics failure. Crossing effective level `5` checks crest uniformity across all living active party members in `Nether1`, and strictly across targeted elements in `Nether2` (`Rush >= 5` on Fire/Water/Earth; `Impact >= 5` on Light/Dark/None).

### Research

Research selects by configured family rather than combat power, general combat valuation, erosion payoff, or Equipment replacement value. A proven incompatible scoped or category crest grant remains disallowed; unavailable general combat valuation alone does not disqualify a structurally valid family candidate.

A family is complete at 20,000 wallet points, or when its wallet plus an authoritative projected normal settlement reaches 20,000. With an unknown projection, keep the earliest incomplete configured family active. Once the primary is complete, prefer an incomplete secondary and retain the primary as fallback.

For each offer below capacity:

1. Take the lowest-ID eligible Code from the active family.
2. Otherwise take the lowest-ID eligible Code from the other configured family.
3. Otherwise reroll once if a native reroll is available and this offer has not rerolled.
4. Otherwise decline.

`CodeReloadReserve` does not impose an Equipment-style reserve on this single Research reroll. At capacity, `Nether1` declines further offers without replacing held Codes and finishes at the next Boss. In `Nether2`, Research at capacity still accepts in-place upgrades (`PossessionAmount < MaxLevel`) for matching non-happening Codes, declines only new non-upgrade offers, and finishes at the next Boss once saturated.

### Equipment

Apply identity and native-mechanic checks, hard exclusions, erosion and route safety, family and crest compatibility, target/trigger reachability, and native coexistence/caps before comparing value.

- **Spare capacity:** accept eligible new Codes without requiring strict improvement. Rank by complete combat-mechanism valuation when comparable, then native Code power (`MNetherCodes.power × native recipient count`) when richer valuation is unavailable, then stable Code ID. Non-combat `ResearchPointBonus` (`effect_type=12`) and zero-coverage Codes rank strictly below positive-combat additions, upgrades, and retentions; an offer containing only non-combat legal additions triggers a reroll when above `CodeReloadReserve`.
- **At capacity:** evaluate each candidate/removal pair as a complete resulting portfolio. Require strict improvement. Native power may establish improvement only for an unquantifiable pair; marginal display power fallback (`RemoveCodeId = 0`) scores in-place upgrades alongside replacements. `ResearchPointBonus` carries top non-excluded eviction priority and cannot evict a positive-combat Code without a strict complete-portfolio combat gain. Otherwise reroll under the configured reserve policy or decline.

Combat tiers, highest first: proven survival repair, useful back-row Force Chain payoff, rear-row or party-wide offense, nonessential rear-row or party-wide defense, then front-only fallback. Front-triggered global resources retain their global value. Lower tiers cannot offset failure in a higher tier.

Portfolio valuation includes trigger order, duration, charge caps, probability ladders, stack timelines, erosion conditions, category thresholds, and buff coexistence. A replaced buff is not assumed to resume without evidence. Neither spare capacity nor native power bypasses a hard gate.

## Route and erosion safety

Both modes prefer routes satisfying projected character HP (`MinimumCharacterHpPermille`, `0–1000`), erosion through the next Boss, battle-entry identity, exact interaction costs, and committed Gold/key budgets before rewards are compared. In `Nether1`, projected erosion must remain below `100` (`100` ends the run and still hard-pauses with `NoSafeRoute`). In `Nether2`, `Nether2MaxErosionLimit` (`1–999`, default `999`) acts as a soft ceiling: routes within the limit are preferred, and if no route stays within it, the planner falls back gracefully to fewest `HappeningCrossings` (then lowest peak/final erosion); crossing `100%` boundaries triggers a Happening Code instead of GameOver. When `MinimumCharacterHpPermille > 0` leaves no strictly HP-safe route, the planner falls back gracefully to a relaxed-HP pass while keeping non-HP hard safety invariants (including the `Nether1` `< 100` erosion redline) enforced and still preferring higher active HP / Recovery paths. Erosion is never raised solely for a Code's payoff.

Equipment rejects Risk effects that worsen future erosion, rely on unproven recovery, lack value at projected battle-start erosion, or require erosion of at least 70 without a complete safe horizon. Risk Research retains family-driven acquisition, but routing prefers the 50–70 band and requires authoritative recovery proof for combat above 70.

Retain all hard-safe root-to-Boss trajectories per frontier node (up to `256` simple paths per frontier node, failing closed if cyclic or exceeded). Track conservative lower-bound Gold and Keys along each trajectory: apply exact deltas only for fixed unconditional non-lottery events before unsettled combat; random relation events, conditional or lottery parts, Roulette, and unsettled battles contribute `+0` guaranteed gain. A `300`-Gold Shop containing `m` eligible target Gold bags contributes `min(m, floor(G_avail / 300))` after reserving mandatory downstream key Gold; a mandatory key-purchase Shop without an affordable bag is neutral rather than an ineligible Shop.

Select the optimal safe trajectory per frontier node under the strict order:

1. Mandatory rank-5/6 key-objective satisfaction (when a reachable safe rank-5/6 Treasure exists).
2. Budget-realizable encounter vector: `Terminal Boss > Red Rank-5/6 Treasure > Gold Objective [Gold Treasure + affordable 300-Gold Shop bags after key reservation] > Gold Treasure > Uncoloured Rank-5 Treasure > Event Boss > Elite > [incomplete Research ? Direct Code Offer > Normal Battle : Normal Battle > Direct Code Offer] > Ordinary Event Reward > fewer Ineligible Shop > fewer Recovery > fewer Other Treasure`.
3. Fewer `Nether2` Happening crossings.
4. Mode erosion band preference (`Risk` research prefers the `50`–`70` band).
5. Lower peak erosion, lower final erosion, higher minimum active-character HP, then deterministic node/path coordinates.

Hidden, locked, unselectable, and unresolved nodes contribute no reward value.

## Events and Recovery

Event valuation and execution use the same exact option policy. Pre-entry option projection evaluates with explicit mode strategy evidence (`Equipment`, or `Research` when `ResearchIncomplete` is known); when a locally preferred Event option leaves a reachable frontier candidate with zero safe horizons to the Boss, route coordination falls back to the highest-ranked `RouteSafetyAllowed` sibling option that restores downstream horizon safety and hands the refined projection across the popup seam. Bind event, part, option number, effects, costs, reward/battle, projected state, and branch commitments. Check binding, affordability, route safety, reserved budgets, and mode objective before deterministic option-number tie-breaking. Recheck the commitment before payment.

`OpaqueLotteryReward` (`amount > 0`) ranks as a positive reward below deterministic Gold, Key, Code, Battle, and Rank-5 rewards and above `NoOp` and pure cost drains. Pure-cost escapes preserve `Keys > Scarce Gold > within-limit Erosion/HP` while enforcing committed branch Gold and Key minima.

Unknown content excludes only its dependent option. Event battle options (`target_type=8`) resolve `MNetherFloorBattles` by `m_nether_map_floor_id` (matching `select_parameter_1` against `MapFloorMasterId` rather than `MNetherFloorBattles.id`), and `MNetherFloorBattles.type` (`1` = NormalBattle, `2` = Boss, `3` = MiniBoss; matching `Project.Master.NetherFloorType`) establishes battle tier when no explicit provider override is supplied. Values outside `{1, 2, 3}` fail closed as unknown; Code-drop ratio does not establish battle tier. In both `Nether1` and `Nether2`, standalone production safety proves `target_type=8` event-battle options when snapshot-scoped `ActiveCodeErosion` is present by verifying post-event living HP, combat-entry HP floor, and post-battle erosion (`[5, 5]` in `Nether1`; `[5, 5 + max(0, difficultyErosionBonus)]` in `Nether2`); without `ActiveCodeErosion` or an explicit provider proof, battle options remain locally excluded in favor of safe non-battle siblings. Ordinary event damage must leave every currently living character above zero; the displayed character is not assumed to be the only target. Gold gains receive procurement value only for an already proven purchase on that branch.

Recovery chooses a deterministic rest or purification result that makes the complete visible branch safe. If both are safe, rest when any active character is below the HP threshold; otherwise purify when erosion is positive; otherwise choose a harmless deterministic option. Research never transforms Codes. Equipment transformation requires explicit opt-in, proven zero value for rest and purification, an exact hard-excluded held Code to sacrifice, and safe branch evidence.

## Treasure, keys, and shops

Use exactly one held key for an entered Treasure. Without a key, in `Nether1` and `KeyThenHp` (`KeyOnly`), HP payment requires proof that the Treasure is a required terminal route or rank-5 objective and at least one living character survives; only this explicit exception permits individual defeats, full-party defeat is always forbidden, and erosion payment is not a substitute. In `NetherTreasureMode.Avoid` (default in `Nether2`), Treasure routes are skipped when possible, and when forced into a Treasure without a key, zero-death safe Erosion (`+90%`, part `2002`) or HP (`-80%`, part `2001`) fallback options are allowed if they remain safe for the run.

A reachable rank-5/6 objective creates a one-key commitment on its own branch. Select the lowest-cost affordable currency key source across `100`-Gold (`Nether2` Shop), `150`-Gold (Event), and `200`-Gold (`Nether1` Shop) sources; reserve key costs before optional bags. Buy a committed key first, then affordable `300`-Gold target Gold bags only if the remaining balance permits it. Hidden or alternative destinations justify no purchases.

An HP-paid event key also requires the same rank-5 destination, no better reachable currency source, and survival of at least one current character. An erosion-paid key additionally requires no combat above 70 and certain recovery before the next battle. Rank-five identity requires a canonical predicate or authoritative typed provider, rather than display rank or raw rarity.

`ShopMode=Off` uses the native close flow. `EquipmentBags` buys committed branch keys first, then all affordable distinct `300`-Gold target Gold bags (`210221..210228` and `210321..210328` in `Nether1` above floor `90`; `210421..210428` in `Nether2` on any floor), matching strictly on `MItems` `type=91` ID, rarity, and slot whitelists rather than shop price, and reconciles each purchase.

## Checkpoints and battle lifecycle

Use exact native Continue, Finish, Return, and Boost callbacks, with one mutation per confirmed stage. Equipment continues below its target when a continue resource is available (`FreePlayStack` is consumed before `TicketCount` in `Nether2`; `TicketCount` in `Nether1`). Research continues below its ceiling only while objectives remain incomplete and capacity (or `Nether2` upgrade headroom) is available. At a completion boundary, use Boss settlement; once saturated at Research capacity, finish instead of spending another continue resource.

Checkpoint returns use owned inventory and `CheckpointPreserveItemIds`. Unknown item identity or ambiguous selection pauses before confirmation.

Observe the final native battle-start task, including optional F11 wrapping. Pending blocks progress; success permits one continuation; fault or cancellation pauses. AutoNether does not poll, cancel, or replay F11 work. Lease battle Auto/speed changes and restore them at terminal boundaries.

## Diagnostics and acceptance

Detailed logs identify mode/objective, snapshot and owner generation, candidate/option identity, first failing gate or typed unknown reason, comparison rationale, native action, reconciliation, and pause reason. Log decisions and transitions rather than per-frame polling. Distinguish offer decline from structural binding failure.

Acceptance requires startup compatibility against current packaged assemblies, catalog coverage of patches and reflected mutations, policy and lifecycle regression tests, the full Docker test suite, a warning-free Release build, product-isolation and binary audits, and byte-identical deployment. See the architecture guide for verification commands.

Automatic mode inference, guessed values, generic weighted DPS/EHP scores, additional controllers, mid-segment settlement without a native window, translation, F11 ownership, and a configuration UI are outside this contract.

## Monthly Code Collection Overlay

When `StrategyMode` is `Equipment` and `[AutoNether] MonthlyCodeCollectionEnabled` is `true` (default `false`), an opt-in overlay prioritizes uncollected Codes for incomplete monthly missions (`mission_type = 4`, `situation_type = 120001`) using hard-safety-only eligibility and a durable local ledger. See [monthly-code-collection.md](./monthly-code-collection.md) for the complete specification.
