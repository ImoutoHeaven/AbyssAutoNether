#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Absf;
using Cysharp.Threading.Tasks;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppSystem.Threading;
using Project.Api;
using Project.Ingame.Exploration;
using Project.Master;
using Project.Master.NoaMessagePack;
using Project.Outgame.UI;
using Project.User;

namespace AutoNether.Services;

internal sealed partial class NetherRuntimeBridge
{
    public static void RegisterCodePopup(object controller, object popup) => Instance.RegisterPopupCore(controller, popup, null);

    /// <summary>
    /// Captures the returned native initializer task for the exact code-list controller/popup.
    /// Registration and task observation may arrive in either order.
    /// </summary>
    public static void ObserveCodeListInitializationTask(
        object controller,
        object popup,
        object resultTask
    ) => Instance.ObserveCodeListInitializationTaskCore(controller, popup, resultTask);



    internal static MethodBase? GetCodeListInitializationTaskPatchTarget()
    {
        NetherInteropPatchBinding binding = NetherLifecycleInteropBindings.CodeListInitializationTask;
        Type? type = ResolveLoadedType(binding.TypeName);
        if (type == null)
        {
            NetherRuntimeSeams.LogDiagnostic(
                "binding",
                new("family", "code-list-initialization-task"),
                new("outcome", "missing-type"),
                new("type", binding.TypeName),
                new("method", binding.Method.Name)
            );
            return null;
        }

        MethodInfo? method = TryResolveExactMethod(
            type,
            binding.Method,
            binding.Flags,
            out string error
        );
        NetherRuntimeSeams.LogDiagnostic(
            "binding",
            new("family", "code-list-initialization-task"),
            new("outcome", method != null ? "resolved" : "missing-method"),
            new("type", binding.TypeName),
            new("method", binding.Method.Name),
            new("detail", method != null ? "exact-signature" : error)
        );
        return method;
    }



    public NetherRuntimeCodeCandidatesResult TryGetCodeCandidates()
    {
        try
        {
            UserData? userData = Engine.Get<UserData>();
            MasterDataStore? masterDataStore = Engine.Get<MasterDataStore>();
            NetherDataStore? dataStore = userData?.NetherDataStore;
            if (dataStore == null || masterDataStore == null)
                return NetherRuntimeCodeCandidatesResult.Failure("missing-code-candidate-data");

            PopupRegistration? coverageRegistration;
            lock (_gate)
            {
                coverageRegistration = _codeSelectPopup is PopupRegistration current
                    && IsCurrentFloorOwnedPopup(current)
                        ? current
                        : null;
            }
            if (!TryResolveNetherType(
                    dataStore,
                    out NetherType netherType,
                    popupController: coverageRegistration?.Controller
                ))
            {
                return NetherRuntimeCodeCandidatesResult.Failure("missing-code-candidate-data");
            }
            NetherData? data = dataStore.GetNetherData(netherType);
            if (data == null)
                return NetherRuntimeCodeCandidatesResult.Failure("missing-code-candidate-data");

            MNetherCodes[]? rows = masterDataStore.GetCache<MNetherCodes>();
            if (rows == null || rows.Length == 0)
                return NetherRuntimeCodeCandidatesResult.Failure("missing-m-nether-codes-cache");
            var masterById = rows.Where(row => row != null).ToDictionary(row => row.id);
            Il2CppArrayBase<MNetherCodeLevelEffects>? levelEffectRows =
                masterDataStore.GetCache<MNetherCodeLevelEffects>();
            IntPtr levelEffectRowsPointer = levelEffectRows?.Pointer ?? IntPtr.Zero;
            int levelEffectRowsCount = levelEffectRows?.Count ?? 0;
            BuildLevelEffectsIndex(
                levelEffectRows,
                out Dictionary<(long CodeId, int Level), MNetherCodeLevelEffects> levelEffectsByKey,
                out HashSet<long> codeIdsWithLevelEffects
            );
            MNetherCodeEffectGroups[]? effectGroupRows =
                TryGetOptionalMasterCache<MNetherCodeEffectGroups>(masterDataStore);
            NetherCodeEffectGroupMasterInput[]? effectGroupInputs = effectGroupRows == null
                ? null
                : effectGroupRows
                    .Where(row => row != null)
                    .Select(row => new NetherCodeEffectGroupMasterInput(
                        row.group_id,
                        row.effect_type,
                        row.effect_parameter_1,
                        row.effect_parameter_2,
                        row.effect_parameter_3,
                        row.power
                    ))
                    .ToArray();

            var possessedLevelById = new Dictionary<long, int>();
            foreach (NetherCodeData code in Enumerate(dataStore.GetPossessionNetherCodeDataEnumerable(netherType))
                .OfType<NetherCodeData>()
                .Where(code => code != null && code.MNetherCodeId > 0 && code.Amount > 0))
            {
                possessedLevelById[code.MNetherCodeId] = code.NetherCodeLevel > 0
                    ? code.NetherCodeLevel
                    : Math.Max(1, code.Amount);
            }

            object? selectableCodeIds = data.SelectableNetherCodeIds;
            if (selectableCodeIds == null)
                return NetherRuntimeCodeCandidatesResult.Failure("missing-selectable-nether-code-ids");
            if (!NetherRuntimeEnumerableReader.TryRead(
                    selectableCodeIds,
                    out List<object> rawSelectableCodeIds,
                    out string selectableCodeIdsError
                ))
            {
                return NetherRuntimeCodeCandidatesResult.Failure(
                    "invalid-selectable-nether-code-id-collection:" + selectableCodeIdsError
                );
            }

            bool detailedLogging = NetherRuntimeSeams.DetailedLogging();
            Dictionary<long, MNetherCodes>? semanticAuditMasters = detailedLogging
                ? new Dictionary<long, MNetherCodes>()
                : null;
            var candidates = new List<NetherCodeCandidate>();
            foreach (object rawCodeId in rawSelectableCodeIds)
            {
                if (!TryConvertInt64(rawCodeId, out long codeId) || codeId <= 0)
                    return NetherRuntimeCodeCandidatesResult.Failure("invalid-selectable-nether-code-id");
                if (!masterById.TryGetValue(codeId, out MNetherCodes? row))
                    return NetherRuntimeCodeCandidatesResult.Failure("missing-m-nether-code:" + codeId);
                if (!TryResolveNativeCodeMaxLevel(
                        levelEffectRowsPointer,
                        levelEffectRowsCount,
                        codeIdsWithLevelEffects,
                        codeId,
                        out int maxLevel,
                        out string maxLevelError,
                        levelEffectsByKey
                    ))
                {
                    return NetherRuntimeCodeCandidatesResult.Failure(maxLevelError);
                }
                int targetLevel = possessedLevelById.TryGetValue(codeId, out int ownedLevel) && ownedLevel > 0
                    ? NetherCodeRuntimeSemanticMapper.ResolvePreviewGrantLevel(ownedLevel, maxLevel)
                    : 1;
                ResolveCodeLevelEffect(
                    row,
                    levelEffectsByKey,
                    targetLevel,
                    out int candidateEffectType,
                    out long candidateParam1,
                    out long candidateParam2,
                    out long candidateParam3,
                    out int candidatePower
                );
                if (candidateEffectType == (int)NetherCodeMasterEffectType.Group
                    && NetherCodeCategorySemantics.TryExpandSingleAbilityGroup(
                        candidateParam1,
                        effectGroupInputs,
                        out NetherCodeEffectGroupMasterInput candidateGroupChild,
                        out _
                    ))
                {
                    candidateEffectType = candidateGroupChild.EffectType;
                    candidateParam1 = candidateGroupChild.Parameter1;
                    candidateParam2 = candidateGroupChild.Parameter2;
                    candidateParam3 = candidateGroupChild.Parameter3;
                    candidatePower = candidateGroupChild.Power;
                }
                NetherCodeCandidate candidate = NetherCodeRuntimeSemanticMapper.MapCandidate(
                    row.id,
                    row.category,
                    candidateEffectType,
                    candidateParam1,
                    candidateParam2,
                    candidateParam3,
                    row.rarity,
                    candidatePower,
                    isHappening: row.type == 2,
                    maxLevel: maxLevel
                );
                if (NetherCodeRuntimeSemanticMapper.RequiresBoundedSemanticAudit(candidate)
                    && semanticAuditMasters != null)
                    semanticAuditMasters[row.id] = row;
                candidates.Add(candidate);
            }

            // Ability scope/target/situations are asset semantics, not category or power fields.
            // Retain a bounded audit for those exact runtime assets without guessing coverage.
            if (semanticAuditMasters != null)
            {
                foreach (object rawCode in Enumerate(dataStore.GetPossessionNetherCodeDataEnumerable(netherType)))
                {
                    if (rawCode is NetherCodeData code
                        && code != null
                        && masterById.TryGetValue(code.MNetherCodeId, out MNetherCodes? master))
                    {
                        int ownedLevel = code.NetherCodeLevel > 0 ? code.NetherCodeLevel : Math.Max(1, code.Amount);
                        if (!TryResolveNativeCodeMaxLevel(
                                levelEffectRowsPointer,
                                levelEffectRowsCount,
                                codeIdsWithLevelEffects,
                                master.id,
                                out int maxLevel,
                                out string ownedMaxLevelError
                            ))
                        {
                            return NetherRuntimeCodeCandidatesResult.Failure(ownedMaxLevelError);
                        }
                        ResolveCodeLevelEffect(
                            master,
                            levelEffectsByKey,
                            ownedLevel,
                            out int ownedEffectType,
                            out long ownedParam1,
                            out long ownedParam2,
                            out long ownedParam3,
                            out int ownedPower
                        );
                        if (ownedEffectType == (int)NetherCodeMasterEffectType.Group
                            && NetherCodeCategorySemantics.TryExpandSingleAbilityGroup(
                                ownedParam1,
                                effectGroupInputs,
                                out NetherCodeEffectGroupMasterInput ownedGroupChild,
                                out _
                            ))
                        {
                            ownedEffectType = ownedGroupChild.EffectType;
                            ownedParam1 = ownedGroupChild.Parameter1;
                            ownedParam2 = ownedGroupChild.Parameter2;
                            ownedParam3 = ownedGroupChild.Parameter3;
                            ownedPower = ownedGroupChild.Power;
                        }
                        NetherCodeState current = NetherCodeRuntimeSemanticMapper.MapState(
                            master.id,
                            master.category,
                            ownedEffectType,
                            ownedParam1,
                            ownedParam2,
                            ownedParam3,
                            master.rarity,
                            ownedPower,
                            code.Amount,
                            isHappening: master.type == 2,
                            maxLevel: maxLevel
                        );
                        if (!current.IsKnown
                            || !current.EffectSemanticsKnown
                            || current.MasterEffectType is NetherCodeMasterEffectType.NetherAbility
                                or NetherCodeMasterEffectType.CommonAbility)
                            semanticAuditMasters[master.id] = master;
                    }
                }
                LogCodeMasterSemanticAudit(semanticAuditMasters.Values, detailedLogging);
            }

            var candidatePartyCoverage = new Dictionary<long, int>();
            var currentPartyCoverage = new Dictionary<long, int>();
            if (coverageRegistration is PopupRegistration coverageOwner)
            {
                bool coverageComplete = true;
                foreach (long codeId in candidates.Select(candidate => candidate.CodeId).Distinct())
                {
                    if (!TryResolveNativeCodeMaxLevel(
                            levelEffectRowsPointer,
                            levelEffectRowsCount,
                            codeIdsWithLevelEffects,
                            codeId,
                            out int maxLevel,
                            out string coverageMaxLevelError
                        ))
                    {
                        return NetherRuntimeCodeCandidatesResult.Failure(coverageMaxLevelError);
                    }
                    int offerCodeLevel = possessedLevelById.TryGetValue(codeId, out int currentLevel) && currentLevel > 0
                        ? Math.Min(currentLevel + 1, maxLevel)
                        : 1;
                    if (!TryGetNativeCodeDisplayCoverage(coverageOwner, codeId, offerCodeLevel, out int coverage))
                    {
                        coverageComplete = false;
                        break;
                    }
                    candidatePartyCoverage[codeId] = coverage;
                }

                if (coverageComplete)
                {
                    foreach (KeyValuePair<long, int> possessed in possessedLevelById)
                    {
                        int currentLevel = possessed.Value > 0 ? possessed.Value : 1;
                        if (!TryGetNativeCodeDisplayCoverage(coverageOwner, possessed.Key, currentLevel, out int coverage))
                        {
                            coverageComplete = false;
                            break;
                        }
                        currentPartyCoverage[possessed.Key] = coverage;
                    }
                }

                lock (_gate)
                    coverageComplete = coverageComplete && IsSameCurrentCodeOfferRegistration(coverageOwner);
                if (!coverageComplete)
                {
                    candidatePartyCoverage.Clear();
                    currentPartyCoverage.Clear();
                }
            }

            if (candidatePartyCoverage.Count > 0)
            {
                candidates = candidates.Select(candidate =>
                    candidatePartyCoverage.TryGetValue(candidate.CodeId, out int coverage)
                        ? candidate with
                        {
                            PartyCoverageKnown = true,
                            PartyCoverage = coverage,
                        }
                        : candidate
                ).ToList();
            }

            return new NetherRuntimeCodeCandidatesResult(
                candidates,
                candidates.All(candidate => candidate.IsKnown),
                string.Empty
            )
            {
                CurrentPartyCoverage = currentPartyCoverage,
            };
        }
        catch (Exception ex)
        {
            return NetherRuntimeCodeCandidatesResult.Failure(
                "code-candidate-map-exception:" + ex.GetType().Name + ":" + ex.Message
            );
        }
    }

