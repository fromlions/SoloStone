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
    // Cards needed before the deck says anything, and the points of win rate that make it clearly better or worse than average.
    private const int Enough = 5;
    private const double Clear = 2;
    // Smaller effects (points of win rate) and smaller count differences are not mentioned.
    private const double Smallest = .1, UnusualCount = 1.5;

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

    // On the title plate.
    internal static string Title(DraftAdviceMode mode) =>
        mode == DraftAdviceMode.DeckOnly ? ModeName(mode) : LocalUiText.Format("arena.draft.ratings", "Ratings: {0}", ModeName(mode));

    // The number on the banner: of 100 cards the draft can offer, how many this one beats with the deck so far.
    internal static string Score(CardAdvice card) => card.Known ? Number(card.Beats * 100) : "?";

    // Every rating shows as 1..99.
    internal static string Number(double value) => Rounded(value).ToString(CultureInfo.InvariantCulture);
    private static int Rounded(double value) => Math.Max(1, Math.Min(99, (int)Math.Round(value)));

    internal static string Headline(CardAdvice card) => LocalUiText.Format("arena.draft.score", "Rating: {0}", Score(card));

    // What the drafted cards do to the rating, and why when a fact stands out. Empty when they change nothing. name turns a card id
    // into its name.
    internal static string Body(CardAdvice card, IReadOnlyList<string> partners, Func<string, string> name)
    {
        if (!card.Known) return LocalUiText.Get("arena.draft.unknown", "Not rated.");
        int alone = Rounded(card.BaseBeats * 100), deck = Rounded(card.Beats * 100) - alone;
        var lines = new List<string>();
        if (deck != 0)
        {
            // The two add up to the rating.
            lines.Add(LocalUiText.Format("arena.draft.base", "Base value: {0}", alone));
            lines.Add(LocalUiText.Format("arena.draft.with-deck", "With your deck: {0}", deck.ToString("+0;-0", CultureInfo.InvariantCulture)));
        }
        if (partners.Count > 0) lines.Add(LocalUiText.Format("arena.draft.synergy", "Synergy: {0}", string.Join(", ", partners.Take(3).Select(name))));
        if (card.Copies > 0 && Explains(card.CopiesEffect, deck)) lines.Add(LocalUiText.Format("arena.draft.copies", "Copies in your deck: {0}", card.Copies));
        if (card.Cost is CostReason cost && Explains(cost.Points, deck) && Math.Abs(cost.Count - cost.Expected) >= UnusualCount)
            lines.Add(cost.Count < cost.Expected ? LocalUiText.Format("arena.draft.cost-few", "You're short on {0}.", Drops(cost.Group))
                : deck > 0 ? LocalUiText.Format("arena.draft.cost-room", "Goes well with all your {0}.", Drops(cost.Group))
                : LocalUiText.Format("arena.draft.cost-many", "You already have many {0}.", Drops(cost.Group)));
        return string.Join("\n", lines);
    }

    // What each number means, for the tooltips of the ratings themselves.
    internal static string HiddenTitle => LocalUiText.Get("arena.draft.hidden", "Rating hidden");
    internal static string Meaning(CardAdvice card, bool hidden) =>
        hidden ? LocalUiText.Get("arena.draft.about-hidden", "Choose a card first. Then you see how all three rate.")
        : !card.Known ? LocalUiText.Get("arena.draft.unknown", "Not rated.")
        : LocalUiText.Get("arena.draft.about-card", "How good this card is for your deck. 50 is average.");
    internal static string ClassTitle(double wins) => LocalUiText.Format("arena.draft.your-class", "Class rating: {0}", Number(wins));
    internal static string ClassMeaning => LocalUiText.Get("arena.draft.about-class", "How strong this class is in this Arena. 50 is average.");
    internal static string DeckTitle(DeckReview deck) => LocalUiText.Format("arena.draft.your-deck", "Deck rating: {0}", Number(deck.Wins ?? 0));
    internal static string DeckMeaning => LocalUiText.Get("arena.draft.about-deck", "How strong your deck is: cards, synergy, curve and class together.");
    internal static string CurveTitle(double share) => LocalUiText.Format("arena.draft.your-curve", "Curve rating: {0}", Number(share));
    internal static string CurveMeaning => LocalUiText.Get("arena.draft.about-curve", "How well your mana costs are spread. 50 is average.");

    internal static string MarksTitle => LocalUiText.Get("arena.draft.marks", "Target lines");
    internal static string MarksMeaning => LocalUiText.Get("arena.draft.about-marks", "Where the mana curve of an average finished deck ends up. A guide, not a rule.");

    // The deck in a few sentences: card quality, synergy, best and weakest card.
    internal static string Deck(DeckReview deck, int drafted, Func<string, string> name)
    {
        if (drafted < Enough) return LocalUiText.Get("arena.draft.early", "Too early to say. Pick a few more cards.");
        string cards = deck.Strength >= Clear ? LocalUiText.Get("arena.draft.cards-strong", "You have strong cards.")
            : deck.Strength <= -Clear ? LocalUiText.Get("arena.draft.cards-weak", "Your cards are on the weak side.")
            : LocalUiText.Get("arena.draft.cards-average", "Your cards are about average.");
        string together = deck.Together >= Clear ? LocalUiText.Get("arena.draft.together-well", "They work well together.")
            : deck.Together <= -Clear ? LocalUiText.Get("arena.draft.together-badly", "They don't fit together very well.") : null;
        string stars = deck.Best == deck.Weakest ? null
            : LocalUiText.Format("arena.draft.stars", "{0} is your best card, {1} your weakest.", name(deck.Best), name(deck.Weakest));
        return string.Join(" ", new[] { cards, together, stars }.Where(line => line != null));
    }

    // The curve in a sentence or two. share: 0..100, its place among other curves. finished: no picks are left.
    internal static string Curve(DeckReview deck, double share, int drafted, bool finished)
    {
        if (drafted < Enough) return LocalUiText.Get("arena.draft.early", "Too early to say. Pick a few more cards.");
        string verdict = share >= 75 ? LocalUiText.Get("arena.draft.curve-great", "This is a great curve.")
            : share >= 50 ? LocalUiText.Get("arena.draft.curve-good", "This is a good curve.")
            : share >= 25 ? LocalUiText.Get("arena.draft.curve-fair", "Your curve could be better.")
            : LocalUiText.Get("arena.draft.curve-bad", "Your curve needs work.");
        if (deck.Heavy < 0 || share >= 75) return verdict;
        return verdict + " " + (finished ? LocalUiText.Format("arena.draft.curve-was", "It's heavy on {0} and light on {1}.", Drops(deck.Heavy), Drops(deck.Light))
            : LocalUiText.Format("arena.draft.curve-next", "You have plenty of {0}, so look for {1}.", Drops(deck.Heavy), Drops(deck.Light)));
    }

    private static string Drops(int group) => group == 6 ? LocalUiText.Get("arena.draft.drops-big", "cards that cost 7 or more")
        : LocalUiText.Format("arena.draft.drops", "{0}-drops", group + 1);

    // A fact that pulls the other way than the whole deck would only confuse.
    private static bool Explains(double points, int deck) => Math.Abs(points) >= Smallest && Math.Sign(points) == Math.Sign(deck);
}
