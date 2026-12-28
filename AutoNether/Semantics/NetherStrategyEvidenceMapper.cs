#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

/// <summary>
/// Deep-copy mapper for the public policy seam.  The authoritative server identity is the only
/// package-wide requirement; malformed optional evidence invalidates just that component.
/// </summary>
internal static class NetherStrategyEvidenceMapper
{
    private static readonly NetherCodeFamily[] Families =
    {
        NetherCodeFamily.Rush,
        NetherCodeFamily.Impact,
        NetherCodeFamily.Safe,
        NetherCodeFamily.Risk,
    };

    public static NetherStrategyEvidenceMapResult Map(NetherStrategyEvidenceMapRequest? request)
    {
        if (request?.Snapshot == null)
            return NetherStrategyEvidenceMapResult.Failure("authoritative-strategy-snapshot-unavailable");
        if (request.EvidenceVersion != NetherStrategyEvidenceContract.CurrentVersion)
            return NetherStrategyEvidenceMapResult.Failure("invalid-strategy-evidence-version");

        NetherSnapshot snapshot = request.Snapshot;
        NetherStrategyEvidenceIdentity identity = request.Identity;
        bool floorSelectionOwner = identity.ControllerOwnerGeneration == identity.RuntimeGeneration
            && identity.EnteredSubsceneGeneration == identity.RuntimeGeneration;
        bool resultOwnedCode = identity.ControllerOwnerGeneration > 0
            && identity.EnteredSubsceneGeneration == 0;
        if (identity.RuntimeGeneration <= 0 || (!floorSelectionOwner && !resultOwnedCode))
        {
            return NetherStrategyEvidenceMapResult.Failure("invalid-strategy-evidence-owner-binding");
        }
        if (identity.SnapshotFingerprint != snapshot.Fingerprint)
            return NetherStrategyEvidenceMapResult.Failure("strategy-evidence-snapshot-binding-mismatch");
        if (snapshot.NetherId <= 0 || snapshot.MapId <= 0
            || snapshot.MasterMaxFloorLevel < 1
            || snapshot.AuthoritativeBossFloorLevels == null
            || snapshot.AuthoritativeBossFloorLevels.Count == 0)
        {
            return NetherStrategyEvidenceMapResult.Failure("invalid-authoritative-strategy-snapshot");
        }

        NetherStrategyEvidenceComponent<NetherStrategyPartyProfile> party = MapParty(
            request.Party,
            request.PartyUnknownReason
        );
        NetherStrategyEvidenceComponent<NetherStrategyOwnedCodeEvidence> ownedCodes = MapCodes(
            request.OwnedCodes,
            request.OwnedCodesUnknownReason
        );
        NetherStrategyEvidenceComponent<NetherStrategyResearchEvidence> research = MapResearch(
            request.Research,
            request.ResearchUnknownReason
        );
        NetherStrategyEvidenceComponent<NetherStrategyNativeMechanicsEvidence> nativeMechanics =
            MapMechanics(
                request.NativeMechanics,
                request.NativeMechanicsUnknownReason
            );
        NetherStrategyEvidenceComponent<NetherStrategyVisibleMapEvidence> visibleMap = MapVisible(
            request.VisibleMap,
            request.VisibleMapUnknownReason
        );
        var package = new NetherStrategyEvidencePackage
        {
            Identity = identity,
            EvidenceVersion = request.EvidenceVersion,
            EvidenceAudit = NetherStrategyEvidenceAuditFactory.Create(
                identity,
                request.EvidenceVersion,
                request.StrategyMode,
                request.ResearchPrimaryFamily,
                request.ResearchSecondaryFamily,
                party,
                research,
                nativeMechanics,
                snapshot.RunKind,
                visibleMap
            ),
            Server = CopyServer(snapshot),
            Party = party,
            OwnedCodes = ownedCodes,
            Research = research,
            NativeMechanics = nativeMechanics,
            VisibleMap = visibleMap,
            DisplayDiagnostics = CopyDiagnostics(request.DisplayDiagnostics),
        };
        return NetherStrategyEvidenceMapResult.Success(package);
    }

    private static NetherStrategyServerEvidence CopyServer(NetherSnapshot snapshot) => new()
    {
        Status = snapshot.Status,
        NetherId = snapshot.NetherId,
        MapId = snapshot.MapId,
        CurrentFloorId = snapshot.CurrentFloorId,
        CurrentNodeId = snapshot.CurrentNodeId,
        FloorLevel = snapshot.FloorLevel,
        FloorIndex = snapshot.FloorIndex,
        ErosionPoint = snapshot.ErosionPoint,
        TicketCount = snapshot.TicketCount,
        SignalCount = snapshot.SignalCount,
        TreasureKeyCount = snapshot.TreasureKeyCount,
        NetherGold = snapshot.NetherGold,
        CodeCapacity = snapshot.CodeCapacity,
        CodeReloadCount = snapshot.CodeReloadCount,
        RecoveryFloorLevel = snapshot.RecoveryFloorLevel,
        MasterMaxFloorLevel = snapshot.MasterMaxFloorLevel,
        BossFloorLevels = ReadOnly(snapshot.AuthoritativeBossFloorLevels.ToArray()),
        RunKind = snapshot.RunKind,
        MaxErosionPoint = snapshot.MaxErosionPoint,
        DifficultyLevel = snapshot.DifficultyLevel,
        FreePlayStack = snapshot.FreePlayStack,
        LastCodeLotteRarityType = snapshot.LastCodeLotteRarityType,
        DifficultyErosionBonus = snapshot.DifficultyErosionBonus,
    };

