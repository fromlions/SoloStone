using System;
using System.Collections.Generic;
using System.Linq;
using SabberStoneCore.Model;
using SabberStoneCore.Tasks.PlayerTasks;

// The strongest rating player. It looks for a win this turn, judges with DeckPlanEvaluator.Worth, and judges the best few lines again after the answer of the enemy board.
internal sealed class StrongPilot : RatingPilot
{
    private const int Finalists = 5, Remembered = 32;
    private const int QuickLethal = 60, DeepLethal = 240;
    private const double Lost = -900000;
    // The result of an answer that ends the game on some rolls only.
    private const double LuckyWin = 200;

    private readonly DeckPlanEvaluator evaluator;
    private LiveEffects effects;
    private readonly OwnDeck deck;
    // What the answer to a position changes, by board: the same boards come back in every decision of one turn. Null: there is no answer.
    private Dictionary<string, double?> answers = new Dictionary<string, double?>();
    private int turn = -1;
    // Hero powers met in this search, by card.
    private Dictionary<string, double> powers = new Dictionary<string, double>();
    private FairBotState root;

    internal StrongPilot(NpcDeckEntry entry)
    {
        evaluator = DeckPlanEvaluator.ForRatings(entry); effects = new LiveEffects(evaluator); deck = new OwnDeck(entry.ExpandedCardIds());
    }

    protected override RatingPilot Copy()
    {
        var pilot = (StrongPilot)base.Copy();
        pilot.answers = new Dictionary<string, double?>(answers); pilot.powers = new Dictionary<string, double>(powers); pilot.effects = effects.Copy();
        return pilot;
    }

    // ---- a win this turn
    protected override PilotDecision FindLethal(FairBotState state)
    {
        if (!MayWin(state.Facts)) return null;
        var found = Run(new LethalJob(state, QuickLethal, null, null, true));
        if (found.Outcome == LethalOutcome.Incomplete) // cards first: the quick search begins with the attacks
            found = Run(new LethalJob(state, DeepLethal, null, LethalJob.ImmediateActions(state).OrderBy(a => a.Type == PlayerTaskType.PLAY_CARD ? 0 : 1).ToArray(), true));
        return found.Outcome != LethalOutcome.Found ? null : new PilotDecision { Action = found.Line[0], Value = 1000000, Nodes = found.Nodes, Stop = SearchStop.Terminal };
    }
    private static LethalResult Run(LethalJob job) { while (!job.IsDone) job.StepNode(); return job.Result; }
    // LethalBound counts an attack bonus for a whole side once; it counts for every attacker.
    private static bool MayWin(FairFacts f)
    {
        long life = (long)f.Opponent.Hero.Health + f.Opponent.Hero.Armor, damage = LethalBound.UpperBound(f);
        if (damage >= life) return true;
        int attackers = f.Own.Board.Count(c => !c.Frozen && !c.CantAttack) + 3;
        return damage + f.Own.Hand.Where(c => !c.Unknown && c.Cost <= f.Own.Mana).Sum(c => attackers * SideAttackBonus(c.CardId)) >= life;
    }
    private static long SideAttackBonus(string id)
    {
        string text = (Cards.FromId(id).Text ?? "").ToLowerInvariant();
        return !text.Contains("your ") || !text.Contains("attack") ? 0
            : System.Text.RegularExpressions.Regex.Matches(text, @"\d+").Select(m => long.Parse(m.Value)).DefaultIfEmpty(0).Max();
    }

    // ---- the search
    protected override void Begin(FairBotState state)
    {
        root = state; powers.Clear(); effects.NewDecision(state.Facts.Turn);
        evaluator.SetTriggerEvidence(state.OwnEvidence, state.OpponentEvidence);
        if (turn != state.Facts.Turn) { answers.Clear(); turn = state.Facts.Turn; }
    }
    // A new minion is also tried in the middle.
    protected override IEnumerable<BotAction> Moves(FairBotState state) => Placements(state).SelectMany(g => g.Length < 3 ? g.Take(1) : new[] { g[0], g[g.Length / 2] });
    protected override Line Follow(Line parent, BotAction move, int depth)
    {
        Line line;
        if (deck.Searches(parent.State, move))
        {
            line = Judge(deck.WithCardsLeft(parent.State, 7919 * parent.State.Facts.Turn + move.Source).Apply(move), parent.First ?? move);
            line.Value -= depth * .01;
        }
        else line = base.Follow(parent, move, depth);
        if (deck.AverageGain(parent.State, move, Value) is double gain) line.Value += gain - (Value(line.State) - Value(parent.State));
        return line;
    }
    private double Value(FairBotState state) => Judge(state, null).Value;
    protected override Line Judge(FairBotState state, BotAction first)
    {
        var line = base.Judge(state, first);
        if (!state.IsTerminal && PowerId(state) != PowerId(root)) line.Value += PowerGain(state);
        return line;
    }
    // Also after a draw of unknown cards the turn can be ended.
    protected override Leaf AfterTurn(FairBotState state)
    {
        if (state.IsTerminal || state.HasPendingChoice || state.CanExpand) return base.AfterTurn(state);
        try { return EndTurn(state); } catch (Exception e) when (!(e is OutOfMemoryException)) { return new Leaf(state); }
    }
    protected override double Worth(Leaf leaf) => Worth(leaf, false);
    private double Worth(Leaf leaf, bool answered) => evaluator.Worth(leaf.Facts, effects.Deaths(leaf), effects.Turns(leaf, answered));

