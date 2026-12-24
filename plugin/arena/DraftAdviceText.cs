using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

// When the player sees the ratings, in the order of the menu. DeckOnly: the deck's rating and nothing else. AfterDraft: the same,
// but only once the deck is finished.
internal enum DraftAdviceMode { Always, Hover, AfterPick, DeckOnly, AfterDraft, Off }

// What the draft assistant says, from the numbers DraftValues gives. No Unity here: the tests compile this file unchanged.
internal static class DraftAdviceText
{
    // Cards needed before the deck and the curve are rated, and the points of win rate that make it clearly better or worse than average.
    internal const int Enough = 5;
    private const double Clear = 2;
    // Smaller effects (points of win rate) and smaller count differences are not mentioned.
    private const double Smallest = .1, UnusualCount = 1.5;
    // Cost groups (CostReason): cheap is up to 2 mana, expensive is from 5.
    private const int Cheap = 1, Expensive = 4;

    // The modes that rate the offered cards, and with them the classes and the curve.
    internal static bool RatesCards(DraftAdviceMode mode) => mode == DraftAdviceMode.Always || mode == DraftAdviceMode.Hover || mode == DraftAdviceMode.AfterPick;

    internal static bool RatesDeck(DraftAdviceMode mode, bool finished) =>
        finished ? mode != DraftAdviceMode.Off : RatesCards(mode) || mode == DraftAdviceMode.DeckOnly;

    internal static string ModeName(DraftAdviceMode mode)
    {
        switch (mode)
        {
            case DraftAdviceMode.Always: return LocalUiText.Get("arena.draft.mode.always", "Always");
            case DraftAdviceMode.Hover: return LocalUiText.Get("arena.draft.mode.hover", "On Hover");
            case DraftAdviceMode.AfterPick: return LocalUiText.Get("arena.draft.mode.after", "After Pick");
            case DraftAdviceMode.DeckOnly: return LocalUiText.Get("arena.draft.mode.deck", "Deck Rating Only");
            case DraftAdviceMode.AfterDraft: return LocalUiText.Get("arena.draft.mode.draft", "After Draft");
            default: return LocalUiText.Get("arena.draft.mode.off", "Off");
        }
    }

    // The page behind the menu's question mark (NativeDraftHelp).
    internal static string HelpTitle => LocalUiText.Get("arena.draft.help", "Draft Ratings");
    internal static string HelpPicks => LocalUiText.Get("arena.draft.help.picks", "While you pick");
    internal static string HelpDeck => LocalUiText.Get("arena.draft.help.decks", "Only your deck");
    internal static string ModeMeaning(DraftAdviceMode mode)
    {
        switch (mode)
        {
            case DraftAdviceMode.Always: return LocalUiText.Get("arena.draft.help.always", "a rating on every card");
            case DraftAdviceMode.Hover: return LocalUiText.Get("arena.draft.help.hover", "only the card you point at");
            case DraftAdviceMode.AfterPick: return LocalUiText.Get("arena.draft.help.after", "choose first, then see");
            case DraftAdviceMode.DeckOnly: return LocalUiText.Get("arena.draft.help.deck", "its rating while you draft");
            case DraftAdviceMode.AfterDraft: return LocalUiText.Get("arena.draft.help.draft", "its rating once it is finished");
            default: return LocalUiText.Get("arena.draft.help.off", "no ratings");
        }
    }

    // On the title plate.
    internal static string Title(DraftAdviceMode mode) =>
        mode == DraftAdviceMode.DeckOnly ? ModeName(mode) : LocalUiText.Format("arena.draft.ratings", "Ratings: {0}", ModeName(mode));

    // The number on the banner: of 100 cards the draft can offer, how many this one beats with the deck so far.
    internal static string Score(CardAdvice card) => card.Known ? Number(card.Beats * 100) : "?";

    // Every rating shows as 1..99.
    internal static string Number(double value) => Rounded(value).ToString(CultureInfo.InvariantCulture);
    private static int Rounded(double value) => Math.Max(1, Math.Min(99, (int)Math.Round(value)));

    internal static string Headline(CardAdvice card) => LocalUiText.Format("arena.draft.score", "Rating: {0}", Score(card));

