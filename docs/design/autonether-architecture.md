# AutoNether Architecture

Runtime ownership, compatibility, and verification for `AutoNether.dll`. The [behavior specification](../specs/evidence-backed-strategy-modes.md) defines policy; the [glossary](../../CONTEXT.md) defines domain terms.

## Product and startup

AutoNether is a BepInEx IL2CPP plugin with GUID `Abyss.AutoNether`, display name `Abyss AutoNether`, root namespace `AutoNether`, and hotkey F12. Configuration is `BepInEx/config/Abyss.AutoNether.cfg`; installation is `BepInEx/plugins/AutoNether/`.

`Plugin.Load()` binds logging, validates native compatibility, binds configuration, creates the hotkey component, installs registered Harmony patches, and initializes the controller, in that order. Validation failures log each incompatible contract and abort before configuration, components, patches, or controller initialization. This is the first executable plugin boundary, after managed assembly loading.

AbyssMod is an optional soft dependency. AutoNether has no `AbyssMod.dll` reference and owns its own configuration and lifecycle. Translation and F11 Auto-SL are separate products.

## Compatibility

`NetherNativeBindingCatalog` supplies shared descriptors for reflected methods and members. Validation checks declaring type, exact method identity, static/instance ownership, ordered parameter types, return type, required member paths, and registered Harmony targets. Enum contracts use three explicit modes: `ExactSet` (hard fail on missing, renumbered, or unexpected members for closed control-flow, flag, and buff-engine enums), `SubsetAuditAdditive` (hard fail on missing/renumbered required members; extra live members emit a startup warning for data-driven fail-closed enums including `Project.NetherCodeEffectType` with `Group = 100`), and `SubsetQuiet` (hard fail on missing/renumbered required members while ignoring unrelated game-wide additions). Generated closure callbacks and async state machines default to exact matching; opt-in bindings (`AllowAnchorSelfHeal` / `AllowStateMachineAnchorSelfHeal`) may self-heal ordinal drift only via Tier-1 exact -> Tier-2 unique outer-method anchor matching (with all 8 required state-machine members verified and passed via `resolvedTypeOverrides` into member validation), failing closed on 0 or >1 candidates.

`NetherCompiledInteropPreflight` resolves compiled game and Unity references, including direct calls and accessors. The optional display-coverage helper is decoupled via reflection in `NetherCodeDisplayCoverageAdapter` (binding `NetherCodeModel.CreateModel`, `Effects`, `AbilityEffect`, and `NetherAbyssCodePowerCalculator.CountOfBuffTarget`); missing or mismatched anchors degrade with a startup warning instead of failing load, and multi-entry `Group = 100` codes take `Max` across `AbilityEffect != null` entries (returning `false` if none). `ValidateMetadata` supports offline contract tests; runtime scene and popup instances are checked at their ownership boundaries. The startup log reports the method, generated-method, member, compiled-reference, self-healed, and warning counts actually checked.

`PatchManager.PatchTypes` is the installation list. Compatibility and contract tests cover battle lifecycle (`BattleQuestType` 110 and 111), floor selection, checkpoint/start/result flows (`NetherQuestBattleResultModel.NetherType` for cold-start resolution), interaction popups (including `AbyssCodeLevelUpPopup`, cancel-only `NetherErosionCautionPopup`, `Roulette`, `GreedAltar`, and standalone `CodeOverflowReplace`), `MNetherCodeLevelEffects`, `MNetherCodeEffectGroups` (`Group = 100`), `MNetherMapDifficulties`, `MNetherFloorEventRelations`, `AbilityScopeEnemySide`, Code transactions, and battle-setting accessors.

For a game update, verify current assembly hashes, exact types and signatures, and relevant decompiled control flow using read-only inputs. Update bindings, characterization tests, and affected current rules together. A game-design conflict overrides an approved requirement only with that evidence, as required by [AGENTS.md](../../AGENTS.md). The verified interop anchor is `BepInEx/interop/assembly-hash.txt` `1697466ce8e4f58e7d9d709fc90196c0` and `Project.dll` SHA-256 `16ea682376a30c5ef377b6700560a9b9953b36b96c1452da1c483f7a05b49169` (recorded in `evidence/fresh-20261229/hashes.txt`).

## Runtime responsibilities