    // ---- a new hero power is worth, for the rounds the evaluator counts, what one use of it brings now above one use of the old one
    private static string PowerId(FairBotState state) => state.Facts.Own.HeroPower.CardId;
    private double PowerGain(FairBotState state)
    {
        if (!powers.TryGetValue(PowerId(state), out double use)) powers[PowerId(state)] = use = OneUse(state);
        if (!powers.TryGetValue(PowerId(root), out double before)) powers[PowerId(root)] = before = OneUse(root);
        return RecurringValue.Horizon * (use - before);
    }
    private double OneUse(FairBotState state)
    {
        try
        {
            var game = Position.Game(state).CloneExact(); var me = Position.Me(state, game);
            me.UsedMana = 0; me.Hero.HeroPower.IsExhausted = false;
            var fresh = Position.With(state, game); double unused = Worth(AfterTurn(fresh));
            return MoveOrder.Of(fresh).Where(a => a.Type == PlayerTaskType.HERO_POWER).Select(a => Worth(AfterTurn(Play(fresh, a)))).Append(unused).Max() - unused;
        }
        catch (Exception e) when (!(e is OutOfMemoryException)) { return 0; }
    }

    // ---- the answer of the enemy board
    protected override void Remember(List<Line> lines, Line line)
    {
        lines.Add(line);
        if (lines.Count < Remembered) return;
        var few = BestOfEachHand(lines, Finalists + 1).Union(BestBoards(lines).Take(Finalists + 1)).OrderByDescending(l => l.Value).ToList();
        lines.Clear(); lines.AddRange(few);
    }
    // Every board once, best line first.
    private static List<Line> BestBoards(List<Line> lines) => lines.OrderByDescending(l => l.Value).GroupBy(l => l.Board).Select(g => g.First()).ToList();
    // Of every set of cards still in hand the best line, so that holding a card or playing another one is always among them.
    private static IEnumerable<Line> BestOfEachHand(List<Line> lines, int count) => BestBoards(lines)
        .GroupBy(l => string.Join(",", l.End.Facts.Own.Hand.Where(c => !c.Unknown).Select(c => c.EntityId))).Select(g => g.First()).Take(count);

    protected override Line Reconsider(Line stop, List<Line> lines, Line best)
    {
        lines.RemoveAll(l => l.Board == stop.Board);
        var finalists = BestOfEachHand(lines, (Finalists + 1) / 2).ToList();
        finalists.AddRange(BestBoards(lines).Take(Finalists).Except(finalists).Take(Finalists - finalists.Count).ToArray());
        // A line without an answer gets the harm that stopping now would get.
        double answered = stop.Value + (Answer(stop) ?? 0), harm = answered - stop.Value;
        if (harm < Lost) harm = 0;
        var choice = new Line { First = stop.First, Value = answered };
        foreach (var line in finalists)
        {
            double value = line.Value + (Answer(line) ?? harm);
            if (value > choice.Value) choice = new Line { First = line.First, Value = value };
        }
        return choice;
    }
    // What the answer changes for us; null if there is none.
    private double? Answer(Line line)
    {
        if (line.End.IsTerminal) return 0;
        if (!answers.TryGetValue(line.Board, out var change))
        {
            var outcomes = EnemyAnswer.To(line.End, evaluator, Shortcuts);
            answers[line.Board] = change = outcomes == null ? (double?)null : outcomes.All(o => o.State.IsTerminal && !IsWon(o.State)) ? -1000000
                : outcomes.Average(o => o.State.IsTerminal ? IsWon(o.State) ? LuckyWin : -LuckyWin : Worth(new Leaf(o.State), true) + o.Paid - line.Worth);
        }
        return change;
    }
    private static bool IsWon(FairBotState state) => state.Facts.Own.PlayState == SabberStoneCore.Enums.PlayState.WON;
}
