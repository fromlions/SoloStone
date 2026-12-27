using System;
using System.Collections.Generic;
using System.Linq;
using SabberStoneCore.Model;
using SabberStoneCore.Model.Entities;
using static FactsCopy;

// The attackers the enemy has left hit our hero. When nothing in the game reacts to an attack or to damage that is a sum: armor goes first, then life, and who attacked is tired and seen.
// Like QuietEnd these are rules of the engine written a second time, and SpeedCheck compares them.
internal static class QuietHits
{
    private static readonly string[] Listeners = { nameof(TriggerManager.AttackTrigger), nameof(TriggerManager.AfterAttackTrigger), nameof(TriggerManager.TargetTrigger),
        nameof(TriggerManager.DealDamageTrigger), nameof(TriggerManager.DamageTrigger), nameof(TriggerManager.DeathTrigger) };

    // The facts after the hits and the ids of the attackers in order; the last hit is the one that kills. Null: the engine has to play it.
    internal static (FairFacts Facts, List<int> Attackers)? On(Controller me, FairFacts before)
    {
        var hero = me.Hero; var foe = me.Opponent;
        var minions = foe.BoardZone.Where(m => m.CanAttack && m.IsValidAttackTarget(hero)).ToArray(); bool heroHits = foe.Hero.CanAttack && foe.Hero.IsValidAttackTarget(hero);
        var attackers = new List<int>();
        if (minions.Length == 0 && !heroHits) return (before, attackers);
        if (QuietEnd.Listened(me.Game, Listeners) || me.SecretZone.Count != 0 || foe.SecretZone.Count != 0 || hero.IsImmune || hero.AppliedEnchantments?.Count > 0
            || me.HandZone.Any(c => c.OngoingEffect != null) // its cost may follow the life of the hero
            || minions.Any(m => m.Freeze || m.HasLifeSteal)) return null;

        long life = (long)hero.Health + hero.Armor, damage = 0;
        void Hit(Character attacker) { if (damage >= life) return; damage += attacker.AttackDamage; attackers.Add(attacker.Id); }
        foreach (bool again in new[] { false, true })
        {
            foreach (var m in minions) if (!again || m.HasWindfury && m.NumAttacksThisTurn == 0) Hit(m);
            if (heroHits && (!again || foe.Hero.HasWindfury && foe.Hero.NumAttacksThisTurn == 0)) Hit(foe.Hero);
        }
        // What a broken weapon leaves behind is for the engine.
        if (foe.Hero.Weapon != null && attackers.Count(id => id == foe.Hero.Id) >= foe.Hero.Weapon.Durability) return null;
        return (After(before, damage, attackers), attackers);
    }

    private static FairFacts After(FairFacts before, long damage, List<int> attackers)
    {
        var next = Copy(before); var own = Own(next) = Copy(before.Own); var foe = Opponent(next) = Copy(before.Opponent);
        next.OpponentThreatBound = null;
        var hero = Hero(own) = Copy(own.Hero); int armor = (int)Math.Min(hero.Armor, damage), life = (int)(damage - armor);
        Armor(hero) = hero.Armor - armor; Health(hero) = hero.Health - life; Damage(hero) = hero.Damage + life;
        Board(foe) = Each(foe.Board, c => Tired(c, attackers)); Hero(foe) = Tired(foe.Hero, attackers);
        int swings = foe.Hero.AttacksThisTurn - before.Opponent.Hero.AttacksThisTurn;
        if (swings > 0 && foe.Weapon != null) { var weapon = Weapon(foe) = Copy(foe.Weapon); Durability(weapon) = weapon.Durability - swings; }
        return next;
    }
    private static FairCard Tired(FairCard card, List<int> attackers)
    {
        int hits = attackers.Count(id => id == card.EntityId);
        if (hits == 0) return card;
        var next = Copy(card); AttacksThisTurn(next) = card.AttacksThisTurn + hits; Exhausted(next) = next.AttacksThisTurn >= card.AttackLimit; Stealth(next) = false;
        return next;
    }
}
