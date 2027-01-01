# Monthly Abyss Code Collection (Global Reward-Maxing)

Status: Draft specification — Round 3 convergence (Ponytail `full` minimalism).  
Target branch: `wt/monthly-code-spec`.  
Related normative contract: [`evidence-backed-strategy-modes.md`](evidence-backed-strategy-modes.md).

## 1. Problem Statement & Decomp Evidence

`Equipment` mode currently optimizes code offers for combat power and survivability, which leaves monthly collection mission rewards (`深渊代码收集奖励`) incomplete when offers contain uncollected codes that are weaker than combat upgrades. This specification adds an **orthogonal code-selection overlay on `Equipment` mode** that maximizes monthly collection reward completion across both Nether 1 and Nether 2 while keeping all hard safety gates intact.

### Verified Decompiled Game Facts

- **Monthly Collection Missions (`深渊代码收集奖励`)**
  - Endpoint: `api/nether-mission/list` via `Project.Api.NetherMissionApiDataStore.RequestListAsync(CancellationToken)` (native in-process game store read, not raw HTTP).
  - Response: `NetherMissionListResponseEntity` containing `achievement`, `daily`, `weekly`, and `limited` collections of `MissionListItemResponseEntity { long m_mission_id, int value, int is_received, int calculate_type }`.
  - Master tables:
    - `m_missions`: `mission_type = 4`, `situation_type = 120001`, `m_mission_term_id`, `require_value = 5 / 10 / 15 / 20`, `target_id = 1..4` (`1 = Rush`, `2 = Impact`, `3 = Safe`, `4 = Risk`).
    - `m_mission_terms`: `start_at`, `end_at`.
  - **Client constraint**: The server **never** sends the set of `m_nether_code_id` values already obtained this month—only aggregated `value` and `is_received` per mission, fetched on demand.
- **Permanent Codex (`禁踏领域深渊代码图鉴`)**
  - Stored in `RecordEntity.t_nether_codes` / `NetherCodeDataStore`, readable via `NetherDataStore.GetNetherCodeDataAsync` (native in-process game store read; `HasPossession` = `Amount > 0`).
  - Any `m_nether_code_id` absent from the permanent Codex is **100% guaranteed uncollected this month as well**, bridging manual plays that occurred before AutoNether began tracking.
- **Nether 1 vs Nether 2**
  - Nether 1 (`m_nether_code_id` `10000–40027`) and Nether 2 (`m_nether_code_id` `110000–140033`) use distinct IDs and **both** count toward the same `situation_type = 120001` monthly family missions.
  - `AbyssCodeSelectPopup` only knows in-run possession (`!TryGetPossessionNetherCodeData`), `CanLevelUpNetherCode`, and `NetherCodeCategoryType` (`1..4`). It carries no monthly-collected flag.

## 2. Scope, Non-Goals (Ponytail `full` Cuts), and Shortcuts

### In Scope
- Orthogonal toggle on `Equipment` mode enabling monthly collection priority in **both Nether 1 and Nether 2**.
- Dual-source term-scoped monthly ledger combining:
  1. Server mission tiers (`api/nether-mission/list`, read-only).
  2. Local term-scoped set of acquired `m_nether_code_id`s persisted to disk.
  3. Permanent Codex possession set (as a guaranteed-uncollected booster).
- Closest-to-milestone multi-family fill-first prioritization (`5 / 10 / 15 / 20`).
- Full-slot eviction of already-collected / lower-value held codes to acquire uncollected progress-advancing codes (subject to hard safety gates and erosion-reducing `Safe` protection).
- Reroll to fish for uncollected progress-advancing codes when none are present in the current offer.
- Seamless fallback to 100% normal `Equipment` scoring once all 4 families reach their highest milestone (`value >= maxRequireValue`, e.g., `20`).

### Non-Goals (Explicit Ponytail `full` Cuts)
- **No auto-claiming rewards**: `api/nether-mission/reward/receive` is **never** called. Mission sync is strictly read-only.
- **No 3rd `StrategyMode` enum value**: Implemented as a config toggle on `Equipment`.
- **No route-planner changes**: `Equipment`'s existing strong-enemy preference already maximizes code offer rate.
- **No new UI overlay**: Diagnostics use existing `[F12][AutoNether]` logs only.
- **No `userId` account isolation**: Removed from the ledger schema (ungrounded `UserData` member).
- **No persisted `milestones[]` array**: Persist only `{ currentProgress, nextMilestone, maxMilestone, tier }` per family.
- **No post-settlement mission sync trigger**: Run-start / resume sync is sufficient.
- **No server-side inference of historical manual acquisitions**: Codes already in permanent Codex that were *not* recorded locally this term are treated conservatively as `LikelyUncollected` (see Section 5.5).