    private static NetherStrategyEvidenceComponent<NetherStrategyPartyProfile> MapParty(
        IReadOnlyList<NetherStrategyPartyMember>? source,
        string sourceUnknownReason
    )
    {
        if (source == null)
            return NetherStrategyEvidenceComponent<NetherStrategyPartyProfile>.Unknown(
                ExactOrFallback(sourceUnknownReason, "party-profile-unavailable")
            );
        if (source.Count == 0)
            return NetherStrategyEvidenceComponent<NetherStrategyPartyProfile>.Unknown("party-profile-empty");

        var members = new List<NetherStrategyPartyMember>(source.Count);
        var characterIds = new HashSet<long>();
        var partyIndexes = new HashSet<int>();
        foreach (NetherStrategyPartyMember? member in source)
        {
            if (member == null || member.CharacterId <= 0 || member.PartyIndex < 0
                || member.PartyPosition == NetherPartyPosition.Unknown
                || member.ElementType < 0 || member.Crest == NetherCrestIdentity.Unknown
                || member.HpPermille is < 0 or > 1000 || member.Level < 1
                || member.LimitBreakCount < 0 || !characterIds.Add(member.CharacterId)
                || !partyIndexes.Add(member.PartyIndex))
            {
                return NetherStrategyEvidenceComponent<NetherStrategyPartyProfile>.Unknown(
                    "invalid-party-profile-member"
                );
            }
            bool parameterEvidenceCopied = TryCopyEffectiveParameters(
                member,
                out IReadOnlyList<NetherStrategyEffectiveParameter>? effectiveParameters,
                out IReadOnlyList<NetherStrategyParameterCalculationEvidence>? calculations
            );
            if (!parameterEvidenceCopied)
            {
                effectiveParameters = Array.Empty<NetherStrategyEffectiveParameter>();
                calculations = Array.Empty<NetherStrategyParameterCalculationEvidence>();
            }

            bool nativeParametersCopied = TryCopyNamed(
                member.NativeParameters,
                out IReadOnlyList<NetherStrategyNamedValue>? parameters
            );
            if (!nativeParametersCopied)
                parameters = Array.Empty<NetherStrategyNamedValue>();

            IReadOnlyList<NetherStrategyAbilityEffect>? character = null;
            IReadOnlyList<NetherStrategyAbilityEffect>? equipment = null;
            IReadOnlyList<NetherStrategyAbilityEffect>? general = null;
            string abilityCopyError = string.Empty;
            bool abilityContractValid = TryValidateAbilityContract(member, out abilityCopyError);
            bool abilityEvidenceCopied = abilityContractValid
                && TryCopyEffects(
                    "CharacterAbilityEffects",
                    member.CharacterAbilityEffects,
                    out character,
                    out abilityCopyError
                )
                && TryCopyEffects(
                    "EquipmentAbilityEffects",
                    member.EquipmentAbilityEffects,
                    out equipment,
                    out abilityCopyError
                )
                && TryCopyEffects(
                    "GeneralAbilityEffects",
                    member.GeneralAbilityEffects,
                    out general,
                    out abilityCopyError
                );
            if (!abilityEvidenceCopied)
            {
                character = Array.Empty<NetherStrategyAbilityEffect>();
                equipment = Array.Empty<NetherStrategyAbilityEffect>();
                general = Array.Empty<NetherStrategyAbilityEffect>();
            }

            // Character identity, row, element, crest and life state are direct fields on the
            // native NetherPartyCharacterModel. Parameter calculators, raw diagnostic tables and
            // ability graphs are optional dependent components. A malformed optional component
            // must remain unknown locally; erasing the whole party also erases authoritative target
            // matching and turns every otherwise usable Code into a false evidence failure.
            members.Add(member with
            {
                EffectiveParametersKnown = parameterEvidenceCopied
                    && member.EffectiveParametersKnown,
                EffectiveParameters = effectiveParameters!,
                EffectiveParametersUnknownReason = parameterEvidenceCopied
                    ? member.EffectiveParametersUnknownReason
                    : "invalid-effective-party-parameter-native-input",
                ParameterCalculationsKnown = parameterEvidenceCopied
                    && member.ParameterCalculationsKnown,
                ParameterCalculations = calculations!,
                ParameterCalculationsUnknownReason = parameterEvidenceCopied
                    ? member.ParameterCalculationsUnknownReason
                    : "invalid-party-parameter-calculation-native-input",
                ContinuousAttackCountMaximumKnown = parameterEvidenceCopied
                    && member.ContinuousAttackCountMaximumKnown,
                ContinuousAttackCountMaximumUnknownReason = parameterEvidenceCopied
                    ? member.ContinuousAttackCountMaximumUnknownReason
                    : "invalid-live-continuous-attack-maximum-native-input",
                NativeParameters = parameters!,
                CharacterAbilityEffects = character!,
                EquipmentAbilityEffects = equipment!,
                GeneralAbilityEffects = general!,
                AbilityMechanicsKnown = abilityEvidenceCopied
                    && member.AbilityMechanicsKnown,
                AbilityMechanicsUnknownReason = abilityEvidenceCopied
                    ? member.AbilityMechanicsUnknownReason
                    : !member.AbilityMechanicsKnown
                        && !string.IsNullOrWhiteSpace(member.AbilityMechanicsUnknownReason)
                        ? member.AbilityMechanicsUnknownReason
                        : "invalid-party-ability-evidence-native-input:"
                            + member.CharacterId + ":" + abilityCopyError,
            });
        }
        return NetherStrategyEvidenceComponent<NetherStrategyPartyProfile>.Known(
            new NetherStrategyPartyProfile(ReadOnly(members.ToArray()))
        );
    }

