using System;
using System.Collections.Generic;
using System.Linq;
using SabberStoneCore.Enums;
using SabberStoneCore.Model;
using SabberStoneCore.Model.Entities;

// What death and turn effects do on the board as it stands. The evaluator's tables hold one average per card; here the effect is played out in a copy of the game,
// once with and once without it, and the difference in the evaluation is its value. An effect that cannot be played out keeps the average.
internal sealed class LiveEffects
{
    private const int Rolls = 8;
    // Chance that a minion is still there after the other side's next turn, counted in games of this bot: when the attackers in play can kill it, and when not.
    private const double Lives = .81, LivesUnderAttack = .41;
    // The rounds the evaluator counts, as a chance per round.
    private const double NextRound = RecurringValue.Horizon / (1 + RecurringValue.Horizon);
    private readonly DeckPlanEvaluator evaluator;
    private readonly Dictionary<string, Dictionary<int, double>> deaths = new Dictionary<string, Dictionary<int, double>>(), turns = new Dictionary<string, Dictionary<int, double>>();
    private int turn = -1;

    internal LiveEffects(DeckPlanEvaluator evaluator) { this.evaluator = evaluator; }

    // For a pilot that must not change what this one remembers.
    internal LiveEffects Copy()
    {
        var copy = new LiveEffects(evaluator) { turn = turn };
        foreach (var pair in deaths) copy.deaths.Add(pair.Key, pair.Value);
        foreach (var pair in turns) copy.turns.Add(pair.Key, pair.Value);
        return copy;
    }

    // The same boards come back in every decision of one turn. Values of death effects also depend on what was played before a decision.
    internal void NewDecision(int now)
    {
        deaths.Clear();
        if (turn != now) { turns.Clear(); turn = now; }
    }

    // By entity id, for the owner of the minion: it dies with its effect, and dies silenced.
    internal IReadOnlyDictionary<int, double> Deaths(Leaf leaf)
    {
        var f = leaf.Facts;
        var bodies = f.Own.Board.Concat(f.Opponent.Board).Where(c => !c.Untouchable && DeckPlanEvaluator.DependsOnBoard(c.Death)).ToArray();
        if (bodies.Length == 0 || leaf.IsTerminal) return null;
        string key = BoardKey.ForDeaths(f);
        if (deaths.TryGetValue(key, out var found)) return found;
        found = new Dictionary<int, double>(); var state = leaf.State;
        foreach (var c in bodies)
            try
            {
                int rolls = DeckPlanEvaluator.RollsDice(c.Death) ? Rolls : 1; double sum = 0;
                for (int roll = 0; roll < rolls; roll++) sum += AfterDeath(state, c.EntityId, true, roll);
                found[c.EntityId] = (sum / rolls - AfterDeath(state, c.EntityId, false, 0)) * (f.Own.Board.Contains(c) ? 1 : -1);
            }
            catch (Exception e) when (!(e is OutOfMemoryException)) { }
        return deaths[key] = found;
    }
    private double AfterDeath(FairBotState state, int id, bool effect, int roll)
    {
        var game = GameOf(state, roll); var minion = (Minion)game.IdEntityDic[id];
        if (!effect) minion.Silence();
        minion.ToBeDestroyed = true; game.DeathProcessingAndAuraUpdate();
        return evaluator.EffectState(Position.Look(state, game), null);
    }
    private static Game GameOf(FairBotState state, int roll) { var game = Position.Game(state).CloneExact(); game.SetRandomSeed(1000 + roll); return game; }

