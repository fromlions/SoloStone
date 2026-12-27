using System;
using System.Collections.Generic;
using System.Linq;
using SabberStoneCore.Enums;
using SabberStoneCore.Model;

// The evaluation the strong rating player uses: Evaluate, with corrections added on top of it.
// - What death and turn effects do on the board as it stands (LiveEffects) replaces the average of the tables.
// - A weapon swings once a turn, and may do more for the minions played with it than its swings.
// - The hand of the opponent has no price: a card drawn there is no fault of this move. A held minion is worth no more than an unknown card.
// - Minions that make cards cheaper are priced as mana.
public sealed partial class DeckPlanEvaluator
{
    // Every later turn of a weapon counts this much of the one before.
    private const double LaterSwing = .8;
    private const double UnknownCardPrice = 5.5;
    private double manaPrice;
    // What one mana is worth on the board.
    internal double ManaPrice => manaPrice;

    // The shipped evaluator with all its parts on, and four prices that won more games between drafted decks.
    internal static DeckPlanEvaluator ForRatings(NpcDeckEntry deck)
    {
        var prices = new BrainOptions(scales: new Dictionary<string, double> { ["hand"] = .8, ["enemyLife"] = .8, ["boardAttack"] = 1, ["boardHealth"] = 1.25 });
        var parts = new AiFixes();
        var evaluator = new DeckPlanEvaluator(AutoDeckPlan.Derive(deck), prices) { RecurringValue = true, ZeroDoomed = true, DeathFixes = parts, TriggerFixes = parts, OwnDeckValue = true };
        evaluator.manaPrice = evaluator.PriceOfMana(RatingPool.ClassCards(LocalDecks.HeroClass(deck.Hero)));
        return evaluator;
    }

    // A position at the end of a turn. The effects are values by entity id: deaths for the owner of the minion, turns for this bot.
    internal double Worth(FairFacts f, IReadOnlyDictionary<int, double> deaths, IReadOnlyDictionary<int, double> turns)
    {
        double value = BoardWorth(f, deaths, turns);
        if (Over(f)) return value;
        return value - HandAboveUnknown(f.Own) + manaPrice * global::RecurringValue.Horizon * (Savings(f.Own) - Savings(f.Opponent));
    }
    // The same without what a fight cannot change: enough to compare the answers of the enemy board.
    internal double BoardWorth(FairFacts f, IReadOnlyDictionary<int, double> deaths = null, IReadOnlyDictionary<int, double> turns = null)
    {
        double value = Evaluate(f);
        if (Over(f)) return value + f.Own.Secrets.Count;
        value += WeaponAbove(f.Own.Weapon, f.Opponent.Board, f.Own.Board, W.EnemyLife * k.EnemyLife * Aggression(f.Turn, int.MaxValue, int.MaxValue))
            - WeaponAbove(f.Opponent.Weapon, f.Own.Board, f.Opponent.Board, W.OwnLife * k.OwnLife) + HandWorth(f.Own.Hand) - Hand(f.Own.Hand);
        if (deaths != null) value += PendingDeaths(f, deaths) - PendingDeaths(f, null);
        if (turns != null) value += TurnsAboveTable(f, turns);
        return value + f.Own.Secrets.Count - HandWorth(f.Opponent.Hand);
    }
    private static bool Over(FairFacts f) => f.Own.PlayState != PlayState.PLAYING || f.Opponent.PlayState != PlayState.PLAYING;

    // The parts of the evaluation an effect in play can change. The threat of the enemy attackers stays out: what killed the body has spent its attack.
    internal double EffectState(FairFacts f, IReadOnlyDictionary<int, double> turns)
    {
        var own = f.Own; var enemy = f.Opponent; double ownDraws = DrawCapacity(own), enemyDraws = DrawCapacity(enemy);
        long life = Life(own), enemyLife = Life(enemy);
        double value = W.OwnLife * k.OwnLife * LifeUtility(own.EffectiveLife, f.Turn, true) - W.EnemyLife * k.EnemyLife * LifeUtility(enemy.EffectiveLife, f.Turn, false)
            + BoardTotal(own, enemy, ref ownDraws, ref enemyDraws, true) * k.OwnBoard - BoardTotal(enemy, own, ref enemyDraws, ref ownDraws, false) * k.EnemyBoard
            + HandWorth(own.Hand) - HandWorth(enemy.Hand);
        value += RecurringTerm(own, enemy, f.Turn, life, enemyLife) + (turns == null ? 0 : TurnsAboveTable(f, turns)) + TriggerTerm(own, enemy);
        // A dead hero costs what certain death costs in the evaluation.
        return value - (life <= 0 ? 200 * k.Threat : 0) + (enemyLife <= 0 ? 200 * k.Threat : 0);
    }
    private static long Life(FairPlayer p) => (long)p.Hero.Health + p.Hero.Armor;

