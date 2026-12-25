using Dalamud.Bindings.ImGui;
using Ocelot.IPC;
using Ocelot.Ui;
using System.Numerics;

namespace BOCCHI.Modules.Debug.Panels;

public class VnavmeshPanel : Panel
{
    public override string GetName()
    {
        return NavigationService.DisplayName;
    }

    public override void Render(DebugModule module)
    {
        if (NavigationService.TryGet(out var vnav) && vnav!.IsReady())
        {
            OcelotUi.Title("Navigation");
            ImGui.SameLine();
            ImGui.TextUnformatted(vnav.IsRunning() ? "Running" : "Pending");


            if (ImGui.Button("Test navigation"))
            {
                vnav.FollowPath([new Vector3(815.2f, 72.5f, -705.15f)], false);
            }
        }
    }
}