### Minimal Shortcuts Accepted
- `shortcut`: Single local ledger file per BepInEx config directory (`<ConfigPath>/Abyss.AutoNether/monthly-code-collection.json`), mirroring `NetherBattleSettingsLease`. Upgrade to per-account keying only if multi-account isolation in one client directory is later needed.
- Mission sync runs asynchronously at run start / resume and on term expiration—never per-frame or per-popup.
- Unknown or offline mission sync falls back to unexpired local term ledger + permanent Codex rather than blocking `Equipment` automation.

## 3. Architecture & L1–L7 Layer Mapping

Compliant with `AutoNether.Tests/AxiomaticArchitectureMatrixTests.cs`: strictly lower-triangular (`L_i -> L_j` only for `j <= i`), acyclic across layers, and **pure managed code in L1–L5** (zero `using` or compiled references to `Project`, `Il2Cpp`, `BepInEx`, `HarmonyLib`, or `UnityEngine`).

| Layer | Directory | New / Modified Types | Responsibility |
|---|---|---|---|
| **L1 Domain** | `AutoNether/Domain/` | `NetherMonthlyCodeCollectionModels.cs` (new)<br>`NetherAutoClimbModels.cs` (modify)<br>`NetherStrategyDecisionAudit.cs` (modify) | Pure immutable records/enums: `NetherMonthlyMissionTier`, `NetherMonthlyFamilyProgress`, `NetherMonthlyCodeLedger`, `NetherMonthlyCodeCollectionSnapshot`. Add `MonthlyCodeCollectionEnabled` to `NetherAutoClimbSettings`. Add `MonthlyCodeCollection` to `NetherCodeDecisionTier` (`AutoNether/Domain/NetherStrategyDecisionAudit.cs`). |
| **L2 Semantics** | `AutoNether/Semantics/` | `NetherMonthlyMissionMapper.cs` (new) | Pure mapping of raw `m_missions` (`mission_type = 4`, `situation_type = 120001`), `m_mission_terms` (resolving active term by latest `start_at`, tie-break highest `id`), and `MissionListItemResponseEntity` fields into `NetherMonthlyFamilyProgress` per family (`1..4` -> `Rush`, `Impact`, `Safe`, `Risk`). Computes `CurrentProgress`, `NextMilestone`, `MaxMilestone`, `RemainingToNextMilestone`, `Tier`. |
| **L3 Safety** | `AutoNether/Safety/` | *(no change)* | Existing hard safety gates (`< 100` erosion redline in Nether 1, crest compatibility, Happening rules) remain authoritative and untouched. |
| **L4 Strategy** | `AutoNether/Strategy/` | `NetherMonthlyCodeCollectionPolicy.cs` (new)<br>`NetherCodePolicy.cs` (modify)<br>`NetherCodePolicyEvidenceAssembler.cs` (modify) | Add `public NetherMonthlyCodeCollectionSnapshot? MonthlyCodeCollection { get; init; }` (default `null`) to `NetherCodePolicyEvidence`. When `null`, overlay is a strict no-op (100% backward-compatible with all existing callers and tests). `NetherCodePolicy.Decide(...)` invokes `NetherMonthlyCodeCollectionPolicy.TryDecide(...)` directly over `uniqueCandidates` (**before** `IsHardEligible` and `DecideEquipment`) using a dedicated hard-safety-only eligibility helper and post-check; when `TryDecide` returns `null`, `Decide(...)` falls through untouched to the existing `Equipment` pipeline. `ResolveDecisionTier` maps `"monthly-collection;"` to `NetherCodeDecisionTier.MonthlyCodeCollection`. |
| **L5 Orchestration** | `AutoNether/Orchestration/` | `NetherMonthlyCodeCollectionStore.cs` (new)<br>`NetherBattleResultCodeCoordinator.cs` (modify) | Disk persistence of `monthly-code-collection.json` via `NetherRuntimeSeams.ConfigPathProvider` (plus `ConfigPathOverrideForTests`), atomic temp-write + `File.Replace`, corruption recovery, term rotation, in-memory `sessionProvisionalAcquiredCodeIds` for pre-sync / expired-term acquisitions, and append-only delta recording. Wire `MonthlyCodeCollection` snapshot and delta-recording commit into post-battle code offers (`NetherBattleResultCodeCoordinator.cs:353`) and forced-overflow acquisition-delta recording (`NetherBattleResultCodeCoordinator.cs:554` — does **not** alter Happening overflow eviction). |
| **L6 Interop** | `AutoNether/Interop/` | `NetherMonthlyMissionBridge.cs` (new)<br>`NetherRuntimeBridge.CodeOffers.cs` (modify) | Non-blocking `Begin` / `Poll` IL2CPP `UniTask` state machine (matching `NetherCodeConfirmTaskInvoker` / `NetherCodeCancelTaskInvoker` with `Il2CppSystem.Threading.CancellationToken` — **never** `.GetAwaiter().GetResult()`). Calls `NetherMissionApiDataStore.RequestListAsync`, reads `m_missions` / `m_mission_terms` master caches, and reads `NetherDataStore.GetNetherCodeDataAsync` permanent Codex (`HasPossession`). Passes pure DTOs to L5/L2/L4. |
| **L7 Core / Patches** | `AutoNether/Core/` | `Config.cs` (modify)<br>`NetherAutoClimbController.cs` (modify) | Bind `MonthlyCodeCollectionEnabled`, wire into `BuildSettings()`, drive `Begin` / `Poll` from `Update()` with cancellation on `Toggle()` off and `OnPluginUnload()`. Wire `MonthlyCodeCollection` snapshot into owned floor popup (`:1416`) and recovered offer (`:3034`), and commit delta-only confirmed acquisitions across `RuntimeFlow`, `RecoveredCodeFlow`, `BattleResultCodeFlow`, and `TransformCode` (note: `DecideForcedOverflowReplacement` at `:3976` only records acquisition deltas and does **not** alter Happening overflow eviction). |

