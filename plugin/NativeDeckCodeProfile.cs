using System;
using System.Collections.Generic;
using System.Linq;

public sealed partial class LocalProfile
{
    // Deck-code import: a new personal deck with its cards, sideboards and name in ONE commit. It never grants a card
    // (unowned copies stay as missing slots) and never leaves an empty draft behind: a refused or failed commit changes nothing.
    public LocalCustomDeck CreateDraftFromCode(string name, string hero, IEnumerable<string> ids, IEnumerable<LocalSideboard> sideboards, bool classic = false) =>
        CreateDraftFromCode(name, hero, ids, sideboards, classic ? ClassicFormat : StandardFormat);

    public LocalCustomDeck CreateDraftFromCode(string name, string hero, IEnumerable<string> ids, IEnumerable<LocalSideboard> sideboards, string format)
        => SavePersonalCopy(name, hero, ids, sideboards, format, null);

    internal LocalCustomDeck ClaimStarter(string key)
    {
        if (data.PackRevealPending) throw new InvalidOperationException("A native pack reveal is pending.");
        var starter = LocalDecks.PlayerCoreStarterDecks.Concat(LocalDecks.ClassicStarters).FirstOrDefault(deck => deck.Id == key);
        if (starter == null || IsLoanerHidden(key)
            || (starter.IsClassic && !LocalDecks.ClassicLoanersReady))
            throw new InvalidOperationException("This loaner is no longer available.");
        return SavePersonalCopy(starter.Name, starter.Hero, starter.CardIds, null,
            starter.IsClassic ? ClassicFormat : StandardFormat, starter);
    }

    private LocalCustomDeck SavePersonalCopy(string name, string hero, IEnumerable<string> ids,
        IEnumerable<LocalSideboard> sideboards, string format, LocalDeck starter)
    {
        if (format != ClassicFormat && format != StandardFormat && format != WildFormat) throw new ArgumentException("Unknown deck format.");
        var boards = (sideboards ?? Enumerable.Empty<LocalSideboard>()).Select(Copy).ToList();
        LocalDeck draft = LedgerDeck(name, hero, ids, boards, false, format);
        if (!LocalCardCatalog.WithinCopyLimits(draft.CardIds))
            throw new InvalidOperationException("Deck exceeds the playable copy limit across printings.");
        if (data.CustomDecks.Count >= MaximumCustomDecks) throw new InvalidOperationException(PersonalDeckLimitMessage);
        EnsureAllocatorAvailable(data.NextCustomDeckId);
        var next = Snapshot();
        if (starter != null) ApplyStarterChoice(next, starter);
        long id = next.NextCustomDeckId;
        next.NextCustomDeckId = checked(id + 1);
        var created = new LocalCustomDeck { Id = id, SortOrder = id, Name = draft.Name, Hero = draft.Hero, Format = format,
            CardEntries = draft.CardIds.Select(card => new LocalDeckCard { Id = card }).ToList(), Sideboards = boards };
        LocalCrafting.AssignOwnedPremiums(created, DeckOwnedCount(next, profileOptions.AllCosmetics), true); // best owned versions
        next.CustomDecks.Add(created);
        Commit(next);
        return GetDraft(id);
    }
}
