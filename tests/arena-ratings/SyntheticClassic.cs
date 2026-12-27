using System.Text.Json;
using System.Xml.Linq;
using SabberStoneCore.Enums;

// A Classic card file without a Hearthstone client: the cards that the Classic opponent decks (data/npc) name, with the numbers and texts that their present printings have in facts/. The engine
// plays them with their real rules, so complete games can be tested. Other old cards fill up the 382 of a draft, and plain minions the 503 definitions.
internal static class SyntheticClassic
{
    private const int Definitions = 503, Collectibles = 382;
    private static readonly string[] Old = { "VAN_CS1_", "VAN_CS2_", "VAN_DS1_", "VAN_EX1_", "VAN_NEW1_" };

    internal static void Write(string path)
    {
        using var facts = JsonDocument.Parse(File.ReadAllText(Repository("facts/violet-hold-2026-09.json")));
        var all = facts.RootElement.GetProperty("cards").EnumerateArray().Concat(facts.RootElement.GetProperty("overlay").GetProperty("cards").EnumerateArray())
            .GroupBy(row => row.GetProperty("id").GetString()).ToDictionary(g => g.Key, g => g.First());
        var rows = all.ToDictionary(row => "VAN_" + row.Key, row => row.Value);
        var named = new[] { "arena-classic-decks-v1", "classic-decks-v1" }.SelectMany(Cards).Distinct().Where(rows.ContainsKey).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        // From the back, where the numbers of the first sets are.
        var more = rows.Keys.Except(named).Where(id => Old.Any(id.StartsWith) && Tagged(rows[id], GameTag.COLLECTIBLE) == 1 && Tagged(rows[id], GameTag.CARD_SET) == (int)CardSet.EXPERT1)
            .OrderByDescending(id => id, StringComparer.Ordinal).Take(Collectibles - named.Length);
        // What these cards make or let choose has the number of the card and a letter.
        var made = rows.Keys.Where(id => named.Any(card => id.Length > card.Length && char.IsLetter(id[card.Length]) && id.StartsWith(card, StringComparison.Ordinal))
            && Tagged(rows[id], GameTag.COLLECTIBLE) == 0 && Tagged(rows[id], GameTag.CARDTYPE) != (int)CardType.ENCHANTMENT).Append("VAN_EX1_tk9").ToArray();
        var root = new XElement("ClassicCatalog", new XAttribute("schema", 2));
        foreach (string id in named.Concat(more)) root.Add(Entity(id, root, rows[id], true));
        foreach (string id in made) root.Add(Entity(id, root, rows[id], false));
        root.Add(Plain("VAN_EX1_tk9b", root));
        for (int i = root.Elements().Count(); i < Definitions; i++) root.Add(Plain("VAN_fixture_" + i, root));
        // The one Classic definition that the engine always has keeps its own number.
        foreach (var entity in root.Elements()) if (all.TryGetValue((string)entity.Attribute("CardID"), out var own)) entity.SetAttributeValue("ID", own.GetProperty("dbf").GetInt32());
        root.Save(path);
    }

    private static string Repository(string file) => Path.Combine(RepoRoot.Find(file) ?? throw new Exception("Run this in the repository: no " + file), file);
    private static IEnumerable<string> Cards(string decks)
    {
        using var file = JsonDocument.Parse(File.ReadAllText(Repository("data/npc/" + decks + ".json")));
        return file.RootElement.GetProperty("decks").EnumerateArray().SelectMany(deck => deck.GetProperty("cards").EnumerateArray()).Select(card => card.GetProperty("id").GetString()).ToArray();
    }

    private static XElement Entity(string id, XElement root, JsonElement row, bool collectible)
    {
        var tags = row.GetProperty("tags").EnumerateArray().Select(pair => (Tag: (GameTag)pair[0].GetInt32(), Value: pair[1].GetInt32()))
            .Where(tag => tag.Tag != GameTag.CARD_SET && tag.Tag != GameTag.COLLECTIBLE).Select(tag => Tag(tag.Tag, tag.Value));
        return Card(id, root, collectible, row.GetProperty("name").GetString(), row.TryGetProperty("text", out var text) ? text.GetString() : null, tags);
    }
    private static XElement Plain(string id, XElement root) => Card(id, root, false, "Plain " + id, null, new[] {
        Tag(GameTag.CARDTYPE, (int)CardType.MINION), Tag(GameTag.CLASS, (int)CardClass.NEUTRAL), Tag(GameTag.ATK, 2), Tag(GameTag.HEALTH, 2) });
    private static int Tagged(JsonElement row, GameTag tag) =>
        row.GetProperty("tags").EnumerateArray().Where(pair => pair[0].GetInt32() == (int)tag).Select(pair => pair[1].GetInt32()).FirstOrDefault();
    private static XElement Card(string id, XElement root, bool collectible, string name, string text, IEnumerable<XElement> tags) => new XElement("Entity",
        new XAttribute("CardID", id), new XAttribute("ID", 990000 + root.Elements().Count()), Tag(GameTag.CARD_SET, 1646), Tag(GameTag.COLLECTIBLE, collectible ? 1 : 0),
        Tag(GameTag.CARDNAME, name), text == null ? null : Tag(GameTag.CARDTEXT, text), tags);
    private static XElement Tag(GameTag tag, int value) => new XElement("Tag", new XAttribute("enumID", (int)tag), new XAttribute("value", value));
    private static XElement Tag(GameTag tag, string value) => new XElement("Tag", new XAttribute("enumID", (int)tag), new XAttribute("type", "String"), value);
}
