// A position to be judged. After a quiet end of the turn there are only facts: the engine plays that end when somebody asks for the position itself.
internal sealed class Leaf
{
    private readonly FairBotState beforeEnd;
    private FairBotState state;

    internal Leaf(FairBotState state) { this.state = state; Facts = state.Facts; }
    internal static Leaf AfterQuietEnd(FairBotState state) => new Leaf(state, QuietEnd.After(state));
    private Leaf(FairBotState beforeEnd, FairFacts facts) { this.beforeEnd = beforeEnd; Facts = facts; }

    internal FairFacts Facts { get; }
    internal FairBotState State => state ??= KnownMove.EndTurn(beforeEnd);
    // A quiet end changes no body, no weapon and no card we know: what looks at these only can look at the position before it.
    internal FairBotState SameCards => beforeEnd ?? state;
    // A quiet end neither ends the game nor asks a question.
    internal bool IsTerminal => beforeEnd == null && state.IsTerminal;
    internal bool HasPendingChoice => beforeEnd == null && state.HasPendingChoice;
}
