using System;
using System.Collections.Generic;
using System.Linq;
using SabberStoneCore.Enums;
using SabberStoneCore.Model;
using SabberStoneCore.Model.Entities;
using SabberStoneCore.Tasks.PlayerTasks;

// Our turn is over and the enemy answers with what lies open: its ready minions, its weapon, and its hero power if that takes a target, at the price of the mana. Its hand is unknown and is
// not played. A small beam over the attacks on minions; every position is judged after all attackers that are left have hit our hero, so that taunts shield and a lethal answer is seen.
internal sealed class EnemyAnswer
{
    private const int Width = 2, Tries = 4, MaxAttacks = 8, Rolls = 4;
    private const double Won = 1000000;

    // The position after an answer, and what the enemy paid for the hero power.
    internal readonly record struct Outcome(FairBotState State, double Paid);
    private readonly record struct Blow(int Source, int Target);
    private readonly record struct Option(Blow Blow, double Rank, string Same);
    // The game is null when the last hits on our hero were added up (QuietHits) instead of played.
    private sealed class Fight
    {
        internal Game Game; internal FairFacts Facts; internal List<Blow> Line = new List<Blow>(); internal double Paid, Value;
    }

    private const int HeroPower = 0;
    private readonly FairBotState state;
    private readonly DeckPlanEvaluator evaluator;
    private readonly double powerPrice;
    private readonly int[] powerTargets;
    private readonly Fight start;
    private readonly bool ourSecrets, shortcuts;
    private Fight best;

    // The answer to a position at the end of our turn, on several rolls if it depends on dice. Null: there is none, or it could not be played out.
    internal static Outcome[] To(Leaf leaf, DeckPlanEvaluator evaluator, bool shortcuts)
    {
        if (leaf.IsTerminal || leaf.Facts.CurrentPlayerId == leaf.Facts.Own.PlayerId) return null;
        try { var answer = new EnemyAnswer(leaf.State, evaluator, shortcuts); answer.Search(); return answer.PlayOut(); }
        catch (Exception e) when (!(e is OutOfMemoryException)) { return null; }
    }

    private EnemyAnswer(FairBotState state, DeckPlanEvaluator evaluator, bool shortcuts)
    {
        this.state = state; this.evaluator = evaluator; this.shortcuts = shortcuts;
        var game = Position.Game(state).CloneExact(); var me = Me(game);
        // The enemy does not know our secrets: the answer is chosen without them, and then played with them.
        foreach (var secret in me.SecretZone.Where(c => c.IsSecret).ToArray())
        {
            ourSecrets = true; secret.ActivatedTrigger?.Remove(); secret.OngoingEffect?.Remove();
            me.SecretZone.Remove(secret); me.SetasideZone.Add(secret);
        }
        powerTargets = me.Opponent.Options().OfType<HeroPowerTask>().Where(t => t.Target != null).Select(t => t.Target.Id).ToArray();
        powerPrice = evaluator.ManaPrice * me.Opponent.Hero.HeroPower.Cost;
        start = new Fight { Game = game, Facts = Look(game) };
    }
    private Controller Me(Game game) => Position.Me(state, game);
    private FairFacts Look(Game game)
    {
        var facts = Position.Look(state, game);
        facts.OwnThreatBound = 0; // the attack that would be the threat has been made
        return facts;
    }

    private void Search()
    {
        Judge(start);
        var front = new List<Fight> { start }; var seen = new HashSet<string>();
        for (int depth = 0; depth < MaxAttacks && front.Count > 0 && best.Value > -.999 * Won; depth++)
        {
            var next = new List<Fight>();
            foreach (var parent in front)
                foreach (var option in Options(parent).GroupBy(o => o.Same).Select(g => g.First()).OrderByDescending(o => o.Rank).Take(Tries))
                {
                    var fight = new Fight { Game = parent.Game.CloneExact(), Paid = parent.Paid + (option.Blow.Source == HeroPower ? powerPrice : 0) };
                    if (!Strike(fight.Game, option.Blow)) continue;
                    fight.Facts = Look(fight.Game);
                    if (!seen.Add(BoardKey.Full(fight.Facts))) continue;
                    fight.Line.AddRange(parent.Line); fight.Line.Add(option.Blow);
                    Judge(fight);
                    if (fight.Game.State != State.COMPLETE) next.Add(fight);
                }
            front = next.OrderBy(f => f.Value).Take(Width).ToList();
        }
    }
    // The value after the attackers that are left have hit our hero. The enemy looks for the lowest.
    private void Judge(Fight fight)
    {
        var end = fight; var foe = Me(fight.Game).Opponent;
        if (fight.Game.State != State.COMPLETE && (foe.Hero.CanAttack || foe.BoardZone.Any(m => m.CanAttack)))
        {
            end = new Fight { Line = fight.Line.ToList(), Paid = fight.Paid }; int hero = Me(fight.Game).Hero.Id;
            if (shortcuts && QuietHits.On(Me(fight.Game), fight.Facts) is (FairFacts facts, List<int> attackers))
            {
                end.Facts = facts; end.Line.AddRange(attackers.Select(id => new Blow(id, hero)));
            }
            else { end.Game = fight.Game.CloneExact(); HitHero(end.Game, end.Line); end.Facts = Look(end.Game); }
        }
        fight.Value = end.Value = Worth(end) + fight.Paid;
        if (best == null || end.Value < best.Value) best = end;
    }
    private double Worth(Fight fight)
    {
        if (fight.Game == null) return fight.Facts.Own.EffectiveLife <= 0 ? -Won : evaluator.BoardWorth(fight.Facts);
        if (fight.Game.State != State.COMPLETE) return evaluator.BoardWorth(fight.Facts);
        var result = Me(fight.Game).PlayState;
        return result == PlayState.WON ? Won : result == PlayState.LOST ? -Won : -100;
    }