    private bool HasActiveBattleResultCodeOwner()
    {
        lock (_gate)
        {
            return _battleResultCodeGeneration > 0
                && _battleResultContinuation.HasObservation
                && !_battleResultContinuation.NextInvoked;
        }
    }

    private NetherRuntimeStrategyEvidenceResult TryCaptureBattleResultCodeStrategyEvidence(
        NetherSnapshot snapshot,
        NetherAutoClimbSettings settings
    )
    {
        NetherBattleResultCodeEvidenceCaptureBoundary before =
            CaptureBattleResultCodeEvidenceBoundary();
        if (!before.IsUsable
            || before.PartyModel is not Project.Nether.NetherPartyModel partyModel)
        {
            return NetherRuntimeStrategyEvidenceResult.Failure(
                "battle-result-code-evidence-owner-unavailable"
            );
        }

        NetherStrategyEvidenceMapRequest request;
        try
        {
            UserData? userData = Engine.Get<UserData>();
            NetherDataStore? dataStore = userData?.NetherDataStore;
            MasterDataStore? masterDataStore = Engine.Get<MasterDataStore>();
            if (dataStore == null
                || masterDataStore == null
                || !TryResolveNetherType(dataStore, out NetherType netherType, popupController: before.PopupController))
            {
                return NetherRuntimeStrategyEvidenceResult.Failure(
                    "battle-result-code-evidence-missing-live-store-or-master"
                );
            }
            NetherPointData? pointData = dataStore.GetNetherPointData(netherType);
            if (pointData == null)
            {
                return NetherRuntimeStrategyEvidenceResult.Failure(
                    "battle-result-code-evidence-missing-live-store-or-master"
                );
            }

            bool partyMapped = TryMapStrategyPartyModel(
                partyModel,
                out IReadOnlyList<NetherStrategyPartyMember>? mappedParty,
                out string partyError
            );
            bool codesMapped = TryMapStrategyCodes(
                snapshot,
                masterDataStore,
                out NetherStrategyOwnedCodeEvidence? mappedCodes,
                out string codesError
            );
            bool researchMapped = TryMapStrategyResearch(
                pointData,
                snapshot.Codes,
                out IReadOnlyList<NetherStrategyResearchFamilyState>? mappedResearch,
                out string researchError
            );
            bool mechanicsMapped = NetherNativeMechanicProductionCapture.TryCapture(
                snapshot.Codes,
                masterDataStore,
                out IReadOnlyList<NetherStrategyNativeMechanic>? mappedMechanics,
                out string mechanicsError
            );
            request = new NetherStrategyEvidenceMapRequest(
                new NetherStrategyEvidenceIdentity(
                    before.RuntimeGeneration,
                    before.OwnerGeneration,
                    0,
                    snapshot.Fingerprint
                ),
                snapshot
            )
            {
                EvidenceVersion = NetherStrategyEvidenceContract.CurrentVersion,
                StrategyMode = settings.StrategyMode,
                ResearchPrimaryFamily = settings.ResearchPrimaryFamily,
                ResearchSecondaryFamily = settings.ResearchSecondaryFamily,
                Party = partyMapped ? mappedParty : null,
                PartyUnknownReason = partyError,
                OwnedCodes = codesMapped ? mappedCodes : null,
                OwnedCodesUnknownReason = codesError,
                Research = researchMapped ? mappedResearch : null,
                ResearchUnknownReason = researchError,
                NativeMechanics = mechanicsMapped ? mappedMechanics : null,
                NativeMechanicsUnknownReason = mechanicsError,
                VisibleMap = null,
                VisibleMapUnknownReason =
                    "battle-result-code-visible-map-unavailable-before-floor-scene-rebind",
            };
        }
        catch (Exception ex)
        {
            return NetherRuntimeStrategyEvidenceResult.Failure(
                "battle-result-code-evidence-capture-exception:"
                    + ex.GetType().Name + ":" + ex.Message
            );
        }

        NetherStrategyEvidenceMapResult mapped = NetherStrategyEvidenceMapper.Map(request);
        NetherBattleResultCodeEvidenceCaptureDecision accepted =
            NetherBattleResultCodeEvidenceProductionGate.Evaluate(
                before,
                CaptureBattleResultCodeEvidenceBoundary()
            );
        if (!accepted.IsAccepted)
            return NetherRuntimeStrategyEvidenceResult.Failure(accepted.Detail);
        return mapped.IsMapped && mapped.Package != null
            ? NetherRuntimeStrategyEvidenceResult.Success(mapped.Package)
            : NetherRuntimeStrategyEvidenceResult.Failure(
                "battle-result-code-evidence-map:" + mapped.Detail
            );
    }