    // What the drafted cards do to the rating, and why when a fact stands out. name turns a card id
    // into its name.
    internal static string Body(CardAdvice card, IReadOnlyList<string> partners, Func<string, string> name)
    {
        if (!card.Known) return LocalUiText.Get("arena.draft.unknown", "Not rated.");
        int alone = Rounded(card.BaseBeats * 100), deck = Rounded(card.Beats * 100) - alone;
        // The first two add up to the rating.
        var lines = new List<string> {
            LocalUiText.Format("arena.draft.base", "Base value: {0}", alone),
            LocalUiText.Format("arena.draft.with-deck", "With your deck: {0}", deck.ToString("+0;-0;0", CultureInfo.InvariantCulture)) };
        if (partners.Count > 0)
        {
            string names = string.Join(Comma, partners.Take(3).Select(name));
            lines.Add(card.SynergyEffect > -Smallest ? LocalUiText.Format("arena.draft.synergy", "Synergy: {0}", names)
                : LocalUiText.Format("arena.draft.synergy-few", "Few of your cards go with it: {0}", names));
        }
        if (card.Copies > 0 && Explains(card.CopiesEffect, deck)) lines.Add(LocalUiText.Format("arena.draft.copies", "Copies in your deck: {0}", card.Copies));
        string curve = card.Costs.Where(cost => Explains(cost.Points, deck) && Math.Abs(cost.Count - cost.Expected) >= UnusualCount)
            .Select(cost => Curve(cost, card.Costs, deck > 0)).FirstOrDefault(line => line != null);
        if (curve != null) lines.Add(curve);
        return string.Join("\n", lines);
    }

    // What the drafted cards of one cost do to a card of its own cost. Null when that takes more than a sentence to follow.
    private static string Curve(CostReason cost, IReadOnlyList<CostReason> all, bool good)
    {
        bool many = cost.Count > cost.Expected;
        if (cost.Group == cost.Own)
            return good && !many ? LocalUiText.Format("arena.draft.cost-few", "You're short on {0}.", Drops(cost.Group))
                : !good && many ? LocalUiText.Format("arena.draft.cost-many", "You already have many {0}.", Drops(cost.Group)) : null;
        if (!many) return null;
        bool Many(Func<int, bool> range) => range(cost.Group) && all.Where(other => range(other.Group)).Sum(other => other.Count - other.Expected) >= UnusualCount;
        bool cheap = Many(group => group <= Cheap), expensive = Many(group => group >= Expensive);
        if (good) return expensive && cost.Own < cost.Group ? LocalUiText.Get("arena.draft.cost-cheaper", "You have many expensive cards, so a cheaper one helps.")
            : cheap && cost.Own > cost.Group ? LocalUiText.Get("arena.draft.cost-bigger", "You have many cheap cards, so a bigger one helps.") : null;
        return expensive && cost.Own >= Expensive ? LocalUiText.Get("arena.draft.cost-expensive", "You already have many expensive cards.")
            : cheap && cost.Own <= Cheap ? LocalUiText.Get("arena.draft.cost-cheap", "You already have many cheap cards.") : null;
    }

    // What each number means, for the tooltips of the ratings themselves.
    internal static string HiddenTitle => LocalUiText.Get("arena.draft.hidden", "Rating hidden");
    internal static string Meaning(CardAdvice card, bool hidden) =>
        hidden ? LocalUiText.Get("arena.draft.about-hidden", "Choose a card first. Then you see how all three rate.")
        : !card.Known ? LocalUiText.Get("arena.draft.unknown", "Not rated.")
        : LocalUiText.Get("arena.draft.about-card", "How good this card is for your deck. 50 is average.");
    internal static string ClassTitle(double wins) => LocalUiText.Format("arena.draft.your-class", "Class rating: {0}", Number(wins));
    internal static string ClassMeaning => LocalUiText.Get("arena.draft.about-class", "Of 100 games against the other classes, how many this class wins. 50 is average.");
    internal static string DeckTitle(DeckReview deck) => LocalUiText.Format("arena.draft.your-deck", "Deck rating: {0}", Number((deck.Beats ?? 0) * 100));
    internal static string DeckMeaning => LocalUiText.Get("arena.draft.about-deck", "How strong your deck is: cards, synergy and curve. 50 is average.");
    internal static string CurveTitle(double share) => LocalUiText.Format("arena.draft.your-curve", "Curve rating: {0}", Number(share));
    internal static string CurveMeaning => LocalUiText.Get("arena.draft.about-curve", "How well your mana costs are spread. 50 is average, and early in a draft it stays near that.");

