namespace MultiMic.Core;

/// <summary>What the engine and the process that holds the virtual mic agree on.</summary>
public static class MicHost
{
    public const string PipeName = "MultiMic.Mic";
    public const byte Frame = 1, End = 2;
}