| Area | Main code | Responsibility |
|---|---|---|
| Entry and configuration | `Core/Plugin.cs`, `Config.cs`, `Hotkey.cs`, `ConfigAutoReload.cs` | Validate startup, bind settings, poll stable file changes, and dispatch F12/update ticks. |
| Lifecycle observations | `Patches/` | Report native controllers, popups, tasks, and terminal boundaries. |
| Flow ownership | `NetherAutoClimbController`, `NetherAutoClimbStateMachine`, lifecycle coordinators | Own phases and parent/child transactions; wait and reconcile before advancing. |
| Native adaptation | `Interop/NetherRuntimeBridge*.cs`, `Interop/NetherMasterDataSemanticProvider.cs`, `Interop/NetherInteropTargetCatalog.cs`, `Interop/NetherNativeCompatibilityPreflight.cs`, `Interop/NetherBattleSettingsNativeAccessor.cs` | Bind live owners, capture snapshots, adapt `MasterDataStore` into typed semantic scopes, invoke proven native flows, and observe results. |
| Decisions | `Semantics/NetherMasterDataSemanticCatalog.cs`, `Semantics/NetherCodeLevelSemantics.cs`, Code, route, event, erosion, and boundary policies | Decode deterministic game rules and compare authoritative options after safety and compatibility checks. |
| Diagnostics and recovery | Audit services and battle-settings lease services | Explain decisions and retain restoration state across interruptions. |

A mutation requires enabled automation, a current native owner, matching decision/snapshot generations, and exclusive transaction ownership. Pending tasks block progress without synchronous result retrieval or replay. Confirmation invalidates unexecuted route valuation; planning resumes from fresh state after terminal confirmation or an exact child handoff.

Popup readiness is polled only while its owner remains current. Candidate-local rejection uses native cancel/decline when legal. Structural binding, callback, or owner ambiguity produces `BindingUnavailable`; unsafe branches and unknown dependent content are excluded locally where possible.

### Typed semantic evidence

`Plugin.Load()` registers `NetherMasterDataSemanticProvider.CreateScope` as the default semantic-provider factory while preserving `NetherAutoClimbController.RegisterTypedSemanticProviderFactory` overrides. The provider reads `MasterDataStore` (`MItems`, optional-guarded `MNetherFloorShopContents`, `MNetherFloorEventRelations`, and `MNetherCodeEffectGroups`, `MNetherFloorBattles`, `MNetherFloorEvents`, `MNetherFloorEventParts`) into `NetherMasterDataSemanticCatalog` (`L2`) bound to the current snapshot fingerprint.

The catalog classifies equipment bag tiers strictly by `MItems` `type=91` ID, rarity, and slot whitelists (never shop price), Shop Treasure Keys (`content_type=166`, `100` Gold in `Nether2`, `200` Gold in `Nether1`), and unambiguous `MNetherFloorBattles` tiers (`type=1/2/3`, matching `Project.Master.NetherFloorType`). For `target_type=8` Event Battles, it emits exact multi-slot `MNetherFloorEventParts` HP and erosion deltas alongside `ActiveCodeErosion` proof. For `NetherCodeEffectType.Group = 100`, `NetherActiveCodeErosionProjectionMapper` expands `MNetherCodeEffectGroups` deterministically into `ErosionEffects` and `CodeHash`, failing closed on missing, empty, invalid, or nested groups; single-ability mechanic capture resolves unique ability children and fails closed on 0 or >=2 ability children. Unknown or malformed rows fail closed and stop only their dependent actions. Binding compatibility alone does not establish semantic completeness.

## Battle tasks and settings

The native ABI battle-start detour (installed after AbyssMod via `SoftDependency`) captures the final Nether `StartQuestAsync` task after optional F11 wrapping. AutoNether waits while it is pending, continues once after successful reconciliation, and pauses on fault or cancellation. F12 does not read or change F11 state, cancel its work, or replay its request.

Battle-setting leases temporarily enable native Auto and maximum speed. Restoration is required at battle termination, F12 disable, terminal pause, unload, and crash recovery. The record lives at `BepInEx/config/Abyss.AutoNether/battle-settings-lease.json`. Exact native accessors must confirm restoration before the record is removed; unresolved restoration blocks route mutation.

## Build and verification