    private IEnumerable<Option> Options(Fight fight)
    {
        var foe = Me(fight.Game).Opponent; int ourHero = Me(fight.Game).Hero.Id;
        var bodies = fight.Facts.Own.Board.Concat(fight.Facts.Opponent.Board).ToDictionary(c => c.EntityId);
        // Two attacks are the same if attacker and target look the same; a minion with an effect is only equal to itself.
        string Kind(int id) => !bodies.TryGetValue(id, out var c) ? id.ToString()
            : c.CardId + "," + c.Attack + "," + c.Health + (c.Taunt ? "T" : "") + (c.DivineShield ? "D" : "") + (c.Frozen ? "F" : "")
            + (c.Triggers == null && c.Death == null ? "" : id.ToString());
        foreach (var attacker in foe.BoardZone.Where(m => m.CanAttack))
            foreach (var target in attacker.ValidAttackTargets)
                if (target is Minion && bodies.TryGetValue(target.Id, out var to) && bodies.TryGetValue(attacker.Id, out var by))
                    yield return new Option(new Blow(attacker.Id, target.Id), Loss(to, by.Attack) - Loss(by, to.Attack), Kind(attacker.Id) + ">" + Kind(target.Id));
        if (foe.Hero.CanAttack)
            foreach (var target in foe.Hero.ValidAttackTargets)
                if (target is Minion && bodies.TryGetValue(target.Id, out var to))
                    yield return new Option(new Blow(foe.Hero.Id, target.Id), Loss(to, foe.Hero.TotalAttackDamage) - to.Attack, "H>" + Kind(target.Id));
        if (foe.Hero.HeroPower.IsExhausted) yield break;
        foreach (int target in powerTargets)
        {
            // One point: damage to our side, healing for the other.
            double gain = !bodies.TryGetValue(target, out var to) ? target == ourHero ? 1 : 0
                : fight.Facts.Own.Board.Contains(to) ? Loss(to, 1) : to.Damage > 0 ? HealthPrice : 0;
            yield return new Option(new Blow(HeroPower, target), gain - powerPrice, "P>" + Kind(target));
        }
    }
    private double HealthPrice => evaluator.Plan.Weights.BoardHealth;
    // What a hit costs the owner of a minion.
    private double Loss(FairCard c, int damage) => damage <= 0 ? 0 : c.DivineShield ? evaluator.Plan.Weights.DivineShield
        : damage >= c.Health ? evaluator.FriendlyBoardCredit(c) : damage * HealthPrice;

    // False: this blow is not possible (any more).
    private bool Strike(Game game, Blow blow)
    {
        if (game.State == State.COMPLETE || !game.IdEntityDic.TryGetValue(blow.Target, out var target) || !(target is ICharacter to)) return false;
        var foe = Me(game).Opponent;
        if (blow.Source == HeroPower) return game.Process(HeroPowerTask.Any(foe, to));
        if (blow.Source == foe.Hero.Id) return foe.Hero.CanAttack && foe.Hero.IsValidAttackTarget(to) && game.Process(HeroAttackTask.Any(foe, to));
        return game.IdEntityDic.TryGetValue(blow.Source, out var source) && source is Minion attacker && attacker.Zone == foe.BoardZone && attacker.CanAttack && attacker.IsValidAttackTarget(to)
            && game.Process(MinionAttackTask.Any(foe, attacker, to));
    }
    // Twice, for minions that may attack twice.
    private void HitHero(Game game, List<Blow> line)
    {
        for (int again = 0; again < 2; again++)
        {
            var foe = Me(game).Opponent; int hero = Me(game).Hero.Id;
            foreach (int id in foe.BoardZone.Where(m => m.CanAttack).Select(m => m.Id).Concat(foe.Hero.CanAttack ? new[] { foe.Hero.Id } : Array.Empty<int>()).ToArray())
                if (Strike(game, new Blow(id, hero))) line.Add(new Blow(id, hero));
        }
    }

    // The best answer. It was chosen on one roll and without our secrets, so it is played again if there are dice or secrets.
    private Outcome[] PlayOut()
    {
        bool dice = state.Facts.Own.Board.Concat(state.Facts.Opponent.Board).Any(c => DeckPlanEvaluator.RollsDice(c.Death));
        if (!ourSecrets && !dice) return new[] { Ended(best.Game ?? Replay()) };
        return Enumerable.Range(0, dice ? Rolls : 1).Select(roll => {
            var game = Replay(dice ? 1000 + roll : (int?)null); HitHero(game, new List<Blow>());
            return Ended(game);
        }).ToArray();
    }
    private Game Replay(int? seed = null)
    {
        var game = Position.Game(state).CloneExact(); if (seed is int s) game.SetRandomSeed(s);
        foreach (var blow in best.Line) Strike(game, blow);
        return game;
    }
    private Outcome Ended(Game game)
    {
        if (game.State != State.COMPLETE)
        {
            // What was frozen has missed its attack and thaws at the end of the turn that was just answered.
            var foe = Me(game).Opponent;
            foreach (var minion in foe.BoardZone.Where(m => m.IsFrozen && m.NumAttacksThisTurn == 0)) minion.IsFrozen = false;
            if (foe.Hero.IsFrozen && foe.Hero.NumAttacksThisTurn == 0) foe.Hero.IsFrozen = false;
        }
        var after = Position.With(state, game); after.Facts.OwnThreatBound = 0;
        return new Outcome(after, best.Paid);
    }
}