    private static bool TryCopyEffectiveParameters(
        NetherStrategyPartyMember member,
        out IReadOnlyList<NetherStrategyEffectiveParameter>? copied,
        out IReadOnlyList<NetherStrategyParameterCalculationEvidence>? calculations
    )
    {
        copied = null;
        calculations = null;
        if (member.EffectiveParameters == null
            || member.ParameterCalculations == null
            || member.EffectiveParametersKnown
                && (member.EffectiveParameters.Count == 0
                    || member.EffectiveParameters.Any(row =>
                        row.Kind == NetherCharacterParameterKind.None || row.Value < 0)
                    || member.EffectiveParameters.GroupBy(row => row.Kind).Any(group => group.Count() != 1))
            || !member.EffectiveParametersKnown
                && string.IsNullOrWhiteSpace(member.EffectiveParametersUnknownReason)
            || member.ParameterCalculationsKnown
                && (member.ParameterCalculations.Count == 0
                    || member.ParameterCalculations.Any(row =>
                        row.Kind == NetherCharacterParameterKind.None
                        || row.CharacterValue < 0
                        || row.EquipmentValue < 0
                        || row.SupportBuff < 0)
                    || member.ParameterCalculations.GroupBy(row => row.Kind)
                        .Any(group => group.Count() != 1))
            || !member.ParameterCalculationsKnown
                && string.IsNullOrWhiteSpace(member.ParameterCalculationsUnknownReason)
            || member.ContinuousAttackCountMaximumKnown
                && member.ContinuousAttackCountMaximum < 0
            || !member.ContinuousAttackCountMaximumKnown
                && string.IsNullOrWhiteSpace(member.ContinuousAttackCountMaximumUnknownReason))
        {
            return false;
        }
        copied = ReadOnly(member.EffectiveParameters.ToArray());
        calculations = ReadOnly(member.ParameterCalculations.ToArray());
        return true;
    }

    private static NetherStrategyEvidenceComponent<NetherStrategyOwnedCodeEvidence> MapCodes(
        NetherStrategyOwnedCodeEvidence? source,
        string sourceUnknownReason
    )
    {
        if (source == null)
            return NetherStrategyEvidenceComponent<NetherStrategyOwnedCodeEvidence>.Unknown(
                ExactOrFallback(sourceUnknownReason, "owned-code-evidence-unavailable")
            );
        if (source.Codes == null || source.CategorySkills == null
            || source.Capacity < 1 || source.Rerolls < 0)
        {
            return NetherStrategyEvidenceComponent<NetherStrategyOwnedCodeEvidence>.Unknown("invalid-owned-code-contract");
        }

        NetherCodeState[] positive = source.Codes
            .Where(code => code != null && code.PossessionAmount > 0)
            .Select(code => code with { })
            .OrderBy(code => code.CodeId)
            .ToArray();
        if (positive.Any(code => code.CodeId <= 0 || code.Family == NetherCodeFamily.Unknown)
            || positive.GroupBy(code => code.CodeId).Any(group => group.Count() != 1)
            || positive.Length > source.Capacity)
        {
            return NetherStrategyEvidenceComponent<NetherStrategyOwnedCodeEvidence>.Unknown("invalid-positive-owned-code-set");
        }

        var skills = new List<NetherStrategyCategorySkill>(source.CategorySkills.Count);
        foreach (NetherStrategyCategorySkill? skill in source.CategorySkills)
        {
            if (skill == null || skill.SkillId <= 0 || skill.Counter < 1
                || skill.Family == NetherCodeFamily.Unknown)
            {
                return NetherStrategyEvidenceComponent<NetherStrategyOwnedCodeEvidence>.Unknown("invalid-code-category-skill-row");
            }
            skills.Add(skill with { });
        }
        if (skills.GroupBy(skill => skill.SkillId).Any(group => group.Count() != 1))
            return NetherStrategyEvidenceComponent<NetherStrategyOwnedCodeEvidence>.Unknown("duplicate-code-category-skill-row");

        NetherStrategyDecodedCodeEffect[] effects = positive.Select(code =>
            new NetherStrategyDecodedCodeEffect(
                code.CodeId,
                code.MasterEffectType,
                code.EffectParameter1,
                code.EffectParameter2,
                code.EffectParameter3,
                code.AbilityAssetId,
                code.EffectSemanticsKnown,
                code.EffectSemanticsKnown ? string.Empty : "code-effect-semantics-unknown:" + code.CodeId
            )
        ).ToArray();
        NetherStrategyFamilyCount[] counts = Families.Select(family =>
        {
            int owned = positive.Count(code => code.Family == family);
            int opposing = positive.Count(code => code.Family == Opposing(family));
            return new NetherStrategyFamilyCount(family, owned, opposing, Math.Max(0, owned - opposing));
        }).ToArray();

        return NetherStrategyEvidenceComponent<NetherStrategyOwnedCodeEvidence>.Known(
            new NetherStrategyOwnedCodeEvidence(ReadOnly(positive), source.Capacity, source.Rerolls)
            {
                DecodedEffects = ReadOnly(effects),
                CategorySkills = ReadOnly(skills.ToArray()),
                FamilyCounts = ReadOnly(counts),
            }
        );
    }