**Dependency Check**: L1 has no deps; L2 -> L1; L4 -> L1..L2; L5 -> L1..L2; L6 -> L1..L5; L7 -> L1..L6. Zero upward edges, zero cycles, zero engine references in L1–L5.

## 4. Configuration Contract

### `AutoNether/Core/Config.cs`

Bind under section `"AutoNether"`:

| Key | Type | Default | Description |
|---|---|---|---|
| `MonthlyCodeCollectionEnabled` | `bool` | `false` | `Equipment`-only orthogonal overlay. When `true` and incomplete monthly `situation_type = 120001` missions exist, uncollected progress-advancing code offers unconditionally outrank combat-power offers (subject to all hard safety gates). Ignored in `Research` mode. |

### `AutoNether/Domain/NetherAutoClimbModels.cs`

Add to `NetherAutoClimbSettings`:

```csharp
public bool MonthlyCodeCollectionEnabled { get; init; }
```

### L4 Evidence Contract (`NetherCodePolicyEvidence`)

```csharp
public NetherMonthlyCodeCollectionSnapshot? MonthlyCodeCollection { get; init; }
```

Default is `null`. Whenever `MonthlyCodeCollection == null`, `NetherCodePolicy` behaves identically to existing `Equipment` mode with zero behavioral change.

### Validation Rules
- `MonthlyCodeCollectionEnabled` is a boolean; no range restriction.
- Valid only as an overlay on `StrategyMode = Equipment`. If `StrategyMode == Research`, the overlay is a **no-op** (does not pause or reject the config; logs once per run at info level that `MonthlyCodeCollectionEnabled` is ignored in `Research` mode).
- Reroll budget reuses existing `CodeReloadReserve` (nonnegative int, validated by existing rules). No new reload-budget config key is added.

## 5. Dual-Source Monthly State Table & Persistence

### 5.1 Disk File Path & Schema

Path: `<ConfigPath>/Abyss.AutoNether/monthly-code-collection.json`  
Root resolved via `ConfigPathOverrideForTests ?? NetherRuntimeSeams.ConfigPathProvider() ?? Path.Combine(Path.GetTempPath(), "Abyss.AutoNether")` (identical to `NetherBattleSettingsLease`).

```json
{
  "schemaVersion": 1,
  "termId": 12345,
  "termStartAt": "2027-01-01T00:00:00Z",
  "termEndAt": "2027-02-01T00:00:00Z",
  "lastMissionSyncAt": "2027-01-01T08:30:00Z",
  "families": {
    "Rush": {
      "currentProgress": 12,
      "nextMilestone": 15,
      "maxMilestone": 20,
      "tier": "Incomplete"
    },
    "Impact": {
      "currentProgress": 20,
      "nextMilestone": 0,
      "maxMilestone": 20,
      "tier": "EligibleToClaim"
    },
    "Safe": {
      "currentProgress": 14,
      "nextMilestone": 15,
      "maxMilestone": 20,
      "tier": "Incomplete"
    },
    "Risk": {
      "currentProgress": 20,
      "nextMilestone": 0,
      "maxMilestone": 20,
      "tier": "Claimed"
    }
  },
  "acquiredCodeIds": [10001, 10002, 110005]
}
```

