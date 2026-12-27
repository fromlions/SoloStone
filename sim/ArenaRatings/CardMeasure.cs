using System;
using System.Collections.Concurrent;
using System.Linq;
using SabberStoneCore.Enums;
using SabberStoneCore.Model;
using SabberStoneCore.Model.Entities;
using SabberStoneCore.Tasks.PlayerTasks;
using SabberStoneCore.Triggers;

// What a card does that its numbers do not show, tried out in a small game (RecurringValue.Template) once per card. No card is known by name.
internal static class CardMeasure
{
    internal readonly record struct WeaponPlay(double Attack, double Health, int Charges);

    private static readonly ConcurrentDictionary<string, double> savings = new ConcurrentDictionary<string, double>(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, WeaponPlay> weaponPlays = new ConcurrentDictionary<string, WeaponPlay>(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, bool> dice = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal),
        turnEnds = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal), searchers = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal),
        deckReaders = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);

    // Mana a minion in play saves its owner on an average card, minus what it saves the other player.
    internal static double Savings(string id) => savings.GetOrAdd(id, MeasureSavings);
    // What a weapon adds to a minion its owner plays, and the charges that costs.
    internal static WeaponPlay WithWeapon(string id) => weaponPlays.GetOrAdd(id, MeasureWeaponPlay);
    // Does the turn effect of this minion roll dice?
    internal static bool RollsDice(string id) => dice.GetOrAdd(id, MeasureDice);
    // Does the turn effect of this minion work at the end of a turn?
    internal static bool WorksAtTurnEnd(string id) => turnEnds.GetOrAdd(id, _ => AtTurnEnd(Cards.FromId(id).Power?.Trigger));
    // Does this card search its owner's deck for a kind of card, or make the card it draws cheaper? A masked deck hides both.
    internal static bool SearchesDeck(string id) => searchers.GetOrAdd(id, MeasureSearch);
    // Does the text make use of what lies in a deck, or of the cost of a drawn card?
    internal static bool ReadsDeck(string id) => deckReaders.GetOrAdd(id, _ => {
        string text = (Cards.FromId(id).Text ?? "").ToLowerInvariant();
        return text.Contains("deck") || text.Contains("draw") && text.Contains("cost");
    });

    // The turn of the player to move and the next one.
    internal static void PlayRound(Game game)
    {
        for (int i = 0; i < 2 && game.State != State.COMPLETE; i++)
            if (!game.Process(EndTurnTask.Any(game.CurrentPlayer))) throw new InvalidOperationException("Round rejected.");
    }

    private static double MeasureSavings(string id)
    {
        if (Cards.FromId(id).Power?.Aura == null) return 0;
        try
        {
            // One card in four of a class with many spells and one with many weapons.
            return RatingPool.ClassCards(CardClass.MAGE).Concat(RatingPool.ClassCards(CardClass.WARRIOR)).Where((_, i) => i % 4 == 0)
                .Select(card => Saved(id, card, false) - Saved(id, card, true)).ToArray().Average();
        }
        catch (Exception e) when (!(e is OutOfMemoryException)) { return 0; }
    }
    private static double Saved(string minion, Card held, bool byEnemy)
    {
        double Cost(bool inPlay)
        {
            var game = RecurringValue.Template().CloneExact();
            if (inPlay) { Entity.FromCard(game.Player1, Cards.FromId(minion), zone: game.Player1.BoardZone); game.DeathProcessingAndAuraUpdate(); }
            var holder = byEnemy ? game.Player2 : game.Player1;
            var card = Entity.FromCard(holder, held, zone: holder.HandZone);
            game.DeathProcessingAndAuraUpdate();
            return card.Cost;
        }
        return Cost(false) - Cost(true);
    }

    private static WeaponPlay MeasureWeaponPlay(string id)
    {
        if (Cards.FromId(id).Power?.Trigger == null) return default;
        try
        {
            var game = RecurringValue.Template().CloneExact(); var player = game.Player1;
            if (!PlayFromHand(game, id)) return default;
            player.UsedMana = 0; int charges = player.Hero.Weapon.Durability;
            if (!PlayFromHand(game, RatingPool.PlainMinions[0])) return default;
            var minion = player.BoardZone.Last();
            return new WeaponPlay(minion.AttackDamage - minion.Card.ATK, minion.Health - minion.Card.Health, charges - (player.Hero.Weapon?.Durability ?? 0));
        }
        catch (Exception e) when (!(e is OutOfMemoryException)) { return default; }
    }
    private static bool PlayFromHand(Game game, string id) =>
        game.Process(PlayCardTask.Any(game.Player1, Entity.FromCard(game.Player1, Cards.FromId(id), zone: game.Player1.HandZone)));

    // One round on a busy board with eight seeds: any difference is a roll.
    private static bool MeasureDice(string id)
    {
        try { return Enumerable.Range(0, 8).Select(seed => AfterRound(id, seed)).Distinct().Skip(1).Any(); }
        catch (Exception e) when (!(e is OutOfMemoryException)) { return true; }
    }
    private static string AfterRound(string id, int seed)
    {
        var game = RecurringValue.Template().CloneExact(); var players = new[] { game.Player1, game.Player2 };
        foreach (var player in players)
            foreach (string peer in RatingPool.PlainMinions)
            {
                ((Minion)Entity.FromCard(player, Cards.FromId(peer), zone: player.BoardZone)).Damage = 1;
                Entity.FromCard(player, Cards.FromId(peer), zone: player.HandZone);
            }
        Entity.FromCard(game.Player1, Cards.FromId(id), zone: game.Player1.BoardZone);
        game.SummonedMinions.Clear(); game.SetRandomSeed(1000 + seed);
        PlayRound(game);
        return string.Join("/", players.Select(p => p.Hero.Health + ":" + p.HandZone.Count + ":" + string.Join(",", p.BoardZone.Select(m => m.Card.Id + m.AttackDamage + "." + m.Health))));
    }
    private static bool AtTurnEnd(Trigger trigger) => trigger is MultiTrigger many ? many.Any(AtTurnEnd) : trigger?.Type == TriggerType.TURN_END;

    private static bool MeasureSearch(string id)
    {
        if (Cards.FromId(id).Type == CardType.WEAPON) return false;
        try
        {
            var plain = DrawFrom(id, RatingPool.PlainMinion); var every = DrawFrom(id, RatingPool.EveryKind);
            return plain.Cards < every.Cards || plain.Cheaper || every.Cheaper;
        }
        catch (Exception e) when (!(e is OutOfMemoryException)) { return false; }
    }
    // The cards a play brings to hand from a deck of four copies of each of these.
    private static (int Cards, bool Cheaper) DrawFrom(string id, string[] deck)
    {
        var game = RecurringValue.Template().CloneExact(); var player = game.Player1;
        foreach (var card in player.DeckZone.ToArray()) player.DeckZone.Remove(card);
        foreach (string held in deck) for (int i = 0; i < 4; i++) player.DeckZone.Add(Entity.FromCard(player, Cards.FromId(held)));
        var played = Entity.FromCard(player, Cards.FromId(id), zone: player.HandZone); int before = player.HandZone.Count;
        if (!game.Process(PlayCardTask.Any(player, played))) return (0, false);
        return (player.HandZone.Count - before + 1, player.HandZone.Any(c => c.Cost < c.Card.Cost));
    }
}
