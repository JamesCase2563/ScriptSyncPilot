using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.HandySync;

/// <summary>
/// UI and application services needed by the session controller. It contains
/// no WinForms controls so MainForm, MinimalForm, or a future third view can
/// provide an implementation without becoming the session owner.
/// </summary>
internal interface IHandySyncSessionHost
{
    AppSettings Settings { get; }
    Funscript? Script { get; }
    bool IsClosing { get; }
    CancellationToken LifetimeCancellation { get; }

    void Post(Action callback);
    void SetStatus(string text);
    void Log(string message);
    void SetOffsetState(string text);
    void SetStrokeState(string text);
    void SetPlaybackControls(bool attached, bool canPlay, bool canPause);
    void ApplyAcceptedOffset(int milliseconds);
    void ApplyAcceptedStrokeRange(HandyApiClient.SliderStroke stroke);
}
