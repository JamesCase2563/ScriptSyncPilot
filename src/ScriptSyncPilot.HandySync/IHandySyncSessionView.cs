namespace ScriptSyncPilot.HandySync;

internal interface IHandySyncSessionView
{
    void OnSessionStateChanged(HandySyncSessionViewState state);
    void OnSessionLogMessage(string message);
}

internal enum HandySyncSlider { Offset, Stroke }

internal interface IHandySyncViewRegistration : IDisposable
{
    void SetAdjusting(HandySyncSlider slider, bool adjusting);
    void SetVisible(bool visible);
}