    // Does the evaluation count future rounds of this minion?
    internal bool Recurs(FairCard c) => global::RecurringValue.Eligible(c) && !(ZeroDoomed && c.Doomed);
    // What the evaluation counts for them, in the frame of this bot.
    internal double TablePrice(FairCard c, FairFacts f, bool own) => global::RecurringValue.Horizon
        * RecurringPrice(global::RecurringValue.For(c, (own ? f.Own : f.Opponent).Board), own, f.Turn, Life(f.Own), Life(f.Opponent));
    private double TurnsAboveTable(FairFacts f, IReadOnlyDictionary<int, double> turns)
    {
        double value = 0;
        foreach (bool own in new[] { true, false })
            foreach (var c in (own ? f.Own : f.Opponent).Board)
                if (turns.TryGetValue(c.EntityId, out double now)) value += now - (Recurs(c) ? TablePrice(c, f, own) : 0);
        return value;
    }

    // Decided from the measured table: the effect takes from minions that are already there, changes them, or could not be measured.
    internal static bool DependsOnBoard(FairDeathMeasure death)
    {
        if (death == null) return false;
        var d = death.Now;
        return d.EnemyBodies < 0 || d.EnemyAttack < 0 || d.EnemyHealth < 0 || d.Bodies < 0 || d.Attack < 0 || d.Health < 0 || d.Bodies == 0 && (d.Attack != 0 || d.Health != 0) || d.Other != 0;
    }
    // A random effect shows as a broken average over the measured seeds.
    internal static bool RollsDice(FairDeathMeasure death) => death != null && death.Now.Fields().Any(v => v != Math.Floor(v));

    // Death effects still to come on both boards, from the table where there is no live value.
    private double PendingDeaths(FairFacts f, IReadOnlyDictionary<int, double> live)
    {
        double ownDraws = DrawCapacity(f.Own), enemyDraws = DrawCapacity(f.Opponent);
        return PendingDeaths(f.Own, f.Opponent, live, ref ownDraws, ref enemyDraws, true) * k.OwnBoard - PendingDeaths(f.Opponent, f.Own, live, ref enemyDraws, ref ownDraws, false) * k.EnemyBoard;
    }
    private double PendingDeaths(FairPlayer owner, FairPlayer enemy, IReadOnlyDictionary<int, double> live, ref double ownDraws, ref double enemyDraws, bool own)
    {
        double value = 0; int slots = Math.Max(0, 8 - owner.Board.Count - owner.Locations.Count);
        foreach (var c in owner.Board)
        {
            if (c.Death == null || c.Untouchable) continue;
            double pressure = KillPressure(c, enemy);
            // Pressure means a death only if the attacker wants one: a death that hurts the attacker's own board is not wanted, so a real gain earns no credit for it.
            if (live != null && live.TryGetValue(c.EntityId, out double now)) value += PendingCredit(c, now, now > 0 ? 0 : pressure);
            else
            {
                double payoff = Measured(c.Death, slots, enemy.Board.Count, ref ownDraws, ref enemyDraws, own);
                value += c.Death.Now.Other + c.Death.Later.Other;
                value += PendingCredit(c, payoff, pressure);
            }
        }
        return Saturate(value) * k.Deathrattle;
    }
    // How near the strongest attacker is to killing this minion, 0 to 1.
    private double KillPressure(FairCard c, FairPlayer enemy)
    {
        if (c.Immune || c.Stealth || ZeroDoomed && c.Doomed) return 0;
        int attack = enemy.Board.Where(a => !a.CantAttack && !a.Untouchable && !a.Frozen).Select(a => a.Attack).Append(0).Max();
        return Math.Min(1, attack / (double)Math.Max(1, (long)c.Health + (c.DivineShield ? attack : 0)));
    }