    private static NetherStrategyEvidenceComponent<NetherStrategyResearchEvidence> MapResearch(
        IReadOnlyList<NetherStrategyResearchFamilyState>? source,
        string sourceUnknownReason
    )
    {
        if (source == null)
            return NetherStrategyEvidenceComponent<NetherStrategyResearchEvidence>.Unknown(
                ExactOrFallback(sourceUnknownReason, "research-evidence-unavailable")
            );
        NetherStrategyResearchFamilyState[] copied = source.ToArray();
        if (copied.Length != Families.Length
            || copied.Any(row => !Families.Contains(row.Family)
                || row.WalletPoints < 0
                || row.ProjectedNormalSettlementPoints < 0
                || row.TechnologyResearchRate < 0
                || row.SettlementAcquiredCodeCount < 0
                || !row.IsProjectedNormalSettlementKnown
                    && string.IsNullOrWhiteSpace(row.ProjectionUnknownReason))
            || copied.GroupBy(row => row.Family).Any(group => group.Count() != 1))
        {
            return NetherStrategyEvidenceComponent<NetherStrategyResearchEvidence>.Unknown("invalid-research-family-evidence");
        }
        copied = copied.OrderBy(row => (int)row.Family).ToArray();
        return NetherStrategyEvidenceComponent<NetherStrategyResearchEvidence>.Known(
            new NetherStrategyResearchEvidence(ReadOnly(copied))
        );
    }

    private static NetherStrategyEvidenceComponent<NetherStrategyNativeMechanicsEvidence> MapMechanics(
        IReadOnlyList<NetherStrategyNativeMechanic>? source,
        string sourceUnknownReason
    )
    {
        if (source == null)
            return NetherStrategyEvidenceComponent<NetherStrategyNativeMechanicsEvidence>.Unknown(
                ExactOrFallback(sourceUnknownReason, "native-mechanics-unavailable")
            );
        var copied = new List<NetherStrategyNativeMechanic>(source.Count);
        foreach (NetherStrategyNativeMechanic? mechanic in source)
        {
            NetherStrategyAbilityEffectEvidence abilityEffectSource = mechanic?.AbilityEffect
                ?? new NetherStrategyAbilityEffectEvidence(NetherStrategyAbilityEffectKind.Unknown);
            if (mechanic is { IsKnown: false }
                && !abilityEffectSource.IsKnown
                && string.IsNullOrWhiteSpace(abilityEffectSource.UnknownReason)
                && !string.IsNullOrWhiteSpace(mechanic.UnknownReason))
            {
                // A runtime row can be component-locally unknown before an effect subtype exists.
                // Retain the exact row error on that smallest nested component instead of
                // collapsing the complete mechanics collection into a generic invalid row.
                abilityEffectSource = abilityEffectSource with
                {
                    ParametersKnown = false,
                    ParameterUnknownReason = mechanic.UnknownReason,
                    UnknownReason = mechanic.UnknownReason,
                };
            }
            if (mechanic == null || mechanic.MechanicId <= 0
                || mechanic.Triggers == null
                || mechanic.BuffStrategies == null
                || !TryCopyTarget(mechanic.Target, out NetherStrategyTargetEvidence target, out _)
                || mechanic.Duration < 0 || mechanic.Cap < 0
                || (mechanic.PartyCoverageKnown && mechanic.PartyCoverage < 0)
                || !TryCopyAbilityEffect(
                    abilityEffectSource,
                    out NetherStrategyAbilityEffectEvidence abilityEffect,
                    out _
                )
                || !TryCopyBuffStrategies(
                    mechanic.BuffStrategies,
                    out IReadOnlyList<NetherStrategyBuffEvidence>? buffStrategies,
                    out _
                )
                || mechanic.IsKnown
                    && (mechanic.SourceEffectType == NetherCodeMasterEffectType.Unknown
                        || mechanic.Triggers.Count == 0
                        || mechanic.Triggers.Any(trigger => !trigger.IsKnown)
                        || !mechanic.Target.IsKnown
                        || !mechanic.AbilityEffect.IsKnown)
                || !mechanic.IsKnown && string.IsNullOrWhiteSpace(mechanic.UnknownReason))
            {
                return NetherStrategyEvidenceComponent<NetherStrategyNativeMechanicsEvidence>.Unknown("invalid-native-mechanic-row");
            }
            copied.Add(mechanic with
            {
                Triggers = ReadOnly(mechanic.Triggers.Select(CopyTrigger).ToArray()),
                Target = target,
                AbilityEffect = abilityEffect,
                BuffStrategies = buffStrategies!,
            });
        }
        if (copied.GroupBy(row => row.MechanicId).Any(group => group.Count() != 1))
            return NetherStrategyEvidenceComponent<NetherStrategyNativeMechanicsEvidence>.Unknown("duplicate-native-mechanic-row");
        return NetherStrategyEvidenceComponent<NetherStrategyNativeMechanicsEvidence>.Known(
            new NetherStrategyNativeMechanicsEvidence(ReadOnly(copied.ToArray()))
        );
    }

