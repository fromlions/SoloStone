using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Runtime.CompilerServices;
using SabberStoneCore.Model;
using SabberStoneCore.Tasks.PlayerTasks;

// The moves of a position, best guess first. LocalBot.Score knows how to aim some spells by their card number, but not the numbers of a reprint set.
// While it scores a move, the card played is a twin with the original number, so a reprint is aimed like the original.
internal static class MoveOrder
{
    private static readonly ConcurrentDictionary<string, Card> twins = new ConcurrentDictionary<string, Card>(StringComparer.Ordinal);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Id")] private static extern void SetId(Card card, string id);

    internal static BotAction[] Of(FairBotState state)
    {
        ref var order = ref Position.Order(state);
        if (order == null && state.CanExpand && state.RewindKeep == null)
            order = LocalBot.FilterTargets(Position.Me(state, Position.Game(state)).Options()).OrderByDescending(Score)
                .ThenBy(t => BotAction.From(t).ToString(), StringComparer.Ordinal).Select(BotAction.From).ToArray();
        return state.OrderedActions;
    }
    private static double Score(PlayerTask task)
    {
        var played = task.PlayerTaskType == PlayerTaskType.HERO_POWER ? task.Controller.Hero.HeroPower : task.Source;
        if (played == null || RatingPool.OriginalId(played.Card.Id) == played.Card.Id) return LocalBot.Score(task);
        var card = played.Card;
        played.Card = twins.GetOrAdd(card.Id, _ => { var twin = card.Clone(); SetId(twin, RatingPool.OriginalId(card.Id)); return twin; });
        try { return LocalBot.Score(task); } finally { played.Card = card; }
    }
}
