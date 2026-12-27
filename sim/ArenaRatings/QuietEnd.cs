using System;
using System.Linq;
using SabberStoneCore.Actions;
using SabberStoneCore.Enums;
using SabberStoneCore.Model;
using SabberStoneCore.Model.Entities;
using static FactsCopy;

// The end of our turn when nothing in the game reacts to it. The other side gets a mana crystal and a card nobody knows, and its attackers are ready: that follows from the facts before
// it, so the engine does not have to copy the game and walk through the turn. These are rules of the engine written a second time; SpeedCheck compares them with the engine.
internal static class QuietEnd
{
    // All that can listen to the end of a turn, the start of the next one and its draw.
    private static readonly string[] Listeners = { nameof(TriggerManager.EndTurnTrigger), nameof(TriggerManager.TurnStartTrigger), nameof(TriggerManager.DrawTrigger),
        nameof(TriggerManager.ZoneTrigger), nameof(TriggerManager.DiscardTrigger) };
    private const int MostMana = 10;

    internal static bool Is(FairBotState state)
    {
        var game = Position.Game(state);
        if (state.RewindKeep != null || Position.HasQuestRewards(state) || game.State != State.RUNNING) return false;
        var me = Position.Me(state, game); var foe = me.Opponent;
        return game.CurrentPlayer == me && NothingWaits(game) && NothingExpires(game) && !Listened(game, Listeners) && FoeIsNext(game, me, foe) && DrawsUnknownCard(foe)
            && Steady(me) && Steady(foe) && !me.Hero.IsFrozen && !me.BoardZone.Any(m => m.IsFrozen); // our side would thaw
    }
    internal static bool Listened(Game game, string[] listeners) => listeners.Any(name => game.TriggerManager.Events.GetSubscriptions(name).Count != 0);
    private static bool NothingWaits(Game game) => game.TaskQueue.IsEmpty && !game.Resolution.HasSuspendedEffect && game.Player1.Choice == null && game.Player2.Choice == null
        && game.DeadMinions.Count == 0 && game.SummonedMinions.Count == 0 && game.DeadBoardObjects.Count == 0;
    private static bool NothingExpires(Game game) => game.OneTurnEffects.Count == 0 && game.OneTurnEffectEnchantments.Count == 0 && game.GhostlyCards.Count == 0
        && game.RushMinions.Count == 0 && !CostRules.HasTurnExpiry(game, game.Turn);
    private static bool FoeIsNext(Game game, Controller me, Controller foe) => game.Turn < Game.MaxTurns && me.NumTurnsLeft <= 1 && !foe.TemporusFlag && !TurnQueueRules.Active(game);
    private static bool DrawsUnknownCard(Controller foe) => foe[GameTag.MAXRESOURCES] == MostMana && foe.HandZone.Count < Controller.MaxHandSize
        && foe.DeckZone.Count > 0 && foe.DeckZone.All(c => c is Unknown);
    // Nobody is about to die, to wake up or to be used up.
    private static bool Steady(Controller player) => !player.Hero.ToBeDestroyed && player.Hero.Health > 0 && !player.BoardZone.HasLocations
        && !player.BoardZone.Any(m => m.ToBeDestroyed || m.Health <= 0 || m.IsDormant);

    // The facts after the end of a turn that is quiet.
    internal static FairFacts After(FairBotState state)
    {
        var before = state.Facts; var next = Copy(before);
        Turn(next) = before.Turn + 1; CurrentPlayerId(next) = before.Opponent.PlayerId; DamagedThisTurn(next) = 0;
        next.OwnThreatBound = next.OpponentThreatBound = null;
        Own(next) = Leaving(before.Own);
        Opponent(next) = Coming(before.Opponent, new FairCard(Position.Me(state, Position.Game(state)).Opponent.DeckZone.TopCard));
        return next;
    }
    // A weapon counts in the attack of its hero during the own turn only.
    private static FairPlayer Leaving(FairPlayer player)
    {
        var next = Copy(player);
        Hero(next) = Rested(player.Hero, player.Hero.Exhausted, player.Hero.Attack - (player.Weapon?.Attack ?? 0));
        if (player.Weapon != null) Weapon(next) = Rested(player.Weapon, true, player.Weapon.Attack);
        Board(next) = Each(player.Board, c => Rested(c, c.Exhausted, c.Attack));
        Secrets(next) = Each(player.Secrets, c => Rested(c, false, c.Attack));
        return next;
    }
    private static FairPlayer Coming(FairPlayer player, FairCard drawn)
    {
        var next = Copy(player);
        BaseMana(next) = Math.Min(MostMana, player.BaseMana + 1); OverloadLocked(next) = player.OverloadOwed; OverloadOwed(next) = 0;
        Mana(next) = next.BaseMana - next.OverloadLocked; ComboActive(next) = false;
        Hero(next) = Rested(player.Hero, false, player.Hero.Attack + (player.Weapon?.Attack ?? 0)); HeroPower(next) = Rested(player.HeroPower, false, player.HeroPower.Attack);
        if (player.Weapon != null) Weapon(next) = Rested(player.Weapon, false, player.Weapon.Attack);
        Board(next) = Each(player.Board, c => Rested(c, false, c.Attack));
        Place(drawn) = player.Hand.Count; Hand(next) = Array.AsReadOnly(player.Hand.Append(drawn).ToArray()); DeckCount(next) = player.DeckCount - 1;
        return next;
    }
    private static FairCard Rested(FairCard card, bool exhausted, int attack)
    {
        if (card.Exhausted == exhausted && card.Attack == attack && card.AttacksThisTurn == 0) return card;
        var next = Copy(card); Exhausted(next) = exhausted; Attack(next) = attack; AttacksThisTurn(next) = 0;
        return next;
    }
}
