using System;
using System.Collections.Generic;
using System.Linq;
using SabberStoneCore.Enums;
using SabberStoneCore.Tasks.PlayerTasks;

// One line of play in the own turn.
internal sealed class Line
{
    internal FairBotState State;      // after the last move
    internal Leaf End;                // after the end of the turn
    internal BotAction First;         // the move to make now
    internal double Worth, Value;     // of End, and with all that is added to it for this line
    private string board;
    internal string Board => board ??= BoardKey.Full(End.Facts);
}

// The players of the rating games. All of them search their own turn: the best twelve positions are played on, up to 160 positions. This one judges a position after the end of the
// turn with the plain evaluation of FairBotState, and may always stop.
internal class RatingPilot
{
    protected const int Width = 12, Nodes = 160;
    protected const double Win = 990000;
    protected virtual int Depth => 6;
    protected virtual bool MayStop => true;

    // Off for the pilot that SpeedCheck compares with: then the engine plays everything.
    protected bool Shortcuts { get; private set; } = true;
    internal RatingPilot WithoutShortcuts() { var pilot = Copy(); pilot.Shortcuts = false; return pilot; }
    protected virtual RatingPilot Copy() => (RatingPilot)MemberwiseClone();

    internal PilotDecision Decide(FairBotState root) => FindLethal(root) ?? Search(root);
    protected virtual PilotDecision FindLethal(FairBotState root) => null;

    private PilotDecision Search(FairBotState root)
    {
        Begin(root);
        var endTurn = MayStop ? MoveOrder.Of(root).FirstOrDefault(a => a.Type == PlayerTaskType.END_TURN) : null;
        var moves = Moves(root).ToArray();
        if (moves.Length == 0) return new PilotDecision { Action = endTurn, Stop = SearchStop.Forced };
        var stop = endTurn == null ? null : Judge(root, endTurn); var best = stop; var lines = new List<Line>(); int nodes = 0;
        foreach (var line in Lines(root, moves))
        {
            nodes++; Remember(lines, line);
            if (best == null || line.Value > best.Value) best = line;
            if (line.Value >= Win) break;
        }
        if (stop != null && best.Value < Win && lines.Count > 0) best = Reconsider(stop, lines, best);
        return new PilotDecision { Action = best?.First ?? moves[0], Value = best?.Value ?? double.NegativeInfinity, Nodes = nodes, Stop = SearchStop.Depth };
    }
    private IEnumerable<Line> Lines(FairBotState root, BotAction[] moves)
    {
        var front = new List<Line> { new Line { State = root } }; int nodes = 0;
        for (int depth = 1; depth <= Depth && front.Count > 0; depth++)
        {
            var next = new List<Line>();
            foreach (var parent in front)
                foreach (var move in depth == 1 ? moves : Moves(parent.State).Take(Width))
                {
                    if (depth > 1 && nodes >= Nodes) yield break;
                    nodes++;
                    Line line;
                    try { line = Follow(parent, move, depth); } catch (Exception e) when (FairHistory.IsPrivate(e)) { continue; }
                    yield return line;
                    if (line.State.CanExpand) next.Add(line);
                }
            front = next.OrderByDescending(l => l.Value).Take(Width).ToList();
        }
    }

    // Before a search. After it: the lines to look at again, and the choice between them.
    protected virtual void Begin(FairBotState root) { }
    protected virtual void Remember(List<Line> lines, Line line) { }
    protected virtual Line Reconsider(Line stop, List<Line> lines, Line best) => best;

    // One move for each choice of card and target; a new minion goes to the left.
    protected virtual IEnumerable<BotAction> Moves(FairBotState state) => Placements(state).Select(g => g[0]);
    protected static IEnumerable<BotAction[]> Placements(FairBotState state) => MoveOrder.Of(state).Where(a => a.Type != PlayerTaskType.END_TURN)
        .GroupBy(a => a.WithoutPosition).Select(g => g.OrderBy(a => a.Position).ToArray());
    // For a move from the list of this position.
    protected FairBotState Play(FairBotState state, BotAction move) => Shortcuts ? KnownMove.Play(state, move) : state.Apply(move);
    protected Leaf EndTurn(FairBotState state) => !Shortcuts ? new Leaf(state.ForReplyEndTurn())
        : QuietEnd.Is(state) ? Leaf.AfterQuietEnd(state) : new Leaf(KnownMove.EndTurn(state));
    // Of two lines of the same value the shorter one.
    protected virtual Line Follow(Line parent, BotAction move, int depth)
    {
        var line = Judge(Play(parent.State, move), parent.First ?? move);
        line.Value -= depth * .01;
        return line;
    }
    protected virtual Line Judge(FairBotState state, BotAction first)
    {
        var end = AfterTurn(state); double worth = Worth(end);
        return new Line { State = state, First = first, End = end, Worth = worth, Value = worth };
    }
    protected virtual Leaf AfterTurn(FairBotState state) => state.IsTerminal || state.HasPendingChoice || !state.CanExpand ? new Leaf(state) : EndTurn(state);
    // FairBotState counts a secret in hand but not in play, so playing one would look like a loss: it keeps its price, and one point.
    protected virtual double Worth(Leaf leaf)
    {
        var state = leaf.SameCards;
        return state.Evaluate() + (state.IsTerminal ? 0 : Position.Me(state, Position.Game(state)).SecretZone.Sum(c => 1 + (2 + c.Cost * 1.8)));
    }
}

// The simplest player: every position is judged as it is, and ending the turn is a move like the others.
internal sealed class SimplePilot : RatingPilot
{
    protected override int Depth => 5;
    protected override bool MayStop => false;
    protected override Leaf AfterTurn(FairBotState state) => new Leaf(state);
    // One place for each choice first, then the other places.
    protected override IEnumerable<BotAction> Moves(FairBotState state)
    {
        var all = state.OrderedActions; var first = all.GroupBy(a => a.WithoutPosition).Select(g => g.First()).Take(Width).ToList();
        return first.Concat(all.Where(a => !first.Contains(a))).Take(Width);
    }
}