    // By entity id, for this bot: two coming rounds are played out with only this effect working and with none. The first counts if the minion lives to see it, the second
    // stands for all later ones. answered: the enemy has already attacked in this position.
    internal IReadOnlyDictionary<int, double> Turns(Leaf leaf, bool answered)
    {
        if (leaf.IsTerminal || leaf.HasPendingChoice) return null;
        var f = leaf.Facts;
        var sources = f.Own.Board.Concat(f.Opponent.Board).Where(evaluator.Recurs).ToArray();
        if (sources.Length == 0) return null;
        string key = BoardKey.ForTurns(f, answered);
        if (turns.TryGetValue(key, out var found)) return found;
        found = new Dictionary<int, double>();
        var trial = new TurnTrial(this, leaf.State, sources);
        try
        {
            var quiet = trial.Play(null, 0);
            foreach (var c in sources)
                try { found[c.EntityId] = trial.Value(c, quiet) * SeesNextRound(c, f, answered); }
                catch (Exception e) when (!(e is OutOfMemoryException)) { }
        }
        catch (Exception e) when (!(e is OutOfMemoryException)) { }
        return turns[key] = found;
    }
    private static double SeesNextRound(FairCard c, FairFacts f, bool answered)
    {
        if (f.Own.Board.Contains(c)) return answered ? Lives : Survives(c, f.Own, f.Opponent);
        // The turn of its owner is running: its end comes before we can answer.
        return f.CurrentPlayerId != f.Own.PlayerId && CardMeasure.WorksAtTurnEnd(c.CardId) ? 1 : Survives(c, f.Opponent, f.Own);
    }
    private static double Survives(FairCard c, FairPlayer owner, FairPlayer other) => CanBeKilled(c, owner, other) ? LivesUnderAttack : Lives;
    // Can the ready attackers of the other side bring this minion down in one turn? Taunts in front are fought first.
    private static bool CanBeKilled(FairCard c, FairPlayer owner, FairPlayer other)
    {
        if (c.Immune || c.Stealth || c.Untouchable) return false;
        var hits = other.Board.Where(a => a.Attack > 0 && !a.CantAttack && !a.Untouchable && !a.Frozen).SelectMany(a => Enumerable.Repeat(a.Attack, a.AttackLimit)).ToList();
        if (other.Weapon != null && other.Weapon.Attack > 0 && !other.Hero.Frozen) hits.Add(other.Weapon.Attack);
        int inFront = c.Taunt ? 0 : owner.Board.Where(t => t.EntityId != c.EntityId && t.Taunt && !t.Stealth).Sum(t => t.Health);
        return hits.Count > 0 && hits.Sum(h => (long)h) - inFront - (c.DivineShield ? hits.Min() : 0) >= c.Health;
    }

    private readonly record struct Rounds(double First, double Second, bool Stays, bool Once);

    // The coming rounds of one position.
    private sealed class TurnTrial
    {
        private readonly LiveEffects effects;
        private readonly FairBotState state;
        private readonly FairCard[] sources;
        // While the rounds are played out the effect itself has no price; the others keep the table's price of this board, so that killing such a minion still costs it.
        private readonly Dictionary<int, double> table;
        private readonly HashSet<int> known;

        internal TurnTrial(LiveEffects effects, FairBotState state, FairCard[] sources)
        {
            this.effects = effects; this.state = state; this.sources = sources; var f = state.Facts;
            table = sources.ToDictionary(c => c.EntityId, c => effects.evaluator.TablePrice(c, f, f.Own.Board.Contains(c)));
            known = new HashSet<int>(f.Own.Hand.Concat(f.Own.Board).Concat(f.Opponent.Hand).Concat(f.Opponent.Board).Select(c => c.EntityId));
        }

        internal double Value(FairCard c, Rounds quiet)
        {
            int rolls = CardMeasure.RollsDice(c.CardId) ? Rolls : 1; double sum = 0, price = table[c.EntityId];
            for (int roll = 0; roll < rolls; roll++)
            {
                var live = Play(c, roll); double first = live.First - (quiet.First - price);
                sum += first + (live.Stays ? (live.Once && !quiet.Once ? NextRound : RecurringValue.Horizon) * (live.Second - (quiet.Second - price) - first) : 0);
            }
            return sum / rolls;
        }

        // working: the one minion whose turn effect works; null: none works.
        internal Rounds Play(FairCard working, int roll)
        {
            int id = working?.EntityId ?? -1; var game = GameOf(state, roll);
            var prices = new Dictionary<int, double>(table); if (working != null) prices[id] = 0;
            foreach (var c in sources.Where(c => c.EntityId != id)) { var minion = (Minion)game.IdEntityDic[c.EntityId]; minion.ActivatedTrigger?.Remove(); minion.ActivatedTrigger = null; }
            CardMeasure.PlayRound(game);
            double first = Price(game, prices); int alive = Alive(game);
            bool stays = game.Player1.BoardZone.Concat(game.Player2.BoardZone).Any(m => m.Id == id);
            if (game.State == State.COMPLETE) return new Rounds(first, first, stays, true);
            CardMeasure.PlayRound(game);
            // What dies in the second round, a minion or a hero, dies once: it does not count for all rounds after it.
            return new Rounds(first, Price(game, prices), stays, game.State == State.COMPLETE || Alive(game) < alive);
        }
        private int Alive(Game game) => game.Player1.BoardZone.Concat(game.Player2.BoardZone).Count(m => known.Contains(m.Id));
        private double Price(Game game, Dictionary<int, double> prices)
        {
            var f = Position.Look(state, game);
            return effects.evaluator.EffectState(f, prices) + NewCards(f.Own) - NewCards(f.Opponent);
        }
        private double NewCards(FairPlayer p) => p.Hand.Where(c => !c.Unknown && !known.Contains(c.EntityId)).Sum(effects.evaluator.UnseenInstead);
    }
}
