namespace ScriptSyncPilot.HandySync;

internal readonly record struct MinimalModeSnapshot(
    Rectangle Bounds,
    FormWindowState WindowState,
    bool TopMost,
    bool HadFocus);

/// <summary>Owns the reversible presentation transition between normal and minimal mode.</summary>
internal sealed class MinimalModeStateMachine
{
    private MinimalModeSnapshot? _snapshot;

    public bool IsMinimal { get; private set; }

    public bool Enter(MinimalModeSnapshot current)
    {
        if (IsMinimal) return false;
        _snapshot = current;
        IsMinimal = true;
        return true;
    }

    public bool Exit(out MinimalModeSnapshot snapshot)
    {
        if (!IsMinimal || _snapshot is not { } saved)
        {
            snapshot = default;
            return false;
        }

        _snapshot = null;
        IsMinimal = false;
        snapshot = saved;
        return true;
    }

    public bool Reset(out MinimalModeSnapshot snapshot)
    {
        if (!IsMinimal || _snapshot is not { } saved)
        {
            snapshot = default;
            IsMinimal = false;
            _snapshot = null;
            return false;
        }

        snapshot = saved;
        IsMinimal = false;
        _snapshot = null;
        return true;
    }
}
