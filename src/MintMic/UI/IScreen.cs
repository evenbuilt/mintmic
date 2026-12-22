namespace MintMic.UI;

/// <summary>A full-window step. Screens start and stop their own work as they come and go.</summary>
public interface IScreen
{
    /// <summary>The screen is now in place. Set the ring, start listening, start animations.</summary>
    void OnShown();

    /// <summary>The screen is being replaced. Stop capture, playback and timers.</summary>
    void OnLeaving();

    /// <summary>The window was hidden (false) or came back (true) while this screen is up.</summary>
    void OnWindowShown(bool shown) { }
}