    private NetherBattleResultCodeEvidenceCaptureBoundary
        CaptureBattleResultCodeEvidenceBoundary()
    {
        lock (_gate)
        {
            PopupRegistration? registration = _codeSelectPopup;
            bool currentOwner = registration is PopupRegistration popup
                && popup.IsLive
                && popup.OwnerAction == NetherActionKind.BattleSettlement
                && popup.OwnerGeneration == _battleResultCodeGeneration
                && popup.RuntimeGeneration == _runtimeGeneration
                && _battleResultCodeGeneration > 0
                && _battleResultContinuation.HasObservation
                && !_battleResultContinuation.NextInvoked;
            object? partyModel = null;
            if (currentOwner && registration is PopupRegistration current)
            {
                TryReadMember(current.Controller, "_partyModel", out partyModel);
            }
            long partyModelIdentity = partyModel is Il2CppObjectBase nativeParty
                && nativeParty.Pointer != IntPtr.Zero
                    ? nativeParty.Pointer.ToInt64()
                    : 0;
            return new NetherBattleResultCodeEvidenceCaptureBoundary(
                registration?.Controller,
                registration?.Popup,
                partyModel,
                _runtimeGeneration,
                _battleResultCodeGeneration,
                registration?.Sequence ?? 0,
                currentOwner,
                partyModelIdentity
            );
        }
    }

    /// <summary>Requires the bridge lock; compares the complete immutable popup owner identity.</summary>
    private bool IsSameCurrentCodeOfferRegistration(PopupRegistration expected) =>
        _codeSelectPopup is PopupRegistration current
        && current.IsLive
        && ReferenceEquals(current.Controller, expected.Controller)
        && ReferenceEquals(current.Popup, expected.Popup)
        && current.RuntimeGeneration == expected.RuntimeGeneration
        && current.OwnerAction == expected.OwnerAction
        && current.OwnerGeneration == expected.OwnerGeneration
        && current.Sequence == expected.Sequence
        && IsCurrentFloorOwnedPopup(current);

    public NetherRuntimePopupResult TryGetBattleResultCodePopup()
    {
        PopupRegistration? registration;
        PopupRegistration? codeListRegistration;
        long generation;
        long runtimeGeneration;
        long observedSequence;
        bool hasStandaloneOverflow;
        lock (_gate)
        {
            registration = _codeSelectPopup;
            codeListRegistration = _codeListPopup;
            generation = _battleResultCodeGeneration;
            runtimeGeneration = _runtimeGeneration;
            observedSequence = _battleResultCodeObservedSequence;
            hasStandaloneOverflow = codeListRegistration.HasValue
                && IsStandaloneCodeOverflowReplacePopup(
                    codeListRegistration.Value,
                    NetherActionKind.BattleSettlement,
                    generation
                );
        }
        PopupRegistration candidate = registration.GetValueOrDefault();
        NetherOwnedCodePopupRegistrationDecision readiness =
            NetherOwnedCodePopupRegistrationReadiness.Evaluate(
                "battle-result-code",
                runtimeGeneration,
                NetherActionKind.BattleSettlement,
                generation,
                observedSequence,
                registration.HasValue,
                candidate.IsLive,
                candidate.RuntimeGeneration,
                candidate.OwnerAction,
                candidate.OwnerGeneration,
                candidate.Sequence
            );
        if (readiness.IsReady)
            return TryMapPopupRegistration(candidate);
        if (hasStandaloneOverflow && codeListRegistration.HasValue)
            return TryMapPopupRegistration(codeListRegistration.Value);
        if (readiness.IsAwaiting)
        {
            return NetherRuntimePopupResult.Pending(
                new NetherRuntimePopupContext
                {
                    Kind = NetherRuntimePopupKind.CodeOffer,
                    RuntimeGeneration = runtimeGeneration,
                    OwnerAction = NetherActionKind.BattleSettlement,
                    OwnerGeneration = generation,
                    Sequence = 0,
                },
                readiness.Detail
            );
        }
        return NetherRuntimePopupResult.Failure(readiness.Detail);
    }

    public NetherNativeActionResult InvokeBattleResultCode(
        NetherRuntimePopupContext popup,
        NetherPlannedAction action
    )
    {
        NetherNativeActionResult result = InvokeOwnedPopup(
            new NetherPlannedAction(NetherActionKind.BattleSettlement),
            popup,
            action
        );
        NetherRuntimeSeams.LogDiagnostic(
            "battle-result-code-native",
            new("stage", "invoke"),
            new("action", action.Kind.ToString()),
            new("codeId", action.CodeId.ToString()),
            new("replaceCodeId", action.ReplaceCodeId.ToString()),
            new("ownerGeneration", popup.OwnerGeneration.ToString()),
            new("sequence", popup.Sequence.ToString()),
            new("decisionEpoch", popup.DecisionEpoch.ToString()),
            new("outcome", result.Kind.ToString()),
            new("detail", result.Detail)
        );
        return result;
    }

    public NetherBattleResultCodeNativeStep PollBattleResultCodeNative()
    {
        lock (_gate)
        {
            NetherOwnedPopupStageParentGate staged = PumpOwnedPopupStagesBeforeParent();
            if (!staged.MayPollParent)
            {
                if (staged.Native.Kind == NetherNativeActionResultKind.Started
                    && string.Equals(
                        staged.Native.Detail,
                        "code-reload-fresh-offer-ready",
                        StringComparison.Ordinal
                    ))
                {
                    return LogBattleResultCodeNativeStep(
                        NetherBattleResultCodeNativeStep.ReloadReady(staged.Native.Detail)
                    );
                }
                return LogBattleResultCodeNativeStep(
                    staged.Native.Kind == NetherNativeActionResultKind.Started
                        ? NetherBattleResultCodeNativeStep.Pending(staged.Native.Detail)
                        : staged.Native.Kind == NetherNativeActionResultKind.BindingUnavailable
                            ? NetherBattleResultCodeNativeStep.BindingUnavailable(staged.Native.Detail)
                            : NetherBattleResultCodeNativeStep.Faulted(staged.Native.Detail)
                );
            }

            if (_standaloneOverflowStage != StandaloneOverflowReplaceStage.Idle)
            {
                NetherNativeActionResult overflow = PollStandaloneCodeOverflowReplace();
                return LogBattleResultCodeNativeStep(overflow.Kind switch
                {
                    NetherNativeActionResultKind.Started =>
                        NetherBattleResultCodeNativeStep.Pending(overflow.Detail),
                    NetherNativeActionResultKind.Completed =>
                        NetherBattleResultCodeNativeStep.ReloadReady("code-overflow-replace-completed"),
                    NetherNativeActionResultKind.BindingUnavailable =>
                        NetherBattleResultCodeNativeStep.BindingUnavailable(overflow.Detail),
                    _ => NetherBattleResultCodeNativeStep.Faulted(overflow.Detail),
                });
            }

            if (_codeSelectionFlow.Stage is not (
                    NetherCodeSelectionNativeStage.Idle
                    or NetherCodeSelectionNativeStage.Completed
                ) || _codeSelectionTask != null)
            {
                NetherNativeActionResult selected = PollCodeSelectionFlow();
                return LogBattleResultCodeNativeStep(selected.Kind switch
                {
                    NetherNativeActionResultKind.Started =>
                        NetherBattleResultCodeNativeStep.Pending(selected.Detail),
                    NetherNativeActionResultKind.Completed =>
                        NetherBattleResultCodeNativeStep.Completed(selected.Detail),
                    NetherNativeActionResultKind.BindingUnavailable =>
                        NetherBattleResultCodeNativeStep.BindingUnavailable(selected.Detail),
                    _ => NetherBattleResultCodeNativeStep.Faulted(selected.Detail),
                });
            }

            return LogBattleResultCodeNativeStep(
                NetherBattleResultCodeNativeStep.Completed("battle-result-code-native-terminal")
            );
        }
    }

