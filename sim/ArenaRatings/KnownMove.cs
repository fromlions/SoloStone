using System;
using SabberStoneCore.Actions;
using SabberStoneCore.Model;
using SabberStoneCore.Model.Entities;
using SabberStoneCore.Tasks.PlayerTasks;

// Plays a move on a copy of a position, with the same result as FairBotState.Apply. Apply works out every option of the copy to find the move among them; a move from the position's
// own list is legal in the copy too, so here its task is made directly. What this file does not know goes to Apply.
internal static class KnownMove
{
    // The move must come from the list of this very position: the engine is told not to check it again.
    internal static FairBotState Play(FairBotState state, BotAction move)
    {
        // Quest rewards are followed through the client history, which only Apply records.
        if (state.RewindKeep != null || state.HasPendingChoice || Position.HasQuestRewards(state)) return state.Apply(move);
        var game = Position.Game(state).CloneExact();
        var task = TaskOf(Position.Me(state, game), move);
        if (task == null) return state.Apply(move);
        if (!game.Process(task)) throw new InvalidOperationException("Known move rejected: " + move);
        DiscoverRealRules.RedactSuspiciousOffers(game);
        return Position.After(state, game);
    }
    internal static FairBotState EndTurn(FairBotState state) => state.IsTerminal || state.Facts.CurrentPlayerId != state.Facts.Own.PlayerId ? state : Play(state, state.ReplyEndTurnAction);

    // The task the option list would give. Null: a kind of move that Apply has to play.
    private static PlayerTask TaskOf(Controller me, BotAction move)
    {
        var game = me.Game; var target = move.Target == 0 ? null : game.IdEntityDic[move.Target];
        switch (move.Type)
        {
            // Apply looks at the effects on the player before it ends a turn.
            case PlayerTaskType.END_TURN: return me.AppliedEnchantments?.Count > 0 ? null : EndTurnTask.Any(me);
            case PlayerTaskType.PLAY_CARD: return PlayCardTask.Any(me, game.IdEntityDic[move.Source], target, move.Position, move.ChooseOne, true);
            case PlayerTaskType.MINION_ATTACK: return MinionAttackTask.Any(me, game.IdEntityDic[move.Source], (ICharacter)target, true);
            case PlayerTaskType.HERO_ATTACK: return HeroAttackTask.Any(me, (ICharacter)target, true);
            case PlayerTaskType.HERO_POWER: return move.Source != me.Hero.HeroPower.Id || move.ChooseOne != 0 ? null : HeroPowerTask.Any(me, (ICharacter)target, 0, true);
            default: return null;
        }
    }
}
