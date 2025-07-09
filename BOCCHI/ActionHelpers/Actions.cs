using FFXIVClientStructs.FFXIV.Client.Game;

namespace BOCCHI.ActionHelpers;

public static partial class Actions
{
    public static Action Sprint { get; private set; } = new(ActionType.GeneralAction, 4);
}
