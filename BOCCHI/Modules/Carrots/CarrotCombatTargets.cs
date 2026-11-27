using Dalamud.Game.ClientState.Objects.Types;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace BOCCHI.Modules.Carrots;

public static class CarrotCombatTargets
{
    // The caller supplies TargetHelper.Enemies: live, targetable hostile NPCs.
    // Only retaliate against an attacker targeting this player, never pick an
    // unrelated nearest monster just because the player entered combat.
    public static IBattleNpc? FindAttacker(ulong playerId, Vector3 playerPosition,
        IEnumerable<IBattleNpc> enemies, ulong? currentTarget)
    {
        if (playerId == 0 || playerId == 0xE0000000) return null;
        var attackers = enemies.Where(enemy =>
                !enemy.IsDead && enemy.IsTargetable && enemy.CurrentHp > 0
                && enemy.TargetObjectId == playerId
                && Vector3.DistanceSquared(enemy.Position, playerPosition) <= 50f * 50f)
            .OrderBy(enemy => Vector3.DistanceSquared(enemy.Position, playerPosition))
            .ToArray();
        return attackers.FirstOrDefault(enemy => enemy.GameObjectId == currentTarget)
            ?? attackers.FirstOrDefault();
    }
}