### 5.2 Tier Definitions & Active Term Resolution
Per family (`Rush`, `Impact`, `Safe`, `Risk`):
- `Unknown`: Missing family key in persisted JSON or no authoritative sync for the current term.
- `Claimed`: `currentProgress >= maxMilestone` AND all milestone rows for that family have `is_received != 0`.
- `EligibleToClaim`: `currentProgress >= maxMilestone` AND at least one milestone row has `is_received == 0`.
- `Incomplete`: `currentProgress < maxMilestone`.
- **Active Collection Pool**: A family is in the active collection pool **if and only if** `tier == Incomplete`. Both `EligibleToClaim` and `Claimed` families have reached `maxMilestone` (e.g. `20`) and **exit the collection pool** immediately.
- `NextMilestone`: Smallest `requireValue` strictly greater than `currentProgress`; `0` when complete.
- `RemainingToNextMilestone`: `max(0, nextMilestone - currentProgress)` when `Incomplete`, else `int.MaxValue`.
- **Multiple active `m_mission_terms` tie-break**: If multiple rows satisfy `start_at <= serverTime < end_at` for `situation_type = 120001`, pick the row with the **latest `start_at`** (tie-break: **highest `id`**).

### 5.3 Atomic Write, Corruption, Cold-Start & Term Rotation
- **Atomic write**: Write JSON to `<path>.<guid>.tmp`, then `File.Replace(tmp, path, null)` if the file exists, else `File.Move(tmp, path)`.
- **Missing file / cold start**: Initialize an empty in-memory ledger with `HasAuthoritativeTerm = false` and `termId = 0`.
- **Persisted ledger validation**: Before setting `HasAuthoritativeTerm = true` on load, require **all** of: `schemaVersion == 1`, `termId > 0`, `termEndAt > termStartAt`, non-null `families`, and non-null `acquiredCodeIds`.
- **Corrupted / invalid JSON**: Log a warning with exception type and message, ignore the invalid file, start a fresh in-memory ledger (`HasAuthoritativeTerm = false`, `termId = 0`), and overwrite atomically on the next valid `termId > 0` sync. Never pause or crash the run.
- **Expired / missing `termId`**: If the disk ledger is absent or expired (`DateTimeOffset.UtcNow >= termEndAt`) and mission sync has not yet succeeded, set `HasAuthoritativeTerm = false` and do **not** treat stale prior-term families as `Incomplete`. Fall back to permanent Codex-only uncollected priority (if Codex is available) or pure `Equipment` (if neither is available).
- **Provisional acquisitions when `!HasAuthoritativeTerm`**: Route confirmed acquisitions made whenever `!HasAuthoritativeTerm` (both cold-start `termId == 0` and expired prior-term ledgers) into in-memory `sessionProvisionalAcquiredCodeIds`. **Do not write unauthoritative state to disk.** As soon as a valid `termId > 0` sync succeeds, merge `sessionProvisionalAcquiredCodeIds` into that active term's `acquiredCodeIds`, **clear `sessionProvisionalAcquiredCodeIds` immediately**, and persist atomically.
- **Term rotation**: When a mission sync returns an active `termId > 0` different from the persisted `termId`, reset `acquiredCodeIds` to empty (plus any current-session `sessionProvisionalAcquiredCodeIds`, then clear `sessionProvisionalAcquiredCodeIds`), replace `termId`/`termStartAt`/`termEndAt`/`families`, set `HasAuthoritativeTerm = true`, and persist atomically.

### 5.4 Non-Blocking Async Mission Sync Lifecycle (`Begin` / `Poll`)
- **State machine**: `Idle -> InFlight -> Completed | Faulted | TimedOut | Cancelled`, owned by `NetherMonthlyMissionBridge` (L6) and polled each frame from `NetherAutoClimbController.Update()` (L7).
- **Task execution**: Uses `Il2CppSystem.Threading.CancellationToken` matching `NetherCodeConfirmTaskInvoker` / `NetherCodeCancelTaskInvoker`. **Never** blocks with `.GetAwaiter().GetResult()`.
- **Triggers**:
  1. Run start / resume when `MonthlyCodeCollectionEnabled == true`.
  2. When cached `termEndAt` has passed (`DateTimeOffset.UtcNow >= termEndAt`).
- **Generation fencing**: Increment a monotonically increasing `syncGeneration` on every `Begin`; discard any late response whose generation does not match the active generation.
- **Cancellation, timeout & retry cooldown**: Cancel token and clean up task state on `Toggle()` off and `OnPluginUnload()`. Timeout an in-flight sync after **`15` seconds** (`TimedOut`). On `Faulted` or `TimedOut`, enforce a **`60`-second retry cooldown** (or until next run start/resume) so `Update()` never retry-storms while `termEndAt` is expired.
- **Offer during in-flight sync**: Never block a code popup waiting for sync. Proceed immediately using the cached unexpired disk ledger + permanent Codex fallback (or Codex-only / pure `Equipment` if no unexpired ledger exists).

### 5.5 Permanent Codex Integration, Delta-Only Recording & Manual-Play Drift
Each candidate `m_nether_code_id` is classified into one of three collection statuses:

1. **`GuaranteedUncollected`**: Absent from permanent Codex (`!codexOwned.Contains(codeId)`).
   - 100% guaranteed to advance its family's monthly mission count if acquired (even after manual play prior to AutoNether).
2. **`LikelyUncollected`**: Present in permanent Codex, **not** in `acquiredCodeIds` for the current active term.
   - Could have been obtained in a prior month (so it *would* advance this month) or obtained manually earlier this month (no advance).
3. **`AlreadyCollectedThisTerm`**: Present in `acquiredCodeIds` for the current active term.
   - Confirmed acquired during this term; **cannot** advance the monthly counter again.

**Delta-only recording & append-only invariant**:
- Record `codeId` **only** on a confirmed acquisition delta (`afterOwned - beforeOwned` where `PossessionAmount > 0`) across `RuntimeFlow`, `RecoveredCodeFlow`, `BattleResultCodeFlow`, and `TransformCode`.
- **Never** dump all pre-existing `portfolio.CurrentCodes` into `acquiredCodeIds` (prevents cross-month run contamination when a run started in a previous month).
- **Never** record a code merely because it was offered, declined, or rerolled.
- **Append-only invariant**: Evicting a held code (`RemoveCodeId > 0`) **never** removes that code from `acquiredCodeIds`.
- If a family's server `currentProgress` exceeds `acquiredCodeIds.Count(c => family(c) == f)` due to manual plays, server `currentProgress` remains authoritative for milestone calculations while `GuaranteedUncollected` / `LikelyUncollected` continue prioritizing unrecorded codes until `currentProgress >= maxMilestone`.

## 6. Code Selection, Safety Ordering, Full-Slot Eviction & Reroll Algorithm

Invoked directly from `NetherCodePolicy.Decide(...)` via `NetherMonthlyCodeCollectionPolicy.TryDecide(...)` over `uniqueCandidates` (**before** `IsHardEligible` and `DecideEquipment`) **only when**:
- `settings.StrategyMode == NetherStrategyMode.Equipment`
- `settings.MonthlyCodeCollectionEnabled == true`
- `evidence.MonthlyCodeCollection != null`
- Offer is **not** a non-cancellable Happening/Chaos offer
- Either `HasAuthoritativeTerm == true` with at least one `tier == Incomplete` family, **or** `HasAuthoritativeTerm == false` with an available permanent Codex snapshot (Codex-only fallback, prioritizing `GuaranteedUncollected` candidates).

When `TryDecide(...)` returns `null` (including when `HasAuthoritativeTerm == true` and all 4 families are complete, or when no progress-advancing action or reroll applies), `NetherCodePolicy.Decide(...)` falls through untouched to the existing `IsHardEligible` + `DecideEquipment` pipeline.

Decision detail strings emitted by this overlay begin with `"monthly-collection;"` and map to `NetherCodeDecisionTier.MonthlyCodeCollection` in `ResolveDecisionTier`.

### 6.1 Decoupled Hard Safety Gates (Inviolable)
1. **Happening/Chaos codes**: Non-cancellable Happening offers (`IsPendingHappeningOffer` or all candidates `IsHappening`) bypass this overlay completely and use existing `DecideLeastHarmfulHappening`.
2. **Dedicated hard-safety-only eligibility & post-check (decoupled from `IsHardEligible`, `HasEquipmentSelectionEvidence`, and `ResolveRetainedFamily`)**:
   - Because `NetherCodePolicy.Decide(...)` pre-filters `eligible` via `IsHardEligible` / `HasEquipmentSelectionEvidence` and post-checks `IsEquipmentMutationLegal` / `ResolveRetainedFamily`, `NetherMonthlyCodeCollectionPolicy.TryDecide(...)` runs directly over `uniqueCandidates` with a dedicated hard-safety-only helper and post-check enforcing:
     - Valid candidate identity and known native mechanics (`IsValid`, `mechanic.IsKnown`).
     - Uniform crest compatibility and crest-threshold delta safety (`TryGetIncompatibleThresholdFamily`: Nether 1 checks all living active party members; Nether 2 checks targeted elements `Fire/Water/Earth` for `Rush >= 5` and `Light/Dark/None` for `Impact >= 5`).
     - **Exact `Risk` hard-safety rules** (matching `NetherCodePolicy.cs`):
       - `AdverseErosionAdjustment`: remains **hard-blocked in both Nether 1 and Nether 2**.
       - `ConditionalFiftyToSeventy`: must satisfy `IsConditionalRiskAllowed` (`ErosionHorizonKnown`, `ProjectedMinimumErosion >= 50`, and `<= 70 && RecoverableToFiftySeventyBand` in Nether 1 or `<= settings.Nether2MaxErosionLimit` in Nether 2).
       - `MinimumErosionSeventy`: requires `AllowsNether2HighErosionRisk` (`RunKind == Nether2 && settings.Nether2MaxErosionLimit >= 100`).
   - **Bypass** `ResolveRetainedFamily` opposing-family purity so an uncollected `Risk` code is not structurally blocked when `Safe` is held (nor `Impact` when `Rush` is held).
   - **Bypass** `HasEquipmentSelectionEvidence` (unquantified combat value at capacity) so an uncollected code with unavailable combat quantification can still be selected.
