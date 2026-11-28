using System;

namespace BOCCHI.Modules.Carrots;

// The native request can be rejected during Sprint/landing even when an item
// exists. Only a matching cast or a consumed item confirms success.
public sealed class CarrotItemUseGate
{
    public enum Result { Waiting, Confirmed, Failed, NoItem }
    private int attempts;
    private int countAtIssue;
    private long? issuedAt;
    public int Attempts => attempts;

    public Result Tick(int count, bool itemCastStarted, bool ready, long now, Func<bool> use)
    {
        if (issuedAt.HasValue)
        {
            if (itemCastStarted || count < countAtIssue) return Result.Confirmed;
            if (now - issuedAt.Value < 2500) return Result.Waiting;
            issuedAt = null;
        }
        if (count <= 0) return Result.NoItem;
        if (attempts >= 3) return Result.Failed;
        if (!ready) return Result.Waiting;
        countAtIssue = count;
        issuedAt = now;
        attempts++;
        use();
        return Result.Waiting;
    }
}

public static class CarrotItemUsePolicy
{
    public static bool Ready(bool mounted, bool transitioning, bool jumping, bool casting,
        bool inCombat, float animationLock) =>
        !mounted && !transitioning && !jumping && !casting && !inCombat
        && float.IsFinite(animationLock) && animationLock <= 0.01f;
}