    public NetherRuntimeCodePolicyEvidenceResult TryCaptureRecoveredCodePolicyEvidence(
        NetherSnapshot snapshot,
        NetherRuntimeCodeCandidatesResult candidates,
        NetherAutoClimbSettings settings
    ) => TryCaptureCodePolicyEvidence(snapshot, candidates, settings);

    public NetherRuntimeCodeCandidatesResult TryGetRecoveredCodeCandidates() =>
        TryGetCodeCandidates();

    public NetherRuntimePopupResult TryGetRecoveredCodePopup()
    {
        PopupRegistration? registration;
        PopupRegistration? codeListRegistration;
        long generation;
        long runtimeGeneration;
        long observedSequence;
        bool hasStandaloneOverflow;
        lock (_gate)
        {
            registration = _codeSelectPopup;
            codeListRegistration = _codeListPopup;
            generation = _startStatusCodeGeneration;
            runtimeGeneration = _runtimeGeneration;
            observedSequence = _recoveredCodeObservedSequence;
            hasStandaloneOverflow = codeListRegistration.HasValue
                && IsStandaloneCodeOverflowReplacePopup(
                    codeListRegistration.Value,
                    NetherActionKind.RecoveredCodeOffer,
                    generation
                );
        }
        PopupRegistration candidate = registration.GetValueOrDefault();
        NetherOwnedCodePopupRegistrationDecision readiness =
            NetherOwnedCodePopupRegistrationReadiness.Evaluate(
                "recovered-code",
                runtimeGeneration,
                NetherActionKind.RecoveredCodeOffer,
                generation,
                observedSequence,
                registration.HasValue,
                candidate.IsLive,
                candidate.RuntimeGeneration,
                candidate.OwnerAction,
                candidate.OwnerGeneration,
                candidate.Sequence
            );
        if (readiness.IsReady)
            return TryMapPopupRegistration(candidate);
        if (hasStandaloneOverflow && codeListRegistration.HasValue)
            return TryMapPopupRegistration(codeListRegistration.Value);
        if (readiness.IsAwaiting)
        {
            return NetherRuntimePopupResult.Pending(
                new NetherRuntimePopupContext
                {
                    Kind = NetherRuntimePopupKind.CodeOffer,
                    RuntimeGeneration = runtimeGeneration,
                    OwnerAction = NetherActionKind.RecoveredCodeOffer,
                    OwnerGeneration = generation,
                    Sequence = 0,
                },
                readiness.Detail
            );
        }
        return NetherRuntimePopupResult.Failure(readiness.Detail);
    }

    public NetherNativeActionResult InvokeRecoveredCode(
        NetherRuntimePopupContext popup,
        NetherPlannedAction action
    )
    {
        NetherNativeActionResult result = InvokeOwnedPopup(
            new NetherPlannedAction(NetherActionKind.RecoveredCodeOffer),
            popup,
            action
        );
        NetherRuntimeSeams.LogDiagnostic(
            "recovered-code-native",
            new("stage", "invoke"),
            new("action", action.Kind.ToString()),
            new("codeId", action.CodeId.ToString()),
            new("replaceCodeId", action.ReplaceCodeId.ToString()),
            new("ownerGeneration", popup.OwnerGeneration.ToString()),
            new("sequence", popup.Sequence.ToString()),
            new("decisionEpoch", popup.DecisionEpoch.ToString()),
            new("outcome", result.Kind.ToString()),
            new("detail", result.Detail)
        );
        return result;
    }

    public NetherBattleResultCodeNativeStep PollRecoveredCodeNative()
    {
        NetherBattleResultCodeNativeStep step = PollBattleResultCodeNative();
        if (_recoveredCodeDiagnosticGate.ShouldEmit(
                "native",
                step.Kind + "|" + step.Detail
            ))
        {
            NetherRuntimeSeams.LogDiagnostic(
                "recovered-code-native",
                new("stage", "poll"),
                new("outcome", step.Kind.ToString()),
                new("detail", step.Detail)
            );
        }
        return step;
    }

    public NetherNativeActionResult PollRecoveredCodeParent()
    {
        NetherStartStatusParentObservation observation;
        long generation;
        lock (_gate)
        {
            generation = _startStatusCodeGeneration;
            if (generation <= 0
                || !_startStatusParentCapture.TryGetParentObservation(
                    _floorSelectionController,
                    out observation
                ))
            {
                return NetherNativeActionResult.BindingUnavailable(
                    "recovered-code-parent-owner-lost"
                );
            }

            if (_recoveredFloorEventSequenceTaskFlow.IsActive)
            {
                NetherNativeActionResult trailing = ConfirmRecoveredFloorEventTrailingPopups();
                if (trailing.Kind != NetherNativeActionResultKind.Completed)
                    return trailing;
            }
        }

        NetherNativeActionResult result = observation.State switch
        {
            NetherStartStatusParentState.Completed =>
                NetherNativeActionResult.Completed(observation.Detail),
            NetherStartStatusParentState.Faulted =>
                NetherNativeActionResult.UnknownOutcome(observation.Detail),
            _ => NetherNativeActionResult.Started(observation.Detail),
        };
        if (_recoveredCodeDiagnosticGate.ShouldEmit(
                "parent",
                generation + "|" + result.Kind + "|" + result.Detail
            ))
        {
            NetherRuntimeSeams.LogDiagnostic(
                "recovered-code-parent",
                new("ownerGeneration", generation.ToString()),
                new("outcome", result.Kind.ToString()),
                new("detail", result.Detail)
            );
        }
        return result;
    }

    public NetherNativeActionResult BeginRecoveredCodeRefresh()
    {
        NetherNativeActionResult result = BeginGetOnlyRefresh();
        NetherRuntimeSeams.LogDiagnostic(
            "recovered-code-refresh",
            new("stage", "begin"),
            new("outcome", result.Kind.ToString()),
            new("detail", result.Detail)
        );
        return result;
    }

    public NetherNativeActionResult PollRecoveredCodeRefresh()
    {
        NetherNativeActionResult result = PollGetOnlyRefresh();
        if (_recoveredCodeDiagnosticGate.ShouldEmit(
                "refresh",
                result.Kind + "|" + result.Detail
            ))
        {
            NetherRuntimeSeams.LogDiagnostic(
                "recovered-code-refresh",
                new("stage", "poll"),
                new("outcome", result.Kind.ToString()),
                new("detail", result.Detail)
            );
        }
        return result;
    }

