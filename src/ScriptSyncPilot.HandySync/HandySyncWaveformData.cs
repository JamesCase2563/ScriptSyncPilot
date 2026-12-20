using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.HandySync;

/// <summary>A detached, read-only presentation snapshot, shared for one selected script revision.</summary>
public sealed class HandySyncWaveformData
{
    internal HandySyncWaveformData(IReadOnlyList<FunscriptAction> actions)
    {
        Actions = Array.AsReadOnly(actions.ToArray());
        DurationSeconds = Actions.Count > 0 ? Actions[^1].At / 1000.0 : 0;
        FittedSpeedRange = SegmentSpeedScaleCalculator.FitToScript(Actions);
    }

    public IReadOnlyList<FunscriptAction> Actions { get; }
    public double DurationSeconds { get; }
    public SegmentSpeedColorRange FittedSpeedRange { get; }
}
