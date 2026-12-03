using SmartResourceDispatcher.Core;

internal static class GamePowerRecoveryChecks
{
    internal static void Run()
    {
        Guid high = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
        Guid balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
        Guid other = new("a1841308-3541-4fab-bc81-f71556f20b4a");
        if (!GamePowerProfile.CanRecover(high, balanced) ||
            GamePowerProfile.CanRecover(other, balanced) ||
            GamePowerProfile.CanRecover(balanced, balanced) ||
            GamePowerProfile.CanRecover(high, Guid.Empty) ||
            GamePowerProfile.CanRecover(high, high))
            throw new InvalidOperationException("Power recovery must only restore a distinct saved target when CoreShift's temporary plan is still active.");
    }
}