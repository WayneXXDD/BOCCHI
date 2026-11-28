using Dalamud.Plugin.Services;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
namespace BOCCHI.Modules.Carrots.Upstream43;

// Native calls are isolated so the actual upstream state machine is exercised by headless tests.
public interface ICarrotGameActions
{
    int Count(uint id);
    bool Has(uint id);
    bool Ready { get; }
    bool ItemCastStarted { get; }
    bool TryDismount(ICondition conditions);
    void Interact(IGameObject bunny);
    bool TryUse(uint id, string throttleKey, int throttleMs, IPluginLog log, string prefix);
}
public sealed class LegacyGameActions : ICarrotGameActions
{
    public unsafe void Interact(IGameObject bunny)
    {
        var target = (GameObject*)(void*)bunny.Address;
        var system = TargetSystem.Instance();
        if (target != null && system != null && target->GetIsTargetable())
            system->InteractWithObject(target, false);
    }
    public int Count(uint id) => InventoryItemAssist.Count(id);
    public bool Has(uint id) => InventoryItemAssist.Has(id);
    public bool Ready => CarrotItemActions.Ready;
    public bool ItemCastStarted => CarrotItemActions.ItemCastStarted;
    public bool TryDismount(ICondition conditions) => DismountAssist.TryDismount(conditions);
    public bool TryUse(uint id, string throttleKey, int throttleMs, IPluginLog log, string prefix) =>
        InventoryItemAssist.TryUse(id, throttleKey, throttleMs, log, prefix);
}
