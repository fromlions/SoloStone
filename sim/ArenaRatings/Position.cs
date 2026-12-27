using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using SabberStoneCore.Model;
using SabberStoneCore.Model.Entities;

// A fair position from the inside. FairBotState is linked as it is and seals its game, so its private members are read here, in one place.
internal static class Position
{
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "game")] internal static extern ref Game Game(FairBotState state);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "owner")] private static extern ref int OwnerOf(FairBotState state);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "style")] private static extern ref DeckStyle Style(FairBotState state);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "opponentSecretCount")] private static extern ref int Secrets(FairBotState state);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "opponentSecretSlots")] private static extern ref int[] SecretSlots(FairBotState state);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "ownDeckKnowledge")] private static extern ref IReadOnlyDictionary<string, int> DeckKnowledge(FairBotState state);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "materializeOwnDeckTriggers")] private static extern ref bool Materialize(FairBotState state);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "opaqueQuestRewards")] private static extern ref IReadOnlyDictionary<int, string> QuestRewards(FairBotState state);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "deckRoots")] private static extern ref Dictionary<int, HashSet<int>> DeckRoots(FairBotState state);
    // The order in which a search tries the moves; made at the first question, then kept.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "cachedOrderedActions")] internal static extern ref BotAction[] Order(FairBotState state);
    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "ReplaceUnknown")] private static extern void ReplaceUnknown(FairBotState state, Game game, Controller player,
        IPlayable old, string cardId, HashSet<int> sampledBranches);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "InheritReporter")] private static extern FairBotState Inherit(FairBotState state, FairBotState next, IReadOnlyDictionary<int, int> ids);
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)] private static extern FairBotState New(Game game, int owner, DeckStyle style, BotAction rewindKeep,
        int opponentSecretCount, IReadOnlyDictionary<string, int> ownDeckKnowledge, bool materializeOwnDeckTriggers, int[] opponentSecretSlots);

    // The last step of FairBotState.Apply, for a game in which a move was made: what is known of the own deck follows the cards that left it.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "WithGame")] internal static extern FairBotState After(FairBotState state, Game game);

    internal static bool HasQuestRewards(FairBotState state) => QuestRewards(state).Count != 0;
    internal static int Owner(FairBotState state) => OwnerOf(state);
    internal static Controller Me(FairBotState state, Game game) => game.Player1.PlayerId == OwnerOf(state) ? game.Player1 : game.Player2;

    // A masked card of a simulated game becomes this card.
    internal static void Reveal(Game game, IPlayable masked, Card card) => ReplaceUnknown(null, game, masked.Controller, masked, card.Id, null);
    // What the player of this position may know about another game.
    internal static FairFacts Look(FairBotState state, Game game) => new FairFacts(game, Me(state, game), Secrets(state), DeckKnowledge(state), QuestRewards(state), DeckRoots(state));

    // The same knowledge about another game, for instance a changed copy.
    internal static FairBotState With(FairBotState state, Game game) =>
        Inherit(state, New(game, OwnerOf(state), Style(state), state.RewindKeep, Secrets(state), DeckKnowledge(state), Materialize(state), SecretSlots(state)), null);
}