    private static NetherStrategyEvidenceComponent<NetherStrategyVisibleMapEvidence> MapVisible(
        NetherStrategyVisibleMapEvidence? source,
        string sourceUnknownReason
    )
    {
        if (source == null)
            return NetherStrategyEvidenceComponent<NetherStrategyVisibleMapEvidence>.Unknown(
                ExactOrFallback(sourceUnknownReason, "visible-map-evidence-unavailable")
            );
        if (source.Floors == null || source.ContentRows == null)
            return NetherStrategyEvidenceComponent<NetherStrategyVisibleMapEvidence>.Unknown("invalid-visible-map-contract");
        if (source.Floors.Count == 0 || source.ContentRows.Count == 0)
            return NetherStrategyEvidenceComponent<NetherStrategyVisibleMapEvidence>.Unknown(
                "visible-route-vector-unavailable-for-production"
            );

        // Native NetherFloorModel.IsSecretFloor (mapped to IsHidden) is a static
        // MNetherFloorRestricts membership flag that remains true after a secret floor
        // unlocks and even while the player stands on it. IsUnlocked (entity.is_hidden == 0
        // or UnlockFloor()) is the authoritative visibility/accessibility gate.
        NetherFloorNode[] floors = source.Floors
            .Where(floor => floor != null && floor.IsUnlocked)
            .Select(floor => floor with
            {
                PreviousFloorIds = ReadOnly((floor.PreviousFloorIds ?? Array.Empty<long>()).ToArray()),
            })
            .OrderBy(floor => floor.FloorLevel)
            .ThenBy(floor => floor.ApiFloorIndex)
            .ToArray();
        if (floors.Any(floor => floor.NodeId <= 0 || floor.FloorId <= 0)
            || floors.GroupBy(floor => floor.NodeId).Any(group => group.Count() != 1))
        {
            return NetherStrategyEvidenceComponent<NetherStrategyVisibleMapEvidence>.Unknown("invalid-visible-floor-row");
        }
        var nodeIds = new HashSet<long>(floors.Select(floor => floor.NodeId));
        var rows = new List<NetherStrategyVisibleContentRow>();
        foreach (NetherStrategyVisibleContentRow? row in source.ContentRows)
        {
            if (row == null || row.Kind == NetherStrategyVisibleContentKind.Unknown
                || row.NodeId <= 0 || row.MasterRowId < 0
                || row.MasterRowId == 0
                    && row.IsKnown
                    && !NetherCanonicalRewardTierProvider.IsAuthoritativeShopKeyRow(row)
                || row.ContentId < 0
                || row.ContentId == 0
                    && row.IsKnown
                    && row.Kind is not (
                        NetherStrategyVisibleContentKind.Resource
                        or NetherStrategyVisibleContentKind.ShopInventory
                    )
                || !nodeIds.Contains(row.NodeId)
                || row.Amount < 0 || row.Cost < 0 || row.Rank < 0 || row.Weight < 0
                || !TryCopyNamed(row.RawValues, out IReadOnlyList<NetherStrategyNamedValue>? rawValues)
                || !TryCopyEventOptions(
                    row.EventOptions,
                    out IReadOnlyList<NetherStrategyVisibleEventOptionEvidence>? eventOptions
                )
                || !row.IsKnown && string.IsNullOrWhiteSpace(row.UnknownReason))
            {
                return NetherStrategyEvidenceComponent<NetherStrategyVisibleMapEvidence>.Unknown("invalid-visible-content-row");
            }
            rows.Add(row with
            {
                RawValues = rawValues!,
                EventOptions = eventOptions!,
            });
        }
        return NetherStrategyEvidenceComponent<NetherStrategyVisibleMapEvidence>.Known(
            new NetherStrategyVisibleMapEvidence(ReadOnly(floors), ReadOnly(rows.ToArray()))
        );
    }

    private static IReadOnlyList<NetherStrategyDisplayDiagnostic> CopyDiagnostics(
        IReadOnlyList<NetherStrategyDisplayDiagnostic>? source
    ) => ReadOnly((source ?? Array.Empty<NetherStrategyDisplayDiagnostic>())
        .Where(row => row.CodeId > 0)
        .ToArray());

    private static string ExactOrFallback(string exact, string fallback) =>
        string.IsNullOrWhiteSpace(exact) ? fallback : exact;

    private static NetherStrategyTriggerEvidence CopyTrigger(
        NetherStrategyTriggerEvidence trigger
    ) => trigger with
    {
        ControlRelationships = trigger.ControlRelationships with
        {
            LevelProbabilityPermille = trigger.ControlRelationships.LevelProbabilityPermille.ToArray(),
            ExecuteCountLimit = trigger.ControlRelationships.ExecuteCountLimit == null
                ? null
                : trigger.ControlRelationships.ExecuteCountLimit with
                {
                    LevelCountLimits = trigger.ControlRelationships.ExecuteCountLimit.LevelCountLimits.ToArray(),
                },
            SituationCosts = trigger.ControlRelationships.SituationCosts.Select(cost => cost with
            {
                LevelBuffTypes = cost.LevelBuffTypes.ToArray(),
                LevelStacks = cost.LevelStacks.ToArray(),
            }).ToArray(),
        },
    };

    private static bool TryCopyEventOptions(
        IReadOnlyList<NetherStrategyVisibleEventOptionEvidence>? source,
        out IReadOnlyList<NetherStrategyVisibleEventOptionEvidence>? copied
    )
    {
        copied = null;
        if (source == null)
            return false;
        var options = new List<NetherStrategyVisibleEventOptionEvidence>(source.Count);
        foreach (NetherStrategyVisibleEventOptionEvidence? option in source)
        {
            if (option == null || option.OptionNumber < 1 || option.EventPartId <= 0
                || option.Effects == null || option.Effects.Count != 4)
            {
                return false;
            }
            NetherStrategyVisibleEventEffectEvidence[] effects = option.Effects.ToArray();
            if (effects.Any(effect => effect == null
                    || effect.Source == NetherStrategyVisibleEventEffectSource.Unknown
                    || !effect.IsKnown && string.IsNullOrWhiteSpace(effect.UnknownReason)))
            {
                return false;
            }
            options.Add(option with { Effects = effects });
        }
        copied = options.ToArray();
        return true;
    }

