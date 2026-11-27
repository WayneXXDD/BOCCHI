// Five-jump limit and local cooldown adapted from the original 4.3.0.0 StuckJumpAssist.
using System.Numerics;
namespace BOCCHI.Modules.Carrots;
public sealed class CarrotJumpBudget
{
    public enum Decision { Jump, Stop, Wait }
    private Vector3 anchor;
    private bool hasAnchor;
    private int jumps;
    private long blockedUntil;
    public void Reset() { hasAnchor = false; jumps = 0; blockedUntil = 0; }
    public Decision Next(Vector3 position, long now)
    {
        var distance = (position.X - anchor.X) * (position.X - anchor.X) +
                       (position.Z - anchor.Z) * (position.Z - anchor.Z);
        if (hasAnchor && now < blockedUntil && distance <= 25f) return Decision.Wait;
        if (!hasAnchor || distance > 1f || blockedUntil != 0)
        {
            anchor = position; hasAnchor = true; jumps = 0; blockedUntil = 0;
        }
        if (jumps >= 5) { blockedUntil = now + 30_000; return Decision.Stop; }
        jumps++;
        return Decision.Jump;
    }
}