    internal static string MarksTitle => LocalUiText.Get("arena.draft.marks", "Target lines");
    internal static string MarksMeaning => LocalUiText.Get("arena.draft.about-marks", "Where the mana curve of an average finished deck ends up. A guide, not a rule.");

    // The deck in a few sentences: card quality, synergy, best and weakest card.
    internal static string Deck(DeckReview deck, Func<string, string> name)
    {
        // Judged by the number that shows.
        string verdict = !(deck.Beats is double beats) ? null
            : Rounded(beats * 100) >= 75 ? LocalUiText.Get("arena.draft.deck-great", "This is a great deck.")
            : Rounded(beats * 100) >= 50 ? LocalUiText.Get("arena.draft.deck-good", "This is a good deck.")
            : Rounded(beats * 100) >= 25 ? LocalUiText.Get("arena.draft.deck-fair", "Your deck could be better.")
            : LocalUiText.Get("arena.draft.deck-bad", "This is a weak deck.");
        string together = deck.Together >= Clear ? LocalUiText.Get("arena.draft.together-well", "Your cards work well together.")
            : deck.Together <= -Clear ? LocalUiText.Get("arena.draft.together-badly", "Your cards don't fit together very well.") : null;
        string stars = deck.Best == deck.Weakest ? null
            : LocalUiText.Format("arena.draft.stars", "{0} is your best card, {1} your weakest.", name(deck.Best), name(deck.Weakest));
        return string.Join(" ", new[] { verdict, together, stars }.Where(line => line != null));
    }

    // The curve in a sentence or two. share: 0..100, its place among other curves. finished: no picks are left.
    internal static string Curve(DeckReview deck, double share, bool finished)
    {
        share = Rounded(share);
        string verdict = share >= 75 ? LocalUiText.Get("arena.draft.curve-great", "This is a great curve.")
            : share >= 50 ? LocalUiText.Get("arena.draft.curve-good", "This is a good curve.")
            : share >= 25 ? LocalUiText.Get("arena.draft.curve-fair", "Your curve could be better.")
            : LocalUiText.Get("arena.draft.curve-bad", "This is a weak curve.");
        if (deck.Light.Count == 0 || share >= 75) return verdict;
        string light = All(deck.Light);
        if (deck.Heavy.Count == 0) return verdict + " " + (finished ? LocalUiText.Format("arena.draft.curve-light", "It's light on {0}.", light)
            : LocalUiText.Format("arena.draft.curve-look", "Look for {0}.", light));
        return verdict + " " + (finished ? LocalUiText.Format("arena.draft.curve-was", "It's heavy on {0} and light on {1}.", All(deck.Heavy), light)
            : LocalUiText.Format("arena.draft.curve-next", "You have enough {0} for now, so look for {1}.", All(deck.Heavy), light));
    }

    private static string Comma => LocalUiText.Get("arena.draft.comma", ", ");
    private static string All(IReadOnlyList<int> groups) => groups.Count == 1 ? Drops(groups[0]) : LocalUiText.Format("arena.draft.and", "{0} and {1}",
        string.Join(Comma, groups.Take(groups.Count - 1).Select(Drops)), Drops(groups[groups.Count - 1]));
    private static string Drops(int group) => group == 6 ? LocalUiText.Get("arena.draft.drops-big", "cards that cost 7 or more")
        : LocalUiText.Format("arena.draft.drops", "{0}-drops", group + 1);

    // A fact that pulls the other way than the whole deck would only confuse.
    private static bool Explains(double points, int deck) => Math.Abs(points) >= Smallest && Math.Sign(points) == Math.Sign(deck);
}