    private static bool TryCopyNamed(
        IReadOnlyList<NetherStrategyNamedValue>? source,
        out IReadOnlyList<NetherStrategyNamedValue>? copied
    )
    {
        copied = null;
        if (source == null)
            return false;
        NetherStrategyNamedValue[] values = source.ToArray();
        if (values.Any(value => string.IsNullOrWhiteSpace(value.Name))
            || values.GroupBy(value => value.Name, StringComparer.Ordinal).Any(group => group.Count() != 1))
            return false;
        copied = ReadOnly(values);
        return true;
    }

    private static bool TryValidateAbilityContract(
        NetherStrategyPartyMember member,
        out string error
    )
    {
        if (!ValidateAbilityEffectListContract(
                member.CharacterAbilityEffects,
                "CharacterAbilityEffects",
                member.AbilityMechanicsKnown,
                out error
            )
            || !ValidateAbilityEffectListContract(
                member.EquipmentAbilityEffects,
                "EquipmentAbilityEffects",
                member.AbilityMechanicsKnown,
                out error
            )
            || !ValidateAbilityEffectListContract(
                member.GeneralAbilityEffects,
                "GeneralAbilityEffects",
                member.AbilityMechanicsKnown,
                out error
            ))
        {
            return false;
        }
        if (!member.AbilityMechanicsKnown
            && string.IsNullOrWhiteSpace(member.AbilityMechanicsUnknownReason))
        {
            error = "unknown-missing-reason";
            return false;
        }
        error = string.Empty;
        return true;
    }

    private static bool ValidateAbilityEffectListContract(
        IReadOnlyList<NetherStrategyAbilityEffect>? list,
        string listName,
        bool mechanicsKnown,
        out string error
    )
    {
        if (list == null)
        {
            error = listName + ":null";
            return false;
        }
        if (mechanicsKnown && list.Any(effect => effect.Mechanic == null))
        {
            error = listName + ":known-mechanic-null";
            return false;
        }
        error = string.Empty;
        return true;
    }

    private static bool TryCopyEffects(
        string listName,
        IReadOnlyList<NetherStrategyAbilityEffect>? source,
        out IReadOnlyList<NetherStrategyAbilityEffect>? copied,
        out string error
    )
    {
        copied = null;
        if (source == null)
        {
            error = listName + ":null";
            return false;
        }
        NetherStrategyAbilityEffect[] values = source.ToArray();
        var clones = new List<NetherStrategyAbilityEffect>(values.Length);
        for (int index = 0; index < values.Length; index++)
        {
            NetherStrategyAbilityEffect value = values[index];
            if (value.EffectId <= 0)
            {
                error = listName + "[" + index + "]:effect-id-non-positive:" + value.EffectId;
                return false;
            }
            if (value.Level < 0)
            {
                error = listName + "[" + index + "]:level-negative:" + value.EffectId + ":" + value.Level;
                return false;
            }
            NetherStrategyPartyAbilityMechanic? mechanic = null;
            if (value.Mechanic != null
                && !TryCopyPartyAbilityMechanic(value.Mechanic, out mechanic, out string mechanicError))
            {
                error = listName + "[" + index + "]:effect=" + value.EffectId + ":" + mechanicError;
                return false;
            }
            clones.Add(value with { Mechanic = mechanic });
        }
        copied = ReadOnly(clones.ToArray());
        error = string.Empty;
        return true;
    }

    private static bool TryCopyPartyAbilityMechanic(
        NetherStrategyPartyAbilityMechanic source,
        out NetherStrategyPartyAbilityMechanic? copied,
        out string error
    )
    {
        copied = null;
        if (source.Triggers == null)
        {
            error = "mechanic:triggers-null";
            return false;
        }
        if (source.BuffStrategies == null)
        {
            error = "mechanic:buff-strategies-null";
            return false;
        }
        if (!TryCopyTarget(source.Target, out NetherStrategyTargetEvidence target, out string targetError))
        {
            error = "mechanic:" + targetError;
            return false;
        }
        if (!TryCopyAbilityEffect(
                source.AbilityEffect,
                out NetherStrategyAbilityEffectEvidence abilityEffect,
                out string effectError
            ))
        {
            error = "mechanic:" + effectError;
            return false;
        }
        if (!TryCopyBuffStrategies(
                source.BuffStrategies,
                out IReadOnlyList<NetherStrategyBuffEvidence>? buffStrategies,
                out string buffError
            ))
        {
            error = "mechanic:" + buffError;
            return false;
        }
        if (source.IsKnown)
        {
            if (source.Triggers.Count == 0)
            {
                error = "mechanic:known-without-triggers";
                return false;
            }
            if (source.Triggers.Any(trigger => !trigger.IsKnown))
            {
                error = "mechanic:known-unknown-trigger";
                return false;
            }
            if (!source.Target.IsKnown)
            {
                error = "mechanic:known-unknown-target";
                return false;
            }
            if (!source.AbilityEffect.IsKnown)
            {
                error = "mechanic:known-unknown-ability-effect";
                return false;
            }
        }
        else if (string.IsNullOrWhiteSpace(source.UnknownReason))
        {
            error = "mechanic:unknown-missing-reason";
            return false;
        }
        copied = source with
        {
            Triggers = ReadOnly(source.Triggers.Select(CopyTrigger).ToArray()),
            Target = target,
            AbilityEffect = abilityEffect,
            BuffStrategies = buffStrategies!,
        };
        error = string.Empty;
        return true;
    }

