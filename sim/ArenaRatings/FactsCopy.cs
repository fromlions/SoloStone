using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

// Facts are read-only and are normally read from a game. Where the change is known without the engine, a copy with other values is made here. A field that gets another name fails loudly.
internal static class FactsCopy
{
    internal static T Copy<T>(T facts) where T : class => (T)MemberwiseClone(facts);
    internal static IReadOnlyList<FairCard> Each(IReadOnlyList<FairCard> cards, Func<FairCard, FairCard> change) => cards.Count == 0 ? cards : Array.AsReadOnly(cards.Select(change).ToArray());

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "MemberwiseClone")] private static extern object MemberwiseClone(object o);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Turn")] internal static extern ref int Turn(FairFacts f);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "CurrentPlayerId")] internal static extern ref int CurrentPlayerId(FairFacts f);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "DistinctFriendlyCharactersDamagedThisTurn")] internal static extern ref int DamagedThisTurn(FairFacts f);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Own")] internal static extern ref FairPlayer Own(FairFacts f);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Opponent")] internal static extern ref FairPlayer Opponent(FairFacts f);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Hero")] internal static extern ref FairCard Hero(FairPlayer p);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "HeroPower")] internal static extern ref FairCard HeroPower(FairPlayer p);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Weapon")] internal static extern ref FairCard Weapon(FairPlayer p);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Board")] internal static extern ref IReadOnlyList<FairCard> Board(FairPlayer p);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Hand")] internal static extern ref IReadOnlyList<FairCard> Hand(FairPlayer p);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Secrets")] internal static extern ref IReadOnlyList<FairCard> Secrets(FairPlayer p);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Mana")] internal static extern ref int Mana(FairPlayer p);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "BaseMana")] internal static extern ref int BaseMana(FairPlayer p);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "OverloadOwed")] internal static extern ref int OverloadOwed(FairPlayer p);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "OverloadLocked")] internal static extern ref int OverloadLocked(FairPlayer p);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "DeckCount")] internal static extern ref int DeckCount(FairPlayer p);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "ComboActive")] internal static extern ref bool ComboActive(FairPlayer p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Attack")] internal static extern ref int Attack(FairCard c);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Health")] internal static extern ref int Health(FairCard c);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Damage")] internal static extern ref int Damage(FairCard c);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Armor")] internal static extern ref int Armor(FairCard c);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Durability")] internal static extern ref int Durability(FairCard c);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Position")] internal static extern ref int Place(FairCard c);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "AttacksThisTurn")] internal static extern ref int AttacksThisTurn(FairCard c);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Exhausted")] internal static extern ref bool Exhausted(FairCard c);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Stealth")] internal static extern ref bool Stealth(FairCard c);
}
