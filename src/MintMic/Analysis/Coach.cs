namespace MintMic.Analysis;

/// <summary>One thing to change in the room before tuning, in plain words.</summary>
public sealed record Advice(string Title, string Text);

/// <summary>
/// The mic coach. No setting can make up for a mic that's too far away or a room that echoes, so it says so first.
/// It speaks up only when the difference would be heard, and never more than one thing at a time.
/// </summary>
public static class Coach
{
    public const double EchoMs = 550, FarSnrDb = 22, NoisySnrDb = 15;

    /// <param name="removesEcho">Echo reduction is on, so part of the echo goes anyway.</param>
    public static Advice? For(Measurements m, bool removesEcho = false)
    {
        bool echoes = m.EchoMs >= EchoMs;
        // A steady noise source is easier to switch off than a mic is to move.
        if (m.SnrDb < NoisySnrDb && m.SteadyNoise)
            return new("It's loud around you", "A fan or air conditioning is almost as loud as your voice. Turn it off or point the mic away from it, and come a little closer.");
        if (echoes && m.SnrDb < FarSnrDb || m.SnrDb < NoisySnrDb)
            return new("Move closer to your mic", "It hears about as much room as voice. About a hand's width from your mouth is right for most mics, a little to the side.");
        if (echoes)
            return new("Your room echoes", "Hard walls send your voice back into the mic. Coming closer helps most; curtains, a carpet or an open wardrobe help too."
                                            + (removesEcho ? " Echo reduction takes out part of the rest." : ""));
        return null;
    }
}