    private static bool TryCopyTarget(
        NetherStrategyTargetEvidence source,
        out NetherStrategyTargetEvidence copied,
        out string error
    )
    {
        copied = source;
        if (source.RequiredBuffTypes == null)
        {
            error = "target:required-buff-types-null";
            return false;
        }
        if (source.RequiredBuffTypes.Any(type => !type.IsKnown))
        {
            error = "target:required-buff-type-unknown";
            return false;
        }
        if (source.RequiredBuffTypes.GroupBy(type => type.Value).Any(group => group.Count() != 1))
        {
            error = "target:required-buff-type-duplicate";
            return false;
        }
        copied = source with
        {
            RequiredBuffTypes = ReadOnly(source.RequiredBuffTypes.ToArray()),
        };
        error = string.Empty;
        return true;
    }

    private static bool TryCopyBuffStrategies(
        IReadOnlyList<NetherStrategyBuffEvidence>? source,
        out IReadOnlyList<NetherStrategyBuffEvidence>? copied,
        out string error
    )
    {
        copied = null;
        if (source == null)
        {
            error = "buff-strategies:null";
            return false;
        }
        var seen = new HashSet<int>();
        var values = new List<NetherStrategyBuffEvidence>(source.Count);
        for (int index = 0; index < source.Count; index++)
        {
            NetherStrategyBuffEvidence? strategy = source[index];
            if (strategy == null)
            {
                error = "buff-strategies[" + index + "]:null";
                return false;
            }
            if (!strategy.BuffType.IsKnown)
            {
                error = "buff-strategies[" + index + "]:buff-type-unknown";
                return false;
            }
            if (!seen.Add(strategy.BuffType.Value))
            {
                error = "buff-strategies[" + index + "]:buff-type-duplicate:" + strategy.BuffType.Value;
                return false;
            }
            if (strategy.AdditionalMatchedTypes == null)
            {
                error = "buff-strategies[" + index + "]:additional-matched-types-null";
                return false;
            }
            if (strategy.AdditionalMatchedTypes.Any(type => !type.IsKnown))
            {
                error = "buff-strategies[" + index + "]:additional-matched-type-unknown";
                return false;
            }
            if (strategy.AdditionalMatchedTypes
                .GroupBy(type => type.Value)
                .Any(group => group.Count() != 1))
            {
                error = "buff-strategies[" + index + "]:additional-matched-type-duplicate";
                return false;
            }
            if (strategy.IsKnown
                && (strategy.EffectKind == NetherStrategyBuffEffectKind.Unknown
                    || strategy.StatusPriority == NetherStrategyStatusPriorityKind.Unknown
                    || strategy.Coexistence == NetherStrategyBuffCoexistenceKind.Unknown))
            {
                error = "buff-strategies[" + index + "]:known-unknown-enum:" + strategy.BuffType.Value;
                return false;
            }
            if (!strategy.IsKnown && string.IsNullOrWhiteSpace(strategy.UnknownReason))
            {
                error = "buff-strategies[" + index + "]:unknown-missing-reason:" + strategy.BuffType.Value;
                return false;
            }
            values.Add(strategy with
            {
                AdditionalMatchedTypes = ReadOnly(strategy.AdditionalMatchedTypes.ToArray()),
            });
        }
        copied = ReadOnly(values.ToArray());
        error = string.Empty;
        return true;
    }

    private static bool TryCopyAbilityEffect(
        NetherStrategyAbilityEffectEvidence source,
        out NetherStrategyAbilityEffectEvidence copied,
        out string error
    )
    {
        copied = source;
        if (source.BuffParameters == null)
        {
            error = "ability-effect:buff-parameters-null";
            return false;
        }
        if (source.Conditions == null)
        {
            error = "ability-effect:conditions-null";
            return false;
        }
        if (!source.IsKnown && string.IsNullOrWhiteSpace(source.UnknownReason))
        {
            error = "ability-effect:unknown-missing-reason";
            return false;
        }
        var parameters = new List<NetherStrategyBuffParameterEvidence>(source.BuffParameters.Count);
        for (int index = 0; index < source.BuffParameters.Count; index++)
        {
            NetherStrategyBuffParameterEvidence? parameter = source.BuffParameters[index];
            if (parameter == null)
            {
                error = "ability-effect:buff-parameters[" + index + "]:null";
                return false;
            }
            if (!TryCopyBuffParameter(parameter, out NetherStrategyBuffParameterEvidence? clone, out string paramError))
            {
                error = "ability-effect:buff-parameters[" + index + "]:" + paramError;
                return false;
            }
            parameters.Add(clone!);
        }
        NetherStrategyBuffConditionEvidence[] conditions = source.Conditions.ToArray();
        if (conditions.Any(condition => !condition.IsKnown && string.IsNullOrWhiteSpace(condition.UnknownReason)))
        {
            error = "ability-effect:condition-unknown-missing-reason";
            return false;
        }

        NetherStrategyLinkedBuffThresholdEvidence? min = null;
        if (source.MinLinkedBuff != null)
        {
            if (!TryCopyBuffParameter(source.MinLinkedBuff.BuffParameter, out NetherStrategyBuffParameterEvidence? parameter, out string minError))
            {
                error = "ability-effect:min-linked-buff:" + minError;
                return false;
            }
            min = new NetherStrategyLinkedBuffThresholdEvidence(source.MinLinkedBuff.PerMille, parameter!);
        }
        NetherStrategyLinkedBuffThresholdEvidence? max = null;
        if (source.MaxLinkedBuff != null)
        {
            if (!TryCopyBuffParameter(source.MaxLinkedBuff.BuffParameter, out NetherStrategyBuffParameterEvidence? parameter, out string maxError))
            {
                error = "ability-effect:max-linked-buff:" + maxError;
                return false;
            }
            max = new NetherStrategyLinkedBuffThresholdEvidence(source.MaxLinkedBuff.PerMille, parameter!);
        }
        copied = source with
        {
            BuffParameters = ReadOnly(parameters.ToArray()),
            Conditions = ReadOnly(conditions),
            MinLinkedBuff = min,
            MaxLinkedBuff = max,
        };
        error = string.Empty;
        return true;
    }