The plugin targets .NET 6; tests target .NET 8. Set `ABYSS_GAME_DIR` to the game root so the projects can resolve `BepInEx/interop` and test-time `BepInEx/core` assemblies. The default Release artifact is `release/Release/net6.0/AutoNether.dll`.

Run restore, tests, builds, decompilation, and binary inspection in ephemeral Docker containers. Check `docker info` first. Use a versioned image suitable for the tool, such as `mcr.microsoft.com/dotnet/sdk:8.0` for this solution. Mount source and game inputs read-only with explicit `--mount type=bind` arguments; build from a disposable copy inside the container. Limit writable host mounts to the artifact directory that needs output.

From that disposable repository copy, with `ABYSS_GAME_DIR` set to the container's game mount:

```sh
dotnet restore AutoNether.sln
dotnet test AutoNether.Tests/AutoNether.Tests.csproj --no-restore
dotnet build AutoNether.sln -c Release --no-restore -warnaserror
sh scripts/verify-product-isolation.sh
sh scripts/verify-release.sh release/Release/net6.0/AutoNether.dll
```

Verification requires current native compatibility tests, focused policy/lifecycle regressions, the full test suite, a warning-free Release build, both audits, and `git diff --check`. These are gates, not a claim that the current checkout has passed them.

The isolation script checks product identities, forbidden cross-product source dependencies, and final-task capture. The Release script checks DLL identity strings and forbidden symbols using `strings -el`; its container must provide that tool.

Deploy only the verified DLL to `BepInEx/plugins/AutoNether/` and compare SHA-256 with the build artifact. Deployment does not launch the game or modify unrelated files.

## Source navigation

Source files under `AutoNether/` follow a strictly lower-triangular 7-layer axiomatic layout (`AutoNether.Tests/AxiomaticArchitectureMatrixTests.cs` enforces compiled-IL and source-level compliance); regression and contract tests are under `AutoNether.Tests/`:

- `AutoNether/Domain/` (`L1`): Pure immutable records, enums, value structs, and runtime callback seams (`NetherRuntimeSeams.cs`, `NetherAutoClimbModels.cs`, `NetherStrategyEvidence.cs`, `NetherShopProcurementCommitment.cs`).
- `AutoNether/Semantics/` (`L2`): Deterministic game mechanics, erosion arithmetic, semantic mappers, and MasterData catalogs (`NetherErosionPolicy.cs`, `NetherCanonicalRewardTierProvider.cs`, `NetherResearchObjectivePolicy.cs`, `NetherStrategyEvidenceMapper.cs`, `NetherMasterDataSemanticCatalog.cs`, `NetherCodeLevelSemantics.cs`).
- `AutoNether/Safety/` (`L3`): Single-floor, projection, and complete-horizon survival/erosion safety evaluators (`NetherFloorSafetyEvaluator.cs`, `NetherRouteHorizonSafetyPolicy.cs`).
- `AutoNether/Strategy/` (`L4`): Code valuation/policy, event/treasure/shop policy, run-boundary/checkpoint policies, and route planning (`NetherCodePolicy.cs`, `NetherEventPolicy.cs`, `NetherRouteEncounterVectorPolicy.cs`, `NetherRoutePlanner.cs`, `NetherRunBoundaryPolicy.cs`).
- `AutoNether/Orchestration/` (`L5`): State machines, coordinators, leases, transaction composers, reconcile policies, and audits (`NetherRouteSafetyProductionCoordinator.cs`, `NetherBattleSettingsLease.cs`, `NetherPopupDispatchPolicy.cs`, `NetherAutoClimbDiagnostics.cs`).
- `AutoNether/Interop/` (`L6`): IL2CPP/Unity/`Project.dll` adapters, `MasterDataStore` semantic provider, task invokers/pollers, preflight, and split `NetherRuntimeBridge*.cs` partials (`NetherMasterDataSemanticProvider.cs`, `NetherInteropTargetCatalog.cs`, `NetherNativeCompatibilityPreflight.cs`, `NetherBattleSettingsNativeAccessor.cs`).
- `AutoNether/Core/` and `AutoNether/Patches/` (`L7`): Plugin lifecycle, config, hotkey, controller loop, and Harmony patches (`Plugin.cs`, `NetherAutoClimbController.cs`, `PatchManager.cs`).