    public void CompleteRecoveredCodeOffer()
    {
        long generation;
        lock (_gate)
        {
            generation = _startStatusCodeGeneration;
            ClearRecoveredCodeOfferCore();
            ResetRecoveredFloorEventFlow();
        }
        NetherRuntimeSeams.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "recovered-code-owner-completed"),
            new("ownerGeneration", generation.ToString())
        );
    }

    private NetherBattleResultCodeNativeStep LogBattleResultCodeNativeStep(
        NetherBattleResultCodeNativeStep step
    )
    {
        if (_battleResultCodeDiagnosticGate.ShouldEmit(
                "native",
                step.Kind + "|" + step.Detail
            ))
        {
            NetherRuntimeSeams.LogDiagnostic(
                "battle-result-code-native",
                new("stage", "poll"),
                new("outcome", step.Kind.ToString()),
                new("detail", step.Detail)
            );
        }
        return step;
    }

    private void ClearBattleResultCodeOwnerCore()
    {
        long generation = _battleResultCodeGeneration;
        if (generation > 0)
            _popupOwnership.InvalidateOwner(NetherActionKind.BattleSettlement, generation);
        ClearBattleResultPopup(ref _codeSelectPopup, generation);
        ClearBattleResultPopup(ref _codeListPopup, generation);
        ClearBattleResultPopup(ref _codeReplacementConfirmPopup, generation);
        ClearBattleResultPopup(ref _codeReplacementCompletePopup, generation);
        ClearBattleResultPopup(ref _codeTransformConfirmPopup, generation);
        ClearBattleResultPopup(ref _codeTransformCompletePopup, generation);
        _standaloneCodeAckPopup = null;
        _standaloneCodeAckConfirmLease.Reset();
        ResetStandaloneOverflowReplaceState();
        _battleResultViewController = null;
        _battleResultCodeGeneration = 0;
        _battleResultCodeObservedSequence = 0;
        _battleResultPopupReadiness.Clear();
        ResetOwnedPopupStages();
        ClearCodeSelectionFlow();
        ClearCodeKeepCancelFlow();
        ClearCodeTransformFlow();
        _battleResultCodeDiagnosticGate.Reset();
    }

    private void ClearRecoveredCodeOfferCore()
    {
        long generation = _startStatusCodeGeneration;
        if (generation > 0)
            _popupOwnership.InvalidateOwner(NetherActionKind.RecoveredCodeOffer, generation);
        ClearRecoveredCodePopup(ref _codeSelectPopup, generation);
        ClearRecoveredCodePopup(ref _codeListPopup, generation);
        ClearRecoveredCodePopup(ref _codeReplacementConfirmPopup, generation);
        ClearRecoveredCodePopup(ref _codeReplacementCompletePopup, generation);
        ClearRecoveredCodePopup(ref _codeTransformConfirmPopup, generation);
        ClearRecoveredCodePopup(ref _codeTransformCompletePopup, generation);
        _standaloneCodeAckPopup = null;
        _standaloneCodeAckConfirmLease.Reset();
        ResetStandaloneOverflowReplaceState();
        if (_checkpointStartStatusParentSource != CheckpointStartStatusParentSource.Recovered)
            _startStatusParentCapture.Clear();
        _startStatusCodeGeneration = 0;
        _recoveredCodeObservedSequence = 0;
        _recoveredCheckpointHandoffPrepared = false;
        ResetOwnedPopupStages();
        ClearCodeSelectionFlow();
        ClearCodeKeepCancelFlow();
        ClearCodeTransformFlow();
        _recoveredCodeDiagnosticGate.Reset();
    }

    private static void ClearRecoveredCodePopup(
        ref PopupRegistration? registration,
        long generation
    )
    {
        if (registration is PopupRegistration candidate
            && candidate.OwnerAction == NetherActionKind.RecoveredCodeOffer
            && candidate.OwnerGeneration == generation)
        {
            registration = null;
        }
    }

    private bool TryAdoptRecoveredCodePopupCore()
    {
        if (_codeSelectPopup is not PopupRegistration existing
            || !existing.IsLive
            || existing.RuntimeGeneration <= 0
            || existing.RuntimeGeneration != _runtimeGeneration
            || existing.OwnerAction != NetherActionKind.None
            || !_startStatusParentCapture.HasCandidateFor(_floorSelectionController)
            || !_startStatusParentCapture.TryAttachPopup(_floorSelectionController!))
        {
            return false;
        }

        if (_startStatusCodeGeneration <= 0)
        {
            _recoveredCodeObservedSequence = 0;
            _startStatusCodeGeneration = _popupOwnership.BeginOwner(
                NetherActionKind.RecoveredCodeOffer
            );
            ResetOwnedPopupStages();
            ClearCodeSelectionFlow();
            ClearCodeKeepCancelFlow();
        }

        NetherPopupOwnership ownership = _popupOwnership.RegisterAfter(
            existing.Popup,
            NetherActionKind.RecoveredCodeOffer,
            _startStatusCodeGeneration,
            _popupSequence
        );
        if (ownership.Sequence <= 0)
            return false;

        _codeSelectPopup = existing with
        {
            Sequence = ownership.Sequence,
            OwnerAction = ownership.OwnerAction,
            OwnerGeneration = ownership.Generation,
        };
        _popupSequence = Math.Max(_popupSequence, ownership.Sequence);
        _recoveredCodeObservedSequence = ownership.Sequence;
        return true;
    }

    private void ObserveCodeListInitializationTaskCore(
        object controller,
        object popup,
        object resultTask
    )
    {
        if (controller == null || popup == null || resultTask == null)
            return;

        bool ownerBound;
        lock (_gate)
        {
            ownerBound = _codeListInitializationEvidence.ObserveTask(
                controller,
                popup,
                resultTask
            );
            if (ownerBound)
                _codeListInitializationTaskWait.ObserveRegistration();
        }
        NetherRuntimeSeams.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "code-list-initialization-task-observed"),
            new("ownerBound", ownerBound.ToString()),
            new("controllerType", controller.GetType().FullName ?? controller.GetType().Name),
            new("popupType", popup.GetType().FullName ?? popup.GetType().Name),
            new("taskType", resultTask.GetType().FullName ?? resultTask.GetType().Name)
        );
    }

    private void ClearCodeKeepCancelFlow()
    {
        _codeKeepCancelTask = null;
        _codeKeepCancelTaskWait.Clear();
    }

    private void ClearCodeTransformFlow()
    {
        _codeTransformTask = null;
        _codeTransformTaskWait.Clear();
        _codeTransformConfirmPopup = null;
        _codeTransformCompletePopup = null;
    }

    private NetherNativeActionResult ConfirmCodeReceivedPopupIfNeeded()
    {
        if (!_codeReceivedConfirmLease.TryGetOwner(
                out NetherActionKind ownerAction,
                out long ownerGeneration
            ))
        {
            return NetherNativeActionResult.Completed("no-code-received-owner");
        }
        if (!IsCodeOwnerCurrent(ownerAction, ownerGeneration))
            return NetherNativeActionResult.BindingUnavailable("stale-code-received-owner");

        NetherCodeReceivedConfirmClaim claim = _codeReceivedConfirmLease.Claim(
            ownerAction,
            ownerGeneration,
            _codeSelectionFlow.SelectedCodeId
        );
        if (claim.Kind == NetherCodeReceivedConfirmClaimKind.None)
            return NetherNativeActionResult.Completed(claim.Detail);
        if (claim.Kind != NetherCodeReceivedConfirmClaimKind.Claimed || claim.Close == null)
        {
            NetherRuntimeSeams.LogDiagnostic(
                "runtime-lifecycle",
                new("action", "code-received-confirm-rejected"),
                new("owner", ownerAction.ToString()),
                new("ownerGeneration", ownerGeneration.ToString()),
                new("codeId", _codeSelectionFlow.SelectedCodeId.ToString(CultureInfo.InvariantCulture)),
                new("sequence", claim.Sequence.ToString()),
                new("detail", claim.Detail)
            );
            return NetherNativeActionResult.BindingUnavailable(claim.Detail);
        }

        bool usesLevelUpCallback;
        object? levelUpController = null;
        lock (_gate)
        {
            usesLevelUpCallback = _codeReceivedIsLevelUp;
            levelUpController = usesLevelUpCallback ? _codeReceivedController : null;
        }
        NetherNativeActionResult invoked = usesLevelUpCallback && levelUpController != null
            ? TryInvokeVersionedGeneratedCallback(
                levelUpController,
                NetherLifecycleInteropBindings.AbyssCodeLevelUpConfirmCallback,
                new object?[] { null, claim.Close },
                "native-code-level-up-confirm"
            )
            : TryInvokeNoArgumentDelegate(
                claim.Close,
                "native-code-received-confirm"
            );
        NetherRuntimeSeams.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "code-received-confirm-invoked"),
            new("owner", ownerAction.ToString()),
            new("ownerGeneration", ownerGeneration.ToString()),
            new("codeId", _codeSelectionFlow.SelectedCodeId.ToString(CultureInfo.InvariantCulture)),
            new("sequence", claim.Sequence.ToString()),
            new("outcome", invoked.Kind.ToString()),
            new("detail", invoked.Detail)
        );
        return invoked;
    }

        private NetherNativeActionResult SelectCodeReplacement(PopupRegistration registration)
    {
        if (!IsCurrentFloorOwnedPopup(registration))
            return NetherNativeActionResult.BindingUnavailable("stale-native-code-replacement-popup");
        if (!TryReadMember(registration.Controller, "_popupType", out object? rawPopupType)
            || rawPopupType == null
            || !TryConvertInt32(rawPopupType, out int popupType)
            || popupType != 2) // Project.Nether.NetherAbyssCodeListPopup.AbyssCodeListPopupType.Replace
        {
            return NetherNativeActionResult.BindingUnavailable("missing-or-nonreplace-native-code-list-popup");
        }
        if (!_codeSelectionFlow.CanSubmitReplacement(registration.Sequence))
            return _codeReplacementPopupWait.AwaitRegistration("code-replace-popup");

        NetherNativeActionResult initialization = PollCodeListInitializationTask(registration);
        if (initialization.Kind != NetherNativeActionResultKind.Completed)
            return initialization;

        if (!TryReadMember(registration.Controller, "_afterMNetherCodeId", out object? rawReplacementId)
            || rawReplacementId == null
            || !TryConvertInt64(rawReplacementId, out long expectedReplacementId)
            || expectedReplacementId <= 0)
        {
            return NetherNativeActionResult.BindingUnavailable("missing-native-code-replacement-id");
        }

        // The popup's `_afterMNetherCodeId` is the newly selected offer.  It must agree with the
        // action selected from the server-generated offer before we choose any code to remove.
        if (expectedReplacementId != _codeSelectionFlow.SelectedCodeId)
            return NetherNativeActionResult.BindingUnavailable("native-code-replacement-offer-mismatch");

        // `_afterMNetherCodeId` is the added code; select the planned code-to-remove from the exact
        // native dictionary/tab map. The packaged controller's OnChangeTab updates only its
        // model/view; OnClickThumbnail and OnClickReplace both read popup._tabGroupView.CurrentIndex.
        // Drive the real TabGroupView and wait for that visible index before clicking.
        long removeCodeId = _codeSelectionFlow.ReplacementCodeId;
        if (removeCodeId <= 0)
            return NetherNativeActionResult.BindingUnavailable("missing-pending-code-replacement-id");
        if (!TryFindCodeListSelection(registration.Controller, removeCodeId, out int tabIndex, out int modelIndex, out string mapError))
            return NetherNativeActionResult.BindingUnavailable(mapError);

        if (!TryReadMember(registration.Popup, "_tabGroupView", out object? rawTabGroup)
            || rawTabGroup == null
            || !TryReadInt32(rawTabGroup, "CurrentIndex", out int currentTabIndex))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "missing-native-code-replacement-tab-group"
            );
        }
        NetherCodeListSelectionStep tabStep = _codeReplacementSelectionTransaction.Advance(
            registration.Sequence,
            tabIndex,
            currentTabIndex
        );
        if (tabStep.Kind == NetherCodeListSelectionStepKind.Invalid)
            return NetherNativeActionResult.BindingUnavailable(tabStep.Detail);
        if (tabStep.Kind == NetherCodeListSelectionStepKind.RequestTabActivation)
        {
            _codeReplacementTabActivationWait.Clear();
            NetherNativeActionResult activate = TryInvokeExact(
                rawTabGroup,
                NetherNativeBindingCatalog.TabGroupUpdate.Method,
                new object[] { tabIndex },
                "activate-code-replacement-tab",
                registerNativeActionTask: false
            );
            if (activate.Kind != NetherNativeActionResultKind.Started)
                return activate;
            return NetherNativeActionResult.Started(
                "awaiting-native-code-replacement-tab-activation"
            );
        }
        if (tabStep.Kind == NetherCodeListSelectionStepKind.AwaitTabActivation)
        {
            if (_codeSelectionTask != null)
            {
                NetherNativeActionResult parent = PollResultTask(_codeSelectionTask);
                if (parent.Kind != NetherNativeActionResultKind.Started)
                {
                    return parent.Kind == NetherNativeActionResultKind.Completed
                        ? NetherNativeActionResult.BindingUnavailable(
                            "native-code-confirmation-completed-before-replacement-tab-activation"
                        )
                        : parent;
                }
            }
            return _codeReplacementTabActivationWait.AwaitRegistration(
                "code-replacement-tab-activation"
            );
        }

        _codeReplacementTabActivationWait.ObserveRegistration();
        NetherNativeActionResult thumbnail = TryInvokeExact(
            registration.Controller,
            NetherNativeBindingCatalog.CodeListThumbnail.Method,
            new object[] { modelIndex },
            "select-code-replacement-thumbnail",
            registerNativeActionTask: false
        );
        if (thumbnail.Kind != NetherNativeActionResultKind.Started)
            return thumbnail;
        if (!TryReadInt32(rawTabGroup, "CurrentIndex", out int verifiedTabIndex))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "missing-native-code-replacement-current-tab"
            );
        }
        if (!TryReadCodeListBucketSelection(
                registration.Controller,
                tabIndex,
                out IReadOnlyList<NetherCodeListThumbnailSelection>? selection,
                out string selectionError
            ))
        {
            return NetherNativeActionResult.BindingUnavailable(selectionError);
        }
        if (!NetherCodeListSelectionTransaction.TryVerifySelection(
                tabIndex,
                verifiedTabIndex,
                removeCodeId,
                selection!,
                out string verificationError
            ))
        {
            return NetherNativeActionResult.BindingUnavailable(verificationError);
        }
        lock (_gate)
        {
            _codeReplacementConfirmPopup = null;
            _codeReplacementCompletePopup = null;
            _codeReplacementConfirmPopupWait.Clear();
            _codeReplacementConfirmViewWait.Clear();
            _codeReplacementCompletePopupWait.Clear();
            _codeReplacementCompleteViewWait.Clear();
        }
        NetherNativeActionResult replace = TryInvokeExact(
            registration.Controller,
            NetherNativeBindingCatalog.CodeListReplace.Method,
            Array.Empty<object>(),
            "confirm-code-replacement",
            registerNativeActionTask: false
        );
        if (replace.Kind != NetherNativeActionResultKind.Started)
            return replace;
        if (!_codeSelectionFlow.SubmitReplacement(registration.Sequence))
            return NetherNativeActionResult.BindingUnavailable("invalid-native-code-replacement-sequence");
        _codeReplacementPopupWait.ObserveRegistration();
        return NetherNativeActionResult.Started("native-code-replacement-selected");
    }