    private static bool TryCopyBuffParameter(
        NetherStrategyBuffParameterEvidence source,
        out NetherStrategyBuffParameterEvidence? copied,
        out string error
    )
    {
        copied = null;
        if (!source.BuffType.IsKnown)
        {
            error = "buff-parameter:buff-type-unknown";
            return false;
        }
        if (source.IsKnown && !source.ParameterReference.IsKnown)
        {
            error = "buff-parameter:known-unknown-parameter-reference:" + source.BuffType.Value;
            return false;
        }
        if (!source.IsKnown && string.IsNullOrWhiteSpace(source.UnknownReason))
        {
            error = "buff-parameter:unknown-missing-reason:" + source.BuffType.Value;
            return false;
        }
        NetherStrategyBuffTargetFilterEvidence? filter = source.TargetFilter;
        if (filter != null)
        {
            if (filter.RequiredBuffTypes == null)
            {
                error = "buff-parameter:target-filter-required-buff-types-null";
                return false;
            }
            if (filter.RequiredBuffTypes.Any(type => !type.IsKnown))
            {
                error = "buff-parameter:target-filter-required-buff-type-unknown";
                return false;
            }
            filter = filter with
            {
                RequiredBuffTypes = ReadOnly(filter.RequiredBuffTypes.ToArray()),
            };
        }
        NetherStrategyBuffParameterReferenceEvidence reference =
            NetherStrategyNativeMechanicCaptureMapper.CopyParameterReference(
                source.ParameterReference
            );
        if (source.IsKnown && !reference.IsKnown)
        {
            error = "buff-parameter:copied-parameter-reference-unknown:" + source.BuffType.Value;
            return false;
        }
        copied = source with
        {
            TargetFilter = filter,
            ParameterReference = reference,
        };
        error = string.Empty;
        return true;
    }

    private static NetherCodeFamily Opposing(NetherCodeFamily family) => family switch
    {
        NetherCodeFamily.Rush => NetherCodeFamily.Impact,
        NetherCodeFamily.Impact => NetherCodeFamily.Rush,
        NetherCodeFamily.Safe => NetherCodeFamily.Risk,
        NetherCodeFamily.Risk => NetherCodeFamily.Safe,
        _ => NetherCodeFamily.Unknown,
    };

    private static IReadOnlyList<T> ReadOnly<T>(T[] values) => Array.AsReadOnly(values);
}

internal readonly record struct NetherStrategyEvidenceAcceptanceDecision(
    bool IsAccepted,
    string Detail
)
{
    public NetherStrategyUnknownReasonCode UnknownReasonCode { get; init; }
}

/// <summary>Pure controller-acceptance seam; it performs no reflection or native action.</summary>
internal static class NetherStrategyEvidenceAcceptance
{
    public static NetherStrategyEvidenceAcceptanceDecision Evaluate(
        NetherStrategyEvidencePackage? package,
        long currentRuntimeGeneration,
        long currentControllerOwnerGeneration,
        long currentEnteredSubsceneGeneration,
        NetherSnapshotFingerprint currentAuthoritativeSnapshot
    )
    {
        if (package == null)
            return Reject("strategy-evidence-package-unavailable");
        if (package.EvidenceVersion != NetherStrategyEvidenceContract.CurrentVersion
            || package.EvidenceAudit.EvidenceVersion != NetherStrategyEvidenceContract.CurrentVersion)
        {
            return Reject("strategy-evidence-version-mismatch");
        }

        NetherStrategyEvidenceIdentity identity = package.Identity;
        if (identity.RuntimeGeneration <= 0
            || identity.RuntimeGeneration != currentRuntimeGeneration)
        {
            return Reject("strategy-evidence-runtime-generation-mismatch");
        }
        if (identity.ControllerOwnerGeneration <= 0
            || identity.ControllerOwnerGeneration != currentControllerOwnerGeneration)
        {
            return Reject("strategy-evidence-controller-owner-mismatch");
        }
        if (identity.EnteredSubsceneGeneration <= 0
            || identity.EnteredSubsceneGeneration != currentEnteredSubsceneGeneration)
        {
            return Reject("strategy-evidence-entered-subscene-mismatch");
        }
        if (identity.SnapshotFingerprint != currentAuthoritativeSnapshot)
            return Reject("strategy-evidence-authoritative-snapshot-mismatch");

        return new NetherStrategyEvidenceAcceptanceDecision(true, string.Empty);
    }

    private static NetherStrategyEvidenceAcceptanceDecision Reject(string detail) =>
        new(false, detail)
        {
            UnknownReasonCode = NetherStrategyUnknownReasonCodes.FromDetail(detail),
        };
}
