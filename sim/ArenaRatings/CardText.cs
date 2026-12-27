using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SabberStoneCore.Enums;
using SabberStoneCore.Model;

// What the model may know about a card: its printed facts and its text. No card is named anywhere; every group follows from a rule on type, cost or text.
internal sealed class CardText
{
    internal readonly string Id, Text;
    internal readonly int Cost, Attack;
    internal readonly CardClass Class;
    internal readonly CardType Type;
    internal readonly Rarity Rarity;
    internal readonly Race Race;

    private CardText(Card card)
    {
        Id = card.Id; Cost = card.Cost; Attack = card.ATK; Class = card.Class; Type = card.Type; Race = (Race)card[GameTag.CARDRACE];
        // The draft offers the free cards as common ones.
        Rarity = card.Rarity == Rarity.FREE ? Rarity.COMMON : card.Rarity;
        Text = Regex.Replace(Regex.Replace((card.Text ?? "").Replace("[x]", ""), "<[^>]+>", "").Replace('_', ' '), @"\s+", " ").Trim();
    }

    // The whole pool in the order of the card numbers in the logs.
    internal static CardText[] Pool() => RatingPool.Cards.Select(card => new CardText(card)).ToArray();

    internal bool Minion => Type == CardType.MINION;
    internal bool Spell => Type == CardType.SPELL;
    private bool Has(string pattern) => Regex.IsMatch(Text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Seven steps of the mana curve: 0 and 1 mana together, 7 and more together.
    internal const int CostGroups = 7, KindGroups = 3, CopyGroups = 7;
    internal int CostGroup => Math.Clamp(Cost, 1, CostGroups) - 1;
    internal int Kind => Minion ? 0 : Spell ? 1 : 2;
    // A second copy is judged per kind, and per cheap, middle and expensive cards of it. There are too few weapons to split.
    internal int CopyGroup => Kind == 2 ? 6 : Kind * 3 + (Cost <= 2 ? 0 : Cost <= 4 ? 1 : 2);

    // A property of cards that the text of other cards refers to.
    internal sealed class Property
    {
        internal string Name;
        // Per card: it has the property; its text rewards or uses your own cards that have it; its text destroys, taxes or weakens them, or helps the other player.
        internal bool[] Member, Rewards, Harms;
    }

    private const string Opponent = "opponent|enemy|enemies", Harm = @"destroy|\blose\b|cost \(\d\) more|other player|now deal damage|return a friendly";
    // Text that only makes such a card needs none in the deck.
    private const string Makes = @"(?<!whenever you )(?<!after you )summon (a|an|two|three|a random)\b|\badd a";
    private const string SentenceEnd = @"(?<=[.!]) |(?<=\)) (?=battlecry)|; or |^secret:.*";

    internal static Property[] Properties(CardText[] cards)
    {
        var found = new List<Property>();
        void Add(string name, Func<CardText, bool> member, string asks, bool tribe = false)
        {
            var property = new Property { Name = name, Member = cards.Select(member).ToArray(), Rewards = new bool[cards.Length], Harms = new bool[cards.Length] };
            for (int i = 0; i < cards.Length; i++)
            {
                var sentences = Split(cards[i].Text, SentenceEnd).Where(sentence => Asks(sentence, name, asks, tribe)).ToArray();
                property.Harms[i] = sentences.Any(sentence => Match(sentence, Harm));
                property.Rewards[i] = sentences.Length > 0 && !property.Harms[i];
            }
            found.Add(property);
        }
        foreach (var race in new[] { Race.MURLOC, Race.BEAST, Race.PIRATE, Race.DEMON, Race.TOTEM, Race.DRAGON })
        {
            string name = race.ToString().ToLowerInvariant();
            Add(name, card => card.Race == race, $@"\b{name}s?\b", tribe: true);
        }
        Add("spell", card => card.Spell, @"\bspells?\b(?! damage)");
        Add("spell damage", card => card.Spell && card.Has(@"deal \$"), @"spell damage \+");
        Add("weapon", card => card.Type == CardType.WEAPON || card.Has(@"\bequip a"), @"\bweapon\b");
        Add("secret", card => card.Has(@"^\s*secret:"), @"\bsecrets?\b(?!:)");
        Add("overload", card => card.Has(@"overload: \("), "with overload");
        Add("divine shield", card => card.Has("divine shield") && !card.Has("lose divine shield"), "lose divine shield");
        Add("healing", card => card.Has("restore #"), "is healed|healing of your|restore health now");
        Add("own damage", card => card.Has(@"deal \$?\d damage to (all (other )?(minions|characters)|a minion and give)|randomly split between all other"), "enrage|minion takes damage");
        Add("low attack", card => card.Minion && card.Attack <= 3, "summon a minion with 3 or less attack");
        Add("health", card => card.GivesHealth, "equal to its health");
        Add("minion", card => card.Minion, @"(your|friendly|adjacent|another random friendly|give a|summon a) (other |friendly )?minions?\b(?! with)");
        // Two groups from what a card does or costs: card draw gets in the way of more card draw, and expensive cards other than minions need or replace expensive minions.
        var draws = cards.Select(card => card.Draws).ToArray();
        found.Add(new Property { Name = "draw", Member = draws, Rewards = new bool[cards.Length], Harms = draws });
        found.Add(new Property { Name = "late", Member = cards.Select(card => card.Minion && card.Cost >= 6).ToArray(), Rewards = cards.Select(card => !card.Minion && card.Cost >= 6).ToArray(),
            Harms = new bool[cards.Length] });
        return found.ToArray();
    }

    private static bool Asks(string sentence, string name, string asks, bool tribe)
    {
        if (!Match(sentence, asks)) return false;
        // Text about the other side's cards says nothing about your own deck; what is named after "deal" is only the target.
        if (name != "own damage" && Match(Split(sentence, "deal ")[0], Opponent)) return false;
        if (tribe && Match(sentence, Makes) && !Match(sentence, "whenever|after you")) return false;
        return name != "weapon" || !Match(sentence, @"\bequip a");
    }

    // Gives health to any minion of yours: not to one tribe only, and not to the card itself.
    private bool GivesHealth => Split(Text, "(?<=[.!]) |; or ").Any(sentence => Match(sentence, "double a minion's health")
        || Match(sentence, @"(\bgive\b|minions? have|other minions).*\+\d+(/\+\d+| health)") && !Match(sentence, "murloc|pirate|beast|demon|totem|weapon|opponent"));

    private bool Draws => Has(@"\bdraw (a|\d|cards|two|three)|put (a|2|\d) .{0,20}(cards?|demons?) .{0,40}into your hand|copy \d cards")
        && !Has(@"opponent draws|each player|your opponent.{0,12}draw");

    private static bool Match(string text, string pattern) => Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // Named groups are not used in the patterns, and ExplicitCapture keeps the separators out of the result.
    private static string[] Split(string text, string pattern) => Regex.Split(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

    // A table of the model: which pairs of cards are linked by one property, as reward or as harm.
    internal sealed class Link
    {
        internal string Name;
        internal bool Reward;
        // Per card: 0 neither, 1 its text asks for the property, 2 it has the property, 3 both.
        internal int[] Group;
        internal static bool Joined(int a, int b) => (a & 1) != 0 && (b & 2) != 0 || (b & 1) != 0 && (a & 2) != 0;
    }

    internal static Link[] Links(CardText[] cards)
    {
        var links = new List<Link>();
        foreach (var property in Properties(cards).Where(property => property.Member.Contains(true)))
            foreach (bool reward in new[] { true, false })
            {
                var asks = reward ? property.Rewards : property.Harms;
                if (asks.Contains(true))
                    links.Add(new Link { Name = (reward ? "" : "against ") + property.Name, Reward = reward, Group = asks.Select((x, i) => (x ? 1 : 0) + (property.Member[i] ? 2 : 0)).ToArray() });
            }
        return links.ToArray();
    }
}
