namespace MultiMic.App;

/// <summary>Learns first-hand that the user signs out or turns the PC off, or that this was cancelled.</summary>
public sealed class ShutdownWatch : NativeWindow, IDisposable
{
    private const int QueryEndSession = 0x11, EndSession = 0x16;

    /// <summary>True: about to end. False: another program stopped it, so all goes on.</summary>
    public event Action<bool>? Announced;
    /// <summary>It ends now; Windows waits a few seconds for this to return.</summary>
    public event Action? Ending;

    public ShutdownWatch() => CreateHandle(new CreateParams { Caption = "MicPilot" });

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == QueryEndSession) { Announced?.Invoke(true); m.Result = 1; return; }
        if (m.Msg == EndSession)
        {
            if (m.WParam == 0) Announced?.Invoke(false); else Ending?.Invoke();
            m.Result = 0;
            return;
        }
        base.WndProc(ref m);
    }

    public void Dispose() => DestroyHandle();
}
