namespace BOCCHI.Modules.Automator.Pots;

internal static class PotEntry
{
    internal static bool Enabled(AutomatorRunMode mode, bool hunt, bool directRsr, bool manual, bool delay)
        => mode is AutomatorRunMode.Full or AutomatorRunMode.PotsAndTreasure && hunt && directRsr && !manual && !delay;

    // Distance only advances the handoff. Once the regular participation chain
    // has selected its target, it must also work for an enemy engaging at range.
    internal static bool CanEngage(uint fate, uint territory, uint current, float distance, float hitbox, float range, bool early)
        => fate == current && PotZoneData.TryGetPotFate(fate, out var pot) && pot.TerritoryId == territory &&
           (!early || (distance >= 0 && hitbox is >= 0 and <= FateNavigationPolicy.MaximumReliableHitboxRadius &&
           FateNavigationPolicy.IsTargetInEngagementRange(distance, hitbox, range)));

    internal static bool IsLive(bool running, int progress) => running && progress is >= 0 and < 100;

    internal static bool CanRequest(AutomatorRunState state, bool stopped, bool requested, bool mounted)
        => state == AutomatorRunState.Running && !stopped && !requested && !mounted;
}
