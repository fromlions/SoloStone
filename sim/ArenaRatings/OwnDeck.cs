using System;
using System.Collections.Generic;
using System.Linq;
using SabberStoneCore.Model;
using SabberStoneCore.Model.Entities;
using SabberStoneCore.Tasks.PlayerTasks;

// A search sees both decks masked. For cards that use a deck, the masked cards are replaced by imagined ones: the own list is no secret to its player, of the other deck only the
// class is known. The real cards and their order are never used.
internal sealed class OwnDeck
{
    private const int Imagined = 4;
    private readonly Card[] list;
    internal OwnDeck(IEnumerable<string> cardIds) { list = cardIds.Select(Cards.FromId).ToArray(); }

    // A card that looks for a kind of card finds nothing in a masked deck: it is played on a deck of the cards that are left.
    internal bool Searches(FairBotState state, BotAction action) => Played(state, action) is FairCard card && CardMeasure.SearchesDeck(card.CardId);
    internal FairBotState WithCardsLeft(FairBotState state, int seed)
    {
        var left = Left(state); var random = new Random(seed);
        var game = Copy(state, seed);
        foreach (var masked in Masked(Position.Me(state, game)))
        {
            if (left.Count == 0) break;
            int i = random.Next(left.Count); Position.Reveal(game, masked, left[i]); left.RemoveAt(i);
        }
        return Position.With(state, game);
    }
    // The own list without the cards that are in hand or in play.
    private List<Card> Left(FairBotState state)
    {
        var left = list.ToList();
        foreach (var seen in state.Facts.Own.Hand.Concat(state.Facts.Own.Board).Where(c => !c.Unknown)) { int i = left.FindIndex(c => c.Id == seen.CardId); if (i >= 0) left.RemoveAt(i); }
        return left;
    }

    // What a card that reads a deck adds, as the average over a few imagined pairs of decks. Null: the card reads none, or no try succeeded.
    internal double? AverageGain(FairBotState state, BotAction action, Func<FairBotState, double> worth)
    {
        if (!(Played(state, action) is FairCard card) || !CardMeasure.ReadsDeck(card.CardId)) return null;
        double sum = 0; int tries = 0;
        for (int i = 0; i < Imagined; i++)
            try { var decks = WithImaginedDecks(state, 7919 * state.Facts.Turn + i); sum += worth(decks.Apply(action)) - worth(decks); tries++; }
            catch (Exception e) when (!(e is OutOfMemoryException)) { }
        return tries == 0 ? (double?)null : sum / tries;
    }
    private FairBotState WithImaginedDecks(FairBotState state, int seed)
    {
        var random = new Random(seed); var game = Copy(state, seed); var me = Position.Me(state, game); var enemyCards = RatingPool.ClassCards(state.ReplyClass);
        foreach (var masked in Masked(me)) Position.Reveal(game, masked, list[random.Next(list.Length)]);
        foreach (var masked in Masked(me.Opponent)) Position.Reveal(game, masked, enemyCards[random.Next(enemyCards.Length)]);
        return Position.With(state, game);
    }

    private static FairCard Played(FairBotState state, BotAction action) => action.Type != PlayerTaskType.PLAY_CARD ? null
        : state.Facts.Own.Hand.FirstOrDefault(c => !c.Unknown && c.EntityId == action.Source);
    private static Game Copy(FairBotState state, int seed) { var game = Position.Game(state).CloneExact(); game.SetRandomSeed(seed); return game; }
    private static IPlayable[] Masked(Controller player) => player.DeckZone.Where(c => c is Unknown).ToArray();
}
