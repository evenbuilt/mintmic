namespace MintMic.Engine;

/// <summary>What to say when the engine can't do its work, and what helps.</summary>
public static class EngineText
{
    public enum Help { None, TryAgain, MicPrivacy, VirtualMic }

    public static (string Text, string Button, Help Help) Problem(EngineState state, string? mic) => state switch
    {
        EngineState.MicBlocked => ("Windows isn't letting MintMic use your mic. Allow desktop apps to use it.", "Open privacy settings", Help.MicPrivacy),
        EngineState.MicBusy => ($"Another app has taken over {mic ?? "your mic"}. Close it and your sound comes back.", "Try again", Help.TryAgain),
        EngineState.MicGone => ($"{mic ?? "Your mic"} isn't sending any sound. Plug it in again.", "Try again", Help.TryAgain),
        EngineState.OutputGone => ("The virtual mic is gone, so your apps can't hear you.", "Fix it", Help.VirtualMic),
        EngineState.Failed => ("MintMic's sound engine can't run right now.", "Try again", Help.TryAgain),
        _ => ("", "", Help.None),
    };
}
