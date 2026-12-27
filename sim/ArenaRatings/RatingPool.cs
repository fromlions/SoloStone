using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using SabberStoneCore.Config;
using SabberStoneCore.Enums;
using SabberStoneCore.Loader;
using SabberStoneCore.Model;
using SabberStoneCore.Model.Entities;

// The draft pool the ratings are for: its cards, classes, offers and rules. Another pool starts with another version of this file (docs/ARENA-RATINGS.md).
internal static class RatingPool
{
    private const string Prefix = "VAN_";
    // The name of the game mode in arena-rules-v1.json, and of the data files.
    internal const string Mode = "classic";
    internal static readonly CardClass[] Classes = { CardClass.DRUID, CardClass.HUNTER, CardClass.MAGE, CardClass.PALADIN, CardClass.PRIEST, CardClass.ROGUE,
        CardClass.SHAMAN, CardClass.WARLOCK, CardClass.WARRIOR };
    // Cards used as measuring instruments: a plain minion, and one card of each kind that other cards search for (demon, pirate, murloc, beast, weapon, spell).
    internal static readonly string[] PlainMinion = { "VAN_CS2_200" };
    internal static readonly string[] EveryKind = { "VAN_CS2_065", "VAN_CS2_146", "VAN_CS2_168", "VAN_CS2_120", "VAN_CS2_106", "VAN_CS2_029" };
    // Plain minions of different sizes, for a busy board.
    internal static readonly string[] PlainMinions = { "VAN_CS2_182", "VAN_CS2_200", "VAN_CS2_120" };

    private static readonly Lazy<Card[]> all = new Lazy<Card[]>(() => SabberStoneCore.Model.Cards.All.Where(c => c.Id != null && c.Collectible
        && c.Type != CardType.HERO && c.Id.StartsWith(Prefix, StringComparison.Ordinal)).ToArray());
    // The place of a card in this list is its number in the game log.
    private static readonly Lazy<Card[]> cards = new Lazy<Card[]>(() => all.Value.OrderBy(c => c.Id, StringComparer.Ordinal).ToArray());
    private static readonly Lazy<Dictionary<string, int>> numbers = new Lazy<Dictionary<string, int>>(() => Cards.Select((c, i) => (c.Name, i)).ToDictionary(p => p.Name, p => p.i));
    private static readonly Lazy<Dictionary<CardClass, Card[]>> classCards = new Lazy<Dictionary<CardClass, Card[]>>(() => 
        Classes.ToDictionary(c => c, c => all.Value.Where(card => Fits(card, c)).ToArray()));
    private static Dictionary<CardClass, NpcDeckEntry> prepared;

    internal static Card[] Cards => cards.Value;
    internal static IReadOnlyDictionary<string, int> Numbers => numbers.Value;
    internal static Card[] ClassCards(CardClass c) => classCards.Value[c];
    internal static bool Fits(Card card, CardClass c) => card.Class == c || card.Class == CardClass.NEUTRAL;
    internal static string OriginalId(string id) => id.StartsWith(Prefix, StringComparison.Ordinal) ? id.Substring(Prefix.Length) : id;

    internal static void Load(string classicCards)
    {
        InstalledClassicDefinitions.InstallCache(classicCards, (id, dbf) => true);
        NpcWorldJson.Parser = MiniJSON.Json.Deserialize;
        var decks = NpcDeckLibrary.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "npc", "arena-classic-decks-v1.json"))).Decks;
        prepared = decks.GroupBy(d => LocalDecks.HeroClass(d.Hero)).ToDictionary(g => g.Key, g => g.First());
        var population = decks.Select(d => new PopulationDeck(d.Id, LocalDecks.HeroClass(d.Hero), d.ExpandedCardIds())).ToArray();
        NpcWorldHooks.ClassicPopulation = () => population;
    }

    // Four offer lists by rarity, and the chance of each in percent. A class card comes twice as often as a neutral one.
    internal static readonly int[] RarityChance = { 79, 15, 5, 1 };
    internal static int[][] Offers(CardClass c) => Enumerable.Range(0, RarityChance.Length).Select(rarity => Copies(c, 2).Where(i => RarityOf(Cards[i]) == rarity).ToArray()).ToArray();
    // The numbers of all cards of a class, each class card this many times and each neutral card once.
    internal static int[] Copies(CardClass c, int classCopies) => Enumerable.Range(0, Cards.Length).Where(i => Fits(Cards[i], c))
        .SelectMany(i => Enumerable.Repeat(i, Cards[i].Class == c ? classCopies : 1)).ToArray();
    private static int RarityOf(Card card) => card.Rarity switch { Rarity.RARE => 1, Rarity.EPIC => 2, Rarity.LEGENDARY => 3, _ => 0 };

    // A drafted deck as the bots read it; all that is not a card comes from a prepared deck of the class.
    internal static NpcDeckEntry Entry(CardClass c, IEnumerable<Card> deck)
    {
        var like = prepared[c];
        return new NpcDeckEntry(like.Id, like.Version, like.Name, like.Class, like.Hero, like.Origin, like.Admission, like.PlanId, like.Tags, like.Source,
            deck.GroupBy(card => card.Id).Select(g => new NpcDeckCard(g.Key, g.Count())).ToArray(), like.Sideboards);
    }

    // Both decks are drawn in the order given.
    internal static Game NewGame(CardClass[] classes, List<Card>[] decks, int seed) => new Game(new GameConfig { FormatType = FormatType.FT_CLASSIC, DraftedDecks = true,
        PoolFormat = GenerationFormat.Classic, Player1HeroClass = classes[0], Player2HeroClass = classes[1], Player1Deck = decks[0].ToList(), Player2Deck = decks[1].ToList(),
        StartPlayer = 1, Shuffle = false, RandomSeed = seed, SkipMulligan = false, History = true, Logging = false, EnableCorpses = false });

    // RecurringValue measures turn effects in a small game of its own, made for the present sets; there a card of this pool acts differently. Every thread has its own copy of
    // that game and gets one of this pool: ten mana, empty hands, two damaged heroes and one plain enemy minion.
    internal static void PrepareThread()
    {
        var deck = Enumerable.Repeat(SabberStoneCore.Model.Cards.FromId(PlainMinions[^1]), 30).ToList();
        var game = new Game(new GameConfig { FormatType = FormatType.FT_CLASSIC, DraftedDecks = true, PoolFormat = GenerationFormat.Classic, Player1HeroClass = CardClass.WARRIOR,
            Player2HeroClass = CardClass.WARRIOR, Player1Deck = deck, Player2Deck = deck.ToList(), StartPlayer = 1, Shuffle = false, SkipMulligan = true, History = false,
            Logging = false, RandomSeed = 20261101 });
        game.StartGame();
        foreach (var player in new[] { game.Player1, game.Player2 })
        {
            foreach (var card in player.HandZone.ToArray()) { player.HandZone.Remove(card); player.SetasideZone.Add(card); }
            player.BaseMana = 10; player.UsedMana = 0; player.Hero.Damage = 10;
        }
        Entity.FromCard(game.Player2, SabberStoneCore.Model.Cards.FromId(PlainMinion[0]), zone: game.Player2.BoardZone);
        game.SummonedMinions.Clear();
        typeof(RecurringValue).GetField("template", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, game);
    }
}
