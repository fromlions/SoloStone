using System;
using System.Globalization;
using System.Runtime.ExceptionServices;

// The shortcuts (KnownMove, QuietEnd, QuietHits) must not change a decision. Some positions are decided twice, with and without them. The second pilot has its own copy of the position
// and of what the first one remembers, so a check changes nothing in the game.
internal sealed class SpeedCheck
{
    internal sealed class Failure : Exception { internal Failure(string message) : base(message) { } }

    private readonly RatingPilot pilot;
    private string difference;
    internal SpeedCheck(RatingPilot pilot) { this.pilot = pilot; }

    internal PilotDecision Decide(FairBotState root)
    {
        var engineOnly = pilot.WithoutShortcuts(); var copy = root.ForkForSearch(null);
        var expected = Try(engineOnly, copy); var found = Try(pilot, root);
        if (Text(expected) != Text(found)) difference = "with shortcuts " + Text(found) + ", without " + Text(expected);
        if (found.Error != null) ExceptionDispatchInfo.Throw(found.Error);
        return found.Decision;
    }
    // Not thrown inside Decide: BotDriver answers every error there with a simple move.
    internal void ThrowIfDifferent(int game, int seed, int turn)
    {
        if (difference != null) throw new Failure($"SPEED CHECK FAILED in game {game}, seed {seed}, turn {turn}: {difference}. "
            + "A shortcut no longer does what the engine does. The run is stopped; games it has already written may be wrong too.");
    }

    private static (PilotDecision Decision, Exception Error) Try(RatingPilot pilot, FairBotState state)
    {
        try { return (pilot.Decide(state), null); } catch (Exception e) when (!(e is OutOfMemoryException)) { return (null, e); }
    }
    // With all digits of the value: a mistake can be small.
    private static string Text((PilotDecision Decision, Exception Error) result) => result.Error != null ? "an error"
        : result.Decision.Action + " worth " + result.Decision.Value.ToString(CultureInfo.InvariantCulture) + " after " + result.Decision.Nodes + " positions";
}