3. **Never evict unevictable/happening codes**: Removal pool uses existing `GetReplaceableCodeIds(portfolio.CurrentCodes)` (excludes `IsHappening` whenever non-happening codes exist).
4. **Upgrade exclusion**: Already-owned codes with `owned.PossessionAmount > 0` (matching `PositiveDistinct`) never advance monthly collection; codes with `PossessionAmount == 0` are not treated as owned.

### 6.2 Progress-Advancing Candidate Definition
A hard-safety-eligible, non-owned (`!ownedById.TryGetValue(id, out var owned) || owned.PossessionAmount <= 0`) candidate is **progress-advancing** if:
- When `HasAuthoritativeTerm == true`: its family is `Incomplete` (`currentProgress < maxMilestone`) **AND** its collection status is `GuaranteedUncollected` or `LikelyUncollected` (not `AlreadyCollectedThisTerm`).
- When `HasAuthoritativeTerm == false` (Codex-only fallback): its collection status is `GuaranteedUncollected` **AND** it is **not** in `sessionProvisionalAcquiredCodeIds`.

### 6.3 Deterministic Priority Order (Both Spare Capacity & At Capacity)

Among legal progress-advancing `(candidate, removeCodeId)` choices, rank strictly by:

1. **Collection certainty**: `GuaranteedUncollected` (`0`) beats `LikelyUncollected` (`1`).
2. **Closest-to-milestone (Multi-Family Fill-First)**: Smaller `RemainingToNextMilestone` (`nextMilestone - currentProgress`) for the candidate's family (skipped/equal in Codex-only fallback).
3. **Safety preference ("safer is better")**:
   - Prefer `Safe` over `Rush`/`Impact` over `Risk` (`Safe = 0`, `Rush = 1`, `Impact = 1`, `Risk = 2`).
   - Prefer lower adverse risk rule (`None` over `ConditionalFiftyToSeventy` over `MinimumErosionSeventy`).
4. **Lower remaining family total**: Smaller `(maxMilestone - currentProgress)` (skipped/equal in Codex-only fallback).
5. **Normal Equipment value tie-break**: Higher complete-portfolio combat valuation (when quantified), else higher native display power (`power × coverage`), else lower `candidate.CodeId`.

### 6.4 Spare Capacity (`CurrentCodes.Count < Capacity`)
1. Evaluate all hard-safety-eligible progress-advancing candidates with `removeCodeId = 0`.
2. If one or more exist, select the top-ranked choice under Section 6.3 (`monthly-collection;spare-capacity`).
3. Otherwise (zero progress-advancing candidates in current offer):
   - If reroll is permitted (Section 6.6), emit `Reload` (`monthly-collection;spare-capacity-reroll`).
   - Otherwise, fall through to normal `DecideEquipment` spare-capacity logic.

