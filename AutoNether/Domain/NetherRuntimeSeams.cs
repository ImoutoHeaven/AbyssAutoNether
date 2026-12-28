#nullable enable

using System;
using System.Threading;

namespace AutoNether.Services;

internal readonly record struct NetherAutoClimbDiagnosticField(string Name, string Value);

internal enum NetherLogLevel
{
    Info,
    Warning,
    Error,
}

internal delegate void NetherLogSink(NetherLogLevel level, string message);

internal delegate void NetherDiagnosticSink(
    string eventName,
    params NetherAutoClimbDiagnosticField[] fields
);

internal sealed record NetherBattleSettingsAccessorCallbacks(
    Action? OnRegistered,
    Action? OnUnregistered,
    Action? OnDestroying
);

internal readonly record struct NetherAutomationStateSnapshot(
    bool IsEnabled,
    bool HasDeferredEnableIntent,
    NetherAutoClimbPhase Phase
);

/// <summary>
/// Pure L1 callback registry eliminating upward dependencies from L5/L6 into L7
/// (<c>Plugin</c>, <c>Config</c>, <c>Logger</c>, and <c>NetherAutoClimbController</c>).
/// </summary>
internal static class NetherRuntimeSeams
{
    private static readonly NetherLogSink NoOpLogSink = static (_, _) => { };
    private static readonly NetherDiagnosticSink NoOpDiagnosticSink = static (_, _) => { };
    private static readonly Func<bool> DefaultDetailedLogging = static () => false;
    private static readonly Func<string?> DefaultConfigPathProvider = static () => null;
    private static readonly Func<NetherAutomationStateSnapshot> DefaultAutomationStateProvider =
        static () => default;
    private static readonly NetherBattleSettingsAccessorCallbacks EmptyCallbacks =
        new(null, null, null);

    private static NetherLogSink _logSink = NoOpLogSink;
    private static NetherDiagnosticSink _diagnosticSink = NoOpDiagnosticSink;
    private static Func<bool> _detailedLogging = DefaultDetailedLogging;
    private static Func<string?> _configPathProvider = DefaultConfigPathProvider;
    private static Func<NetherAutomationStateSnapshot> _automationStateProvider =
        DefaultAutomationStateProvider;
    private static Action? _onFloorSelectionTerminated;
    private static NetherBattleSettingsAccessorCallbacks _battleSettingsAccessorCallbacks =
        EmptyCallbacks;

    public static NetherLogSink LogSink
    {
        get => Volatile.Read(ref _logSink);
        set => Volatile.Write(ref _logSink, value ?? NoOpLogSink);
    }

    public static NetherDiagnosticSink DiagnosticSink
    {
        get => Volatile.Read(ref _diagnosticSink);
        set => Volatile.Write(ref _diagnosticSink, value ?? NoOpDiagnosticSink);
    }

    public static Func<bool> DetailedLogging
    {
        get => Volatile.Read(ref _detailedLogging);
        set => Volatile.Write(ref _detailedLogging, value ?? DefaultDetailedLogging);
    }

    public static Func<string?> ConfigPathProvider
    {
        get => Volatile.Read(ref _configPathProvider);
        set => Volatile.Write(ref _configPathProvider, value ?? DefaultConfigPathProvider);
    }

    public static Func<NetherAutomationStateSnapshot> AutomationStateProvider
    {
        get => Volatile.Read(ref _automationStateProvider);
        set => Volatile.Write(ref _automationStateProvider, value ?? DefaultAutomationStateProvider);
    }

    public static Action? OnFloorSelectionTerminated
    {
        get => Volatile.Read(ref _onFloorSelectionTerminated);
        set => Volatile.Write(ref _onFloorSelectionTerminated, value);
    }

    public static NetherBattleSettingsAccessorCallbacks BattleSettingsAccessorCallbacks
    {
        get => Volatile.Read(ref _battleSettingsAccessorCallbacks);
        set => Volatile.Write(ref _battleSettingsAccessorCallbacks, value ?? EmptyCallbacks);
    }

    public static void LogInfo(string message) => LogSink(NetherLogLevel.Info, message);

    public static void LogWarning(string message) => LogSink(NetherLogLevel.Warning, message);

    public static void LogError(string message) => LogSink(NetherLogLevel.Error, message);

    public static void LogDiagnostic(
        string eventName,
        params NetherAutoClimbDiagnosticField[] fields
    ) => DiagnosticSink(eventName, fields);
}
