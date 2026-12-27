using System.Text;

// Positions that are the same for a question get the same key, so that the answer is worked out once.
internal static class BoardKey
{
    // What a death effect on this board can depend on.
    internal static string ForDeaths(FairFacts f)
    {
        var key = new StringBuilder().Append(f.CurrentPlayerId);
        foreach (var p in new[] { f.Own, f.Opponent })
        {
            Life(key, p).Append(p.Hand.Count).Append(',').Append(p.DeckCount);
            foreach (var c in p.Board) Body(key, c).Append(Mark(c.Triggers != null, 'G'));
        }
        return key.ToString();
    }
    // What the turn effects on this board can depend on.
    internal static string ForTurns(FairFacts f, bool answered)
    {
        var key = new StringBuilder().Append(f.CurrentPlayerId).Append(Mark(answered, 'N'));
        foreach (var p in new[] { f.Own, f.Opponent })
        {
            Life(key, p).Append(Mark(p.Hero.Frozen, 'F')).Append(p.DeckCount).Append(',').Append(p.Weapon?.Attack ?? 0).Append(',').Append(p.Secrets.Count);
            foreach (var c in p.Hand) key.Append(':').Append(c.CardId);
            foreach (var c in p.Board) Body(key, c).Append(Mark(c.Stealth, 'S')).Append(Mark(c.Doomed, 'X')).Append(Mark(RecurringValue.Eligible(c), 'E'));
        }
        return key.ToString();
    }
    // All that a fight or an evaluation can depend on.
    internal static string Full(FairFacts f)
    {
        var key = new StringBuilder();
        foreach (var p in new[] { f.Own, f.Opponent })
        {
            Life(key, p).Append(p.Hero.Attack).Append(Mark(p.Hero.Frozen, 'F')).Append(Mark(p.Hero.Immune, 'I')).Append(p.HeroPower.CardId).Append(',').Append(p.DeckCount).Append(',')
                .Append(p.BaseMana).Append(',').Append(p.OverloadOwed).Append(',').Append(p.Weapon?.CardId).Append(p.Weapon?.Attack ?? 0).Append(',').Append(p.Weapon?.Durability ?? 0);
            foreach (var c in p.Secrets) key.Append('!').Append(c.CardId);
            foreach (var c in p.Hand) key.Append(':').Append(c.CardId);
            foreach (var c in p.Board) Body(key, c).Append(c.AttacksThisTurn).Append(Mark(c.Stealth, 'S')).Append(Mark(c.Doomed, 'X'))
                .Append(Mark(c.Triggers != null, 'G')).Append(Mark(RecurringValue.Eligible(c), 'E'));
        }
        return key.ToString();
    }
    private static char Mark(bool set, char mark) => set ? mark : ' ';
    private static StringBuilder Life(StringBuilder key, FairPlayer p) => key.Append('/').Append(p.Hero.Health).Append(',').Append(p.Hero.Armor).Append(',');
    private static StringBuilder Body(StringBuilder key, FairCard c) =>
        key.Append(';').Append(c.EntityId).Append(',').Append(c.CardId).Append(',').Append(c.Attack).Append(',')
        .Append(c.Health).Append(',').Append(c.Damage).Append(Mark(c.Taunt, 'T')).Append(Mark(c.DivineShield, 'D'))
        .Append(Mark(c.Frozen, 'F')).Append(Mark(c.Immune, 'I')).Append(Mark(c.Death != null, 'R'));
}