### 6.5 At Capacity (`CurrentCodes.Count >= Capacity`) — Full-Slot Eviction
1. For each hard-safety-eligible progress-advancing candidate, pair it with every `removeCodeId` in `GetReplaceableCodeIds(portfolio.CurrentCodes)` where `removeCodeId != candidate.CodeId` and hard-safety-only post-mutation checks pass (Section 6.1, bypassing `ResolveRetainedFamily`).
2. **Erosion-reducing `Safe` protection & eviction order**:
   - First check `HardExcludedCodeIds` (Bucket 1). Next, check if the code is an **erosion-reducing `Safe` code** (`ErosionAdditionDown` / `ErosionRateDown`, matching `IsNonCombatEquipmentCode`): if so, classify it straight into **Bucket 6 BEFORE** checking `AlreadyCollectedThisTerm` / `LikelyUncollected` / `GuaranteedUncollected`.
   - In **Nether 1**, fail-closed by **never evicting erosion-reducing `Safe` codes** (unless also in `HardExcludedCodeIds`), because `NetherCodePolicy` has no per-removal erosion projection helper.
   - Rank removable codes from **first to evict** to **last to evict**:
     1. `HardExcludedCodeIds` (evict first).
     2. `AlreadyCollectedThisTerm` (already recorded in this term's ledger).
     3. `ResearchPointBonus` (`effect_type = 12`, non-combat).
     4. Non-survival `LikelyUncollected` codes.
     5. `GuaranteedUncollected` non-survival codes (never evict unless no `HardExcluded` / `AlreadyCollectedThisTerm` / `ResearchPointBonus` / `LikelyUncollected` non-survival removal is legal).
     6. **Erosion-reducing `Safe` codes** (`ErosionAdditionDown` / `ErosionRateDown`, matching `IsNonCombatEquipmentCode`) — **lowest eviction priority**; in Nether 2 evict only if no non-survival replaceable code is legal, and in **Nether 1 never evict** (unless in `HardExcludedCodeIds`).
   - Tie-break within the same eviction bucket: opposing family first, lower combat/display power, then lower `removeCodeId`.
3. If at least one legal `(candidate, removeCodeId)` pair exists, select the top-ranked candidate under Section 6.3 with its best-ranked `removeCodeId` (`monthly-collection;full-slot-eviction`).
4. Otherwise (no legal progress-advancing replacement exists):
   - If reroll is permitted (Section 6.6), emit `Reload` (`monthly-collection;at-capacity-reroll`).
   - Otherwise, fall through to normal `DecideEquipment` at-capacity logic.

### 6.6 Reroll Guard & `DecisionEpoch` Precision
- Monthly-collection reroll fires **if and only if**:
  - `portfolio.DecisionEpoch == 0`
  - `portfolio.ReloadCount > settings.CodeReloadReserve`
  - At least one incomplete family is **computably feasible** from current L4 inputs: `Safe`, `Rush`, and `Impact` are always feasible; `Risk` is feasible if and only if `AllowsNether2HighErosionRisk(portfolio, settings, evidence)` is `true` **or** `IsConditionalRiskAllowed(portfolio, settings, evidence)` is `true` (so Nether 1 never burns reloads chasing `Risk` when conditional risk is not currently allowed).
- If `portfolio.DecisionEpoch > 0` (already rerolled once), monthly-collection does **not** emit a second reroll; it falls through to normal `DecideEquipment` logic.

### 6.7 Nether 1 vs Nether 2 Behavior
- Both Nether 1 (`10000–40027`) and Nether 2 (`110000–140033`) share the same monthly ledger and family progress counters (`situation_type = 120001`).
- Nether 1 enforces the hard `< 100` erosion redline and all-party crest uniformity at effective level `>= 5`.
- Nether 2 enforces `Nether2MaxErosionLimit` and element-targeted crest uniformity (`Rush >= 5` on Fire/Water/Earth; `Impact >= 5` on Light/Dark/None).
- Disjoint IDs mean acquiring a Nether 1 code never suppresses acquiring a Nether 2 code of the same family (and vice versa).

## 7. Diagnostics & Observability

Emit bounded `[F12][AutoNether]` structured diagnostics on decisions and state transitions (never per-frame):

- **Sync**: `monthly-mission-sync` with `syncGeneration`, `termId`, `hasAuthoritativeTerm`, `outcome` (`ok` / `offline` / `error` / `timeout` / `cancelled`), per-family `progress/next/max/tier`, and `codexCount`.
- **Term rotation / reset**: `monthly-ledger-reset` with `previousTermId`, `newTermId`, `provisionalMergedCount`, and `reason` (`term-changed` / `corrupt-file` / `expired`).
- **Decision**: `monthlyCollection=active|codex-only|complete|ignored-research|disabled`, selected candidate `collectionStatus` (`GuaranteedUncollected` / `LikelyUncollected`), `family`, `remainingToNextMilestone`, `decisionTier=MonthlyCodeCollection`, `removeCodeId`, and `evictionBucket`.
- **Reroll**: `monthly-collection;spare-capacity-reroll` or `monthly-collection;at-capacity-reroll` with `decisionEpoch`, `reloadCount`, and `reserve`.
- **Commit**: `monthly-code-recorded` with `sourceFlow` (`RuntimeFlow` / `RecoveredCodeFlow` / `BattleResultCodeFlow` / `TransformCode`), `codeId`, `family`, `termId` (or `provisional`), and updated count.

## 8. Test & Verification Plan

1. **Architecture Matrix (`AxiomaticArchitectureMatrixTests`)**
   - Confirm all new files compile in their assigned layers (L1, L2, L4, L5, L6, L7) with zero upward edges, zero cross-layer cycles, and zero engine references in L1–L5.
2. **Unit Tests — Mapper (`NetherMonthlyMissionMapper`)**
   - Parses `mission_type = 4`, `situation_type = 120001`, `target_id = 1..4`, `require_value = 5/10/15/20`.
   - Assigns `Incomplete`, `EligibleToClaim`, `Claimed`, and `Unknown` (missing family key).
   - Multiple active `m_mission_terms`: selects latest `start_at`, tie-breaking by highest `id`.
   - Ignores unrelated `mission_type` / `situation_type` rows.
3. **Unit Tests — Policy (`NetherMonthlyCodeCollectionPolicy` via `NetherCodePolicy`)**
   - `MonthlyCodeCollection == null` produces identical results to existing `Equipment` mode.
   - Uncollected code unconditionally beats a higher-power combat code on spare capacity.
   - **Opposing-family uncollected acquisition**: With `Safe` held, an uncollected hard-safe `Risk` code (e.g. Nether 2) is accepted (bypasses `ResolveRetainedFamily` opposing-family purity).
   - **Unquantified uncollected code at capacity**: Bypasses `HasEquipmentSelectionEvidence` when hard-safe.
   - `GuaranteedUncollected` beats `LikelyUncollected`; `AlreadyCollectedThisTerm` does not qualify.
   - Closest-to-milestone fill-first selects family at `14/15` (gap 1) over family at `6/10` (gap 4).
   - Completed family (`EligibleToClaim` or `Claimed`) exits the pool; when all 4 families are complete, decision matches normal `Equipment` scoring identically.
   - Safety tie-break: `Safe` beats `Rush`/`Impact` beats `Risk`.
   - Hard gates inviolable: rejects crest-incompatible uncollected code and Nether 1 `< 100` erosion violation.
   - **Exact `Risk` rules**: `AdverseErosionAdjustment` blocked in both Nether 1 and Nether 2; `ConditionalFiftyToSeventy` enforces `IsConditionalRiskAllowed`; `MinimumErosionSeventy` requires `AllowsNether2HighErosionRisk`.
   - **`PossessionAmount == 0` guard**: Entry with `PossessionAmount == 0` is not treated as owned / upgrade-excluded.
   - Full-slot eviction: classifies erosion-reducing `Safe` codes (`ErosionAdditionDown` / `ErosionRateDown`) into Bucket 6 **before** collection-status buckets, never evicts them in Nether 1 (unless `HardExcluded`), evicts `HardExcluded` / `AlreadyCollectedThisTerm` / `ResearchPointBonus` / `LikelyUncollected` before `GuaranteedUncollected`, and never evicts Happening codes when non-happening exists.
   - **`DecisionEpoch` `0 -> 1` reroll behavior**: Fires on `DecisionEpoch == 0 && ReloadCount > CodeReloadReserve` when a feasible incomplete family exists; does **not** double-reroll when `DecisionEpoch > 0`; does **not** burn reloads chasing an infeasible family (e.g. blocked `Risk` in Nether 1).
   - Non-cancellable Happening offer bypasses monthly overlay.
   - `StrategyMode = Research` ignores `MonthlyCodeCollectionEnabled = true`.
   - `ResolveDecisionTier` returns `NetherCodeDecisionTier.MonthlyCodeCollection` for `"monthly-collection;"` detail prefix.
   - Nether 1 and Nether 2 distinct IDs both advance the same family pool independently.
4. **Persistence & Delta-Recording Tests (`NetherMonthlyCodeCollectionStore`)**
   - Uses `ConfigPathOverrideForTests` in isolated temp directory.
   - Atomic write produces valid JSON (no `userId`, no `milestones[]`) and leaves no `.tmp` files.
   - Corrupt JSON and wrong `schemaVersion` recover cleanly without throwing.
   - **Cold-start / expired term + provisional merge**: Acquisitions while `!HasAuthoritativeTerm` stay in `sessionProvisionalAcquiredCodeIds` (never written to disk, excluded during Codex-only fallback), merge into the first valid `termId > 0` sync, and clear `sessionProvisionalAcquiredCodeIds` immediately after merge.
   - **Cross-month run non-contamination**: Pre-existing `portfolio.CurrentCodes` are never dumped into `acquiredCodeIds`; only confirmed acquisition deltas (`afterOwned - beforeOwned`) are recorded.
   - **Eviction preserves `acquiredCodeIds`**: Replacing a previously acquired code keeps its ID in `acquiredCodeIds`.
   - Term ID change resets `acquiredCodeIds` (retaining only current-session provisional IDs).
5. **Wiring / Integration Tests**
   - Verify `MonthlyCodeCollection` snapshot and delta-recording wiring in `NetherBattleResultCodeCoordinator` (`:353`, `:554`) and `NetherAutoClimbController` (`:1416`, `:3034`, `:3976`).
   - Verify non-blocking `Begin` / `Poll` timeout (`15s`), retry cooldown (`60s`), cancellation on `Toggle()` off and `OnPluginUnload()`, and generation fencing against stale sync responses.
   - Release build warning-free (`dotnet build`).
   - Full test suite passes (`dotnet test`).
   - Confirm zero calls to `api/nether-mission/reward/receive` and zero `.GetAwaiter().GetResult()` on `UniTask` in new code.