private NetherNativeActionResult PollCodeListInitializationTask(
        PopupRegistration registration
    )
    {
        if (!_codeListInitializationEvidence.TryGetTask(
                registration.Controller,
                registration.Popup,
                registration.OwnerAction,
                registration.OwnerGeneration,
                registration.Sequence,
                out object? task
            )
            || task == null)
        {
            return _codeListInitializationTaskWait.AwaitRegistration(
                "code-list-initialization"
            );
        }

        NetherNativeActionResult result = PollResultTask(task);
        if (result.Kind == NetherNativeActionResultKind.Started)
        {
            return NetherNativeActionResult.Started(
                "awaiting-native-code-list-initialization"
            );
        }
        if (result.Kind == NetherNativeActionResultKind.Completed)
        {
            _codeListInitializationTaskWait.ObserveRegistration();
            return NetherNativeActionResult.Completed(
                "native-code-list-initialization-succeeded"
            );
        }
        return result;
    }

    NetherOwnedPopupCodeReloadStart INetherOwnedPopupNativeStagePort.CaptureCodeReloadStart(
        NetherOwnedPopupStageOwner owner
    )
    {
        if (!IsCurrentOwnedPopup(NetherRuntimePopupKind.CodeOffer, owner))
            return NetherOwnedPopupCodeReloadStart.Failure("missing-code-select-popup");
        NetherRuntimeSnapshotResult snapshot = TryCaptureBattleResultCodeSnapshot();
        if (!snapshot.IsSuccess)
            return NetherOwnedPopupCodeReloadStart.Failure("code-reload-snapshot:" + snapshot.Detail);
        return new NetherOwnedPopupCodeReloadStart(
            snapshot.Snapshot!.CodeReloadCount,
            TryGetCodeCandidates(),
            string.Empty
        );
    }

    NetherNativeActionResult INetherOwnedPopupNativeStagePort.InvokeCodeReload(
        NetherCodeReloadEpochOwner owner
    )
    {
        if (!IsCurrentOwnedPopup(
                NetherRuntimePopupKind.CodeOffer,
                new NetherOwnedPopupStageOwner(owner.OwnerAction, owner.Generation, owner.Sequence, 0)
            ))
        {
            return NetherNativeActionResult.BindingUnavailable("missing-code-select-popup");
        }
        PopupRegistration? registration;
        lock (_gate)
            registration = _codeSelectPopup;
        if (registration == null)
            return NetherNativeActionResult.BindingUnavailable("missing-code-select-popup");

        NetherNativeActionResult invoke = TryInvokeExact(
            registration.Value.Controller,
            NetherNativeBindingCatalog.CodeReroll.Method,
            new[] { registration.Value.Popup },
            "reload-code"
        );
        if (invoke.Kind != NetherNativeActionResultKind.Started)
            return invoke;

        // As with Shop purchase, this native mutation has already been attempted.  An exact
        // boxed UniTask is mandatory for safe observation; do not retry RerollAsync if a game
        // version stops exposing it through the selected signature.
        if (_nativeActionTask == null)
            return NetherNativeActionResult.BindingUnavailable("code-reload-missing-native-task");
        return invoke;
    }

    NetherNativeActionResult INetherOwnedPopupNativeStagePort.InvokeCodeKeepCancel(
        NetherCodeKeepCancelOwner owner
    )
    {
        PopupRegistration? registration;
        lock (_gate)
            registration = _codeSelectPopup;
        if (registration == null
            || !IsCurrentOwnedPopup(
                NetherRuntimePopupKind.CodeOffer,
                new NetherOwnedPopupStageOwner(
                    owner.OwnerAction,
                    owner.Generation,
                    owner.Sequence,
                    owner.DecisionEpoch
                )
            ))
        {
            return NetherNativeActionResult.BindingUnavailable("missing-code-select-popup");
        }

        lock (_gate)
        {
            _codeKeepCancelTask = null;
            _codeKeepCancelTaskWait.Clear();
        }

        // Packaged ISIL proves b__13_0 merely invokes _onCancel; that native closure starts
        // HandleCancelSequenceAsync(...).Forget() without crossing the managed interop wrapper.
        // Start that exact complete task directly and retain its boxed return value, while the
        // already-begun owner/generation/sequence/epoch coordinator remains the only parent gate.
        Type? utilityType = ResolveLoadedType(NetherUtilityTypeName);
        if (utilityType == null)
        {
            return NetherNativeActionResult.BindingUnavailable(
                "binding-unavailable:code-cancel:missing-nether-utility"
            );
        }
        NetherRuntimeSeams.LogDiagnostic(
            "native-code-cancel",
            new("outcome", "direct-task-invoke-start"),
            new("controllerType", registration.Value.Controller.GetType().FullName ?? "unknown"),
            new("method", NetherCodePopupNativeBinding.CancelTaskShape)
        );
        if (!NetherCodeCancelTaskInvoker.TryInvoke(
                registration.Value.Controller,
                utilityType,
                NetherCodePopupNativeBinding.CancelTaskBinding,
                out object? cancelTask,
                out string cancelError
            ))
        {
            lock (_gate)
            {
                _codeKeepCancelTask = null;
                _codeKeepCancelTaskWait.Clear();
            }
            NetherRuntimeSeams.LogDiagnostic(
                "native-code-cancel",
                new("outcome", "direct-task-invoke-failed"),
                new("detail", cancelError)
            );
            return cancelError.StartsWith("native-code-cancel-task-exception:", StringComparison.Ordinal)
                ? NetherNativeActionResult.UnknownOutcome(cancelError)
                : NetherNativeActionResult.BindingUnavailable(cancelError);
        }

        lock (_gate)
        {
            if (!ObserveOwnedPopupKeepCancelTask(owner))
            {
                _codeKeepCancelTask = null;
                _codeKeepCancelTaskWait.Clear();
                return NetherNativeActionResult.UnknownOutcome(
                    "native-code-cancel-task-owner-registration-failed"
                );
            }
            _codeKeepCancelTask = cancelTask;
            _codeKeepCancelTaskWait.ObserveRegistration();
        }
        NetherRuntimeSeams.LogDiagnostic(
            "native-code-cancel",
            new("outcome", "direct-task-started"),
            new("taskType", cancelTask!.GetType().FullName ?? cancelTask.GetType().Name)
        );
        return NetherNativeActionResult.Started("native-code-cancel-task-started");
    }

    NetherNativeActionResult INetherOwnedPopupNativeStagePort.PollCodeKeepCancelTask(
        NetherCodeKeepCancelOwner owner
    )
    {
        object? task;
        lock (_gate)
        {
            task = _codeKeepCancelTask;
            if (task == null)
                return _codeKeepCancelTaskWait.AwaitRegistration("code-keep-cancel");
        }

        NetherNativeActionResult result = PollResultTask(task);
        if (result.Kind != NetherNativeActionResultKind.Started)
        {
            lock (_gate)
            {
                _codeKeepCancelTask = null;
                _codeKeepCancelTaskWait.Clear();
            }
        }
        return result;
    }

    NetherNativeActionResult INetherOwnedPopupNativeStagePort.InvokeCodeTransform(
        NetherCodeTransformOwner owner
    )
    {
        PopupRegistration? registration;
        lock (_gate)
            registration = _codeListPopup;
        if (registration is not PopupRegistration list
            || !list.IsLive
            || list.RuntimeGeneration != _runtimeGeneration
            || list.OwnerAction != owner.OwnerAction
            || list.OwnerGeneration != owner.Generation
            || list.Sequence != owner.Sequence
            || !TryReadCodeListPopupType(list.Controller, out int popupType)
            || popupType != 1)
        {
            return LogCodeTransformNative(
                "list-select",
                NetherNativeActionResult.BindingUnavailable("missing-owned-change-code-list-popup"),
                owner
            );
        }
        if (!TryFindCodeListSelection(
                list.Controller,
                owner.ReplaceCodeId,
                out int tabIndex,
                out int modelIndex,
                out string mapError
            ))
        {
            return LogCodeTransformNative(
                "list-select",
                NetherNativeActionResult.BindingUnavailable(mapError),
                owner
            );
        }

        lock (_gate)
        {
            _codeTransformTask = null;
            _codeTransformTaskWait.Clear();
            _codeTransformConfirmPopup = null;
            _codeTransformCompletePopup = null;
        }

        Type? utilityType = ResolveLoadedType(NetherUtilityTypeName);
        if (utilityType == null)
        {
            return LogCodeTransformNative(
                "list-select",
                NetherNativeActionResult.BindingUnavailable(
                    "binding-unavailable:code-transform:missing-nether-utility"
                ),
                owner
            );
        }
        NetherRuntimeSeams.LogDiagnostic(
            "native-code-transform",
            new("outcome", "direct-task-invoke-start"),
            new("beforeCodeId", owner.ReplaceCodeId.ToString(CultureInfo.InvariantCulture)),
            new("controllerType", list.Controller.GetType().FullName ?? "unknown"),
            new("method", NetherCodeTransformNativeBinding.TransformTaskShape)
        );
        if (!NetherCodeTransformTaskInvoker.TryInvoke(
                list.Controller,
                utilityType,
                owner.ReplaceCodeId,
                NetherCodeTransformNativeBinding.TransformTaskBinding,
                out object? transformTask,
                out string transformError
            ))
        {
            lock (_gate)
            {
                _codeTransformTask = null;
                _codeTransformTaskWait.Clear();
            }
            NetherRuntimeSeams.LogDiagnostic(
                "native-code-transform",
                new("outcome", "direct-task-invoke-failed"),
                new("beforeCodeId", owner.ReplaceCodeId.ToString(CultureInfo.InvariantCulture)),
                new("detail", transformError)
            );
            NetherNativeActionResult failed = transformError.StartsWith(
                "native-code-transform-task-exception:",
                StringComparison.Ordinal
            )
                ? NetherNativeActionResult.UnknownOutcome(transformError)
                : NetherNativeActionResult.BindingUnavailable(transformError);
            return LogCodeTransformNative("list-select", failed, owner);
        }

        lock (_gate)
        {
            if (!ObserveOwnedPopupCodeTransformTask(owner))
            {
                _codeTransformTask = null;
                _codeTransformTaskWait.Clear();
                return LogCodeTransformNative(
                    "list-select",
                    NetherNativeActionResult.UnknownOutcome(
                        "native-code-transform-task-owner-registration-failed"
                    ),
                    owner
                );
            }
            _codeTransformTask = transformTask;
            _codeTransformTaskWait.ObserveRegistration();
        }
        NetherRuntimeSeams.LogDiagnostic(
            "native-code-transform",
            new("outcome", "direct-task-started"),
            new("beforeCodeId", owner.ReplaceCodeId.ToString(CultureInfo.InvariantCulture)),
            new("taskType", transformTask!.GetType().FullName ?? transformTask.GetType().Name)
        );
        return LogCodeTransformNative(
            "list-select",
            NetherNativeActionResult.Started("start-code-transform"),
            owner,
            "tab=" + tabIndex + ",model=" + modelIndex
        );
    }

    NetherNativeActionResult INetherOwnedPopupNativeStagePort.InvokeCodeTransformConfirm(
        NetherCodeTransformOwner owner
    )
    {
        PopupRegistration? registration;
        lock (_gate)
            registration = _codeTransformConfirmPopup;
        if (registration == null)
            return AwaitCodeTransformSupportPopup("confirm", owner);
        if (!IsMatchingCodeTransformSupport(registration.Value, owner))
        {
            return LogCodeTransformNative(
                "confirm",
                NetherNativeActionResult.BindingUnavailable("invalid-code-transform-confirm-popup"),
                owner
            );
        }

        NetherNativeActionResult invoked = InvokeCodeChangeConfirmation(
            registration.Value.Controller,
            owner.ReplaceCodeId,
            "confirm-code-transform"
        );
        if (invoked.Kind != NetherNativeActionResultKind.Started)
            return LogCodeTransformNative("confirm", invoked, owner);
        lock (_gate)
        {
            if (_codeTransformConfirmPopup is PopupRegistration current
                && current.Sequence == registration.Value.Sequence)
            {
                _codeTransformConfirmPopup = null;
            }
        }
        return LogCodeTransformNative(
            "confirm",
            NetherNativeActionResult.Completed("native-code-transform-confirmed"),
            owner
        );
    }

    private bool IsMatchingCodeTransformSupport(
        PopupRegistration registration,
        NetherCodeTransformOwner owner
    ) => registration.IsLive
        && registration.RuntimeGeneration > 0
        && registration.RuntimeGeneration == _runtimeGeneration
        && registration.OwnerAction == owner.OwnerAction
        && registration.OwnerGeneration == owner.Generation
        && registration.Sequence > owner.Sequence
        && _floorParentAction?.Kind == NetherActionKind.SelectFloor
        && _floorParentGeneration == owner.Generation;

    private NetherNativeActionResult AwaitCodeTransformSupportPopup(
        string stage,
        NetherCodeTransformOwner owner
    )
    {
        object? task;
        lock (_gate)
            task = _codeTransformTask;
        if (task == null)
        {
            return LogCodeTransformNative(
                stage,
                NetherNativeActionResult.Started("await-code-transform-" + stage + "-popup"),
                owner
            );
        }

        NetherNativeActionResult taskState = PollResultTask(task);
        NetherNativeActionResult result = taskState.Kind switch
        {
            NetherNativeActionResultKind.Started =>
                NetherNativeActionResult.Started("await-code-transform-" + stage + "-popup"),
            NetherNativeActionResultKind.Completed =>
                NetherNativeActionResult.BindingUnavailable("code-transform-task-completed-before-" + stage + "-popup"),
            _ => taskState,
        };
        return LogCodeTransformNative(stage, result, owner);
    }

    private static NetherNativeActionResult LogCodeTransformNative(
        string stage,
        NetherNativeActionResult result,
        NetherCodeTransformOwner owner,
        string? extra = null
    )
    {
        NetherRuntimeSeams.LogDiagnostic(
            "code-transform",
            new("stage", stage),
            new("outcome", result.Kind.ToString()),
            new("detail", result.Detail),
            new("generation", owner.Generation.ToString()),
            new("sequence", owner.Sequence.ToString()),
            new("beforeCodeId", owner.ReplaceCodeId.ToString()),
            new("extra", extra ?? "-")
        );
        return result;
    }

    private NetherRuntimePopupResult TryMapCodeListPopup(PopupRegistration registration)
    {
        if (!TryReadCodeListPopupType(registration.Controller, out int popupType))
            return NetherRuntimePopupResult.Failure("missing-native-code-list-popup-type");

        // Project.Nether.NetherAbyssCodeListPopup.AbyssCodeListPopupType:
        // Normal=0, Change=1, Replace=2. Change is the separately dispatchable target_type=7
        // stage. Replace is a legal popup inside the already-dispatched CodeOffer Receive task:
        // expose it as a native continuation so RuntimeFlow polls that retained task instead of
        // faulting or redispatching the offer.
        return popupType switch
        {
            1 => MapCodeTransformPopup(registration),
            2 => MapCodeReplacePopup(registration),
            _ => NetherRuntimePopupResult.Failure(
                "owned-code-list-internal-popup-type:" + popupType
            ),
        };
    }

    private NetherRuntimePopupResult MapCodeTransformPopup(PopupRegistration registration)
    {
        NetherNativeActionResult initialization;
        lock (_gate)
            initialization = PollCodeListInitializationTask(registration);
        bool changeCallbackReadable = TryReadMember(
            registration.Controller,
            "_onChangeButtonClicked",
            out object? changeAction
        );
        NetherCodePopupReadinessResult readiness = NetherCodePopupReadiness.EvaluateTransform(
            initialization,
            changeCallbackReadable,
            changeAction != null
        );
        if (readiness.IsPending)
        {
            return NetherRuntimePopupResult.Pending(
                new NetherRuntimePopupContext { Kind = NetherRuntimePopupKind.CodeTransform },
                readiness.Detail
            );
        }
        if (!readiness.IsReady)
            return NetherRuntimePopupResult.Failure(readiness.Detail);

        return NetherRuntimePopupResult.Success(new NetherRuntimePopupContext
        {
            Kind = NetherRuntimePopupKind.CodeTransform,
        });
    }

    private static bool TryReadCodeListPopupType(object controller, out int popupType)
    {
        popupType = -1;
        return controller != null
            && TryReadMember(controller, "_popupType", out object? rawPopupType)
            && rawPopupType != null
            && TryConvertInt32(rawPopupType, out popupType);
    }

    private static bool TryFindCodeListSelection(
        object controller,
        long codeId,
        out int tabIndex,
        out int modelIndex,
        out string error
    )
    {
        tabIndex = -1;
        modelIndex = -1;
        if (!TryReadMember(controller, "_modelDictionary", out object? modelDictionary) || modelDictionary == null
            || !TryReadStaticMember(controller.GetType(), "TabIndexes", out object? tabIndexes) || tabIndexes == null)
        {
            error = "missing-code-list-model-dictionary";
            return false;
        }

        var tabMappings = new List<NetherCodeListTabMappingEntry>();
        foreach (object entry in Enumerate(tabIndexes))
        {
            if (!TryReadMember(entry, "Key", out object? rawCategory) || rawCategory == null
                || !TryReadMember(entry, "Value", out object? rawTabIndex) || rawTabIndex == null
                || !TryConvertInt32(rawCategory, out int category)
                || !TryConvertInt32(rawTabIndex, out int mappedTabIndex))
            {
                error = "invalid-code-list-tab-index-map";
                return false;
            }
            tabMappings.Add(new NetherCodeListTabMappingEntry(category, mappedTabIndex));
        }

        foreach (object entry in Enumerate(modelDictionary))
        {
            if (!TryReadMember(entry, "Key", out object? rawBucketKey) || rawBucketKey == null
                || !TryReadMember(entry, "Value", out object? models) || models == null
                || !TryConvertInt32(rawBucketKey, out int modelBucketKey))
            {
                error = "invalid-code-list-model-dictionary";
                return false;
            }

            int itemIndex = 0;
            foreach (object model in Enumerate(models))
            {
                if (!TryReadCodeId(model, out long candidateId))
                {
                    error = "missing-code-thumbnail-id";
                    return false;
                }
                if (candidateId == codeId)
                {
                    if (!TryReadMember(
                            model,
                            "NetherCodeCategoryType",
                            out object? rawModelCategory
                        )
                        || rawModelCategory == null
                        || !TryConvertInt32(rawModelCategory, out int modelCategory))
                    {
                        error = "missing-code-thumbnail-category:" + codeId;
                        return false;
                    }
                    if (!NetherCodeListSelectionMapping.TryResolveTabIndex(
                            modelBucketKey,
                            modelCategory,
                            tabMappings,
                            out tabIndex,
                            out error
                        ))
                    {
                        return false;
                    }
                    modelIndex = itemIndex;
                    error = string.Empty;
                    return true;
                }
                itemIndex++;
            }
        }

        error = "unmapped-code-thumbnail:" + codeId;
        return false;
    }

    private static bool TryReadCodeListBucketSelection(
        object controller,
        int targetTabIndex,
        out IReadOnlyList<NetherCodeListThumbnailSelection>? selection,
        out string error
    )
    {
        selection = null;
        if (targetTabIndex < 0
            || !TryReadMember(controller, "_modelDictionary", out object? modelDictionary)
            || modelDictionary == null)
        {
            error = "missing-code-list-model-dictionary";
            return false;
        }

        object? targetModels = null;
        foreach (object entry in Enumerate(modelDictionary))
        {
            if (!TryReadMember(entry, "Key", out object? rawBucketKey)
                || rawBucketKey == null
                || !TryReadMember(entry, "Value", out object? models)
                || models == null
                || !TryConvertInt32(rawBucketKey, out int bucketKey))
            {
                error = "invalid-code-list-model-dictionary";
                return false;
            }
            if (bucketKey != targetTabIndex)
                continue;
            if (targetModels != null)
            {
                error = "duplicate-code-list-model-bucket:" + targetTabIndex;
                return false;
            }
            targetModels = models;
        }
        if (targetModels == null)
        {
            error = "missing-code-list-model-bucket:" + targetTabIndex;
            return false;
        }

        var mapped = new List<NetherCodeListThumbnailSelection>();
        foreach (object model in Enumerate(targetModels))
        {
            if (!TryReadCodeId(model, out long codeId)
                || !TryReadBoolean(model, "IsSelected", out bool isSelected))
            {
                error = "invalid-code-list-thumbnail-selection-state";
                return false;
            }
            mapped.Add(new NetherCodeListThumbnailSelection(codeId, isSelected));
        }

        selection = mapped;
        error = string.Empty;
        return true;
    }

}