    private double WeaponAbove(FairCard weapon, IReadOnlyList<FairCard> targets, IReadOnlyList<FairCard> friendly, double faceValue) =>
        weapon == null ? 0 : WeaponWorth(weapon, targets, friendly, faceValue) - Weapon(weapon, targets, friendly, faceValue);
    // Weapon counts every swing for half of the one before. A charge goes to a swing or to the effect of the weapon, never to both.
    private double WeaponWorth(FairCard weapon, IReadOnlyList<FairCard> targets, IReadOnlyList<FairCard> friendly, double faceValue)
    {
        if (weapon.Durability <= 0) return 0;
        double oneSwing = Weapon(weapon, targets, friendly, faceValue) / (2 * (1 - Math.Pow(.5, weapon.Durability)));
        return Math.Max(PlayedWith(weapon) * k.Weapon, oneSwing * Swings(weapon));
    }
    private static double Swings(FairCard weapon)
    {
        int perTurn = Tag(weapon, GameTag.MEGA_WINDFURY) > 0 ? 4 : Tag(weapon, GameTag.WINDFURY) > 0 ? 2 : 1; double sum = 0, weight = 1;
        for (int left = weapon.Durability; left > 0; left -= perTurn, weight *= LaterSwing) sum += Math.Min(left, perTurn) * weight;
        return sum;
    }
    // One minion a turn is played with the weapon in hand.
    private double PlayedWith(FairCard weapon)
    {
        var play = CardMeasure.WithWeapon(weapon.CardId); double sum = 0, weight = 1;
        if (play.Charges <= 0) return 0;
        for (int left = weapon.Durability; left > 0; left -= play.Charges, weight *= LaterSwing) sum += weight;
        return sum * (play.Attack * W.BoardAttack * k.BoardAttack + play.Health * W.BoardHealth * k.BoardHealth);
    }

    private double HandWorth(IReadOnlyList<FairCard> hand) => hand.Sum(c => c.Unknown ? UnknownCardPrice * k.UnknownCard : HeldWorth(c)) * k.Hand;
    private double HeldWorth(FairCard c) => c.Type == CardType.WEAPON && c.Attack > 0
        ? Math.Min(HeldByCost(c), .75 * WeaponWorth(c, Array.Empty<FairCard>(), Array.Empty<FairCard>(), W.EnemyLife * k.EnemyLife)) : HandCard(c);
    private double HeldByCost(FairCard c) => 2 + Math.Min(8, Math.Max(c.Cost, Cards.FromId(c.CardId).Cost)) * W.Hand;
    // A card made by an effect that is tried out is an unknown card, whatever that one try made of it. This is the difference in price.
    internal double UnseenInstead(FairCard c) => (UnknownCardPrice * k.UnknownCard - HeldWorth(c)) * k.Hand;
    private double HandAboveUnknown(FairPlayer p) => k.Hand * p.Hand.Where(c => !c.Unknown && c.Type == CardType.MINION).Sum(c => Math.Max(0, HeldByCost(c) - UnknownCardPrice * k.UnknownCard));

    // What a minion of one mana more adds to the board above its price in hand: the slope over all minions of the class.
    private double PriceOfMana(Card[] pool)
    {
        var minions = pool.Where(c => c.Type == CardType.MINION).Select(c => (Cost: (double)c.Cost,
            Gain: 2 + c.ATK * W.BoardAttack + c.Health * W.BoardHealth + .6 * c.Cost - 2 - Math.Min(8, c.Cost) * W.Hand)).ToArray();
        double cost = minions.Average(m => m.Cost), gain = minions.Average(m => m.Gain);
        return Math.Max(0, minions.Sum(m => (m.Cost - cost) * (m.Gain - gain)) / minions.Sum(m => (m.Cost - cost) * (m.Cost - cost)));
    }
    // Mana a turn that the minions in play save this player on one average card.
    private static double Savings(FairPlayer p) => p.Board.Where(c => !c.Unknown && c.Type == CardType.MINION && Tag(c, GameTag.SILENCED) == 0).Sum(c => CardMeasure.Savings(c.CardId));
}
