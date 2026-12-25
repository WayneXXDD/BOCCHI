namespace MappingTheRealm.Ipc;

// IPC wire fields from PunishXIV/MappingTheRealm 2.0.0.0 (IPC/MovementOptions.cs).
// BOCCHI retains ownership of mount, travel, sprint and the final interaction.
public sealed record MovementOptions
{
    public bool? StayInZone { get; init; } = true;
    public bool? QueueIfBusy { get; init; } = false;
    public bool? ReplaceOwnRoute { get; init; } = false;
    public bool? UseMount { get; init; } = false;
    public bool? UseFlight { get; init; } = false;
    public bool? UseSprint { get; init; } = false;
    public bool? LandAndDismount { get; init; } = false;
    public bool? UseAetherytes { get; init; } = false;
    public bool? UseAethernet { get; init; } = false;
    public bool? UseWarps { get; init; } = false;
    public bool? UseChocoboPorter { get; init; } = false;
}
