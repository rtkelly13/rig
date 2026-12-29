namespace Rig.Architecture.Tests.Fixtures;

/// <summary>
/// Deliberate catch shapes (both allowed and silent) compiled into this test assembly so
/// <see cref="SilentCatchTests"/> pins Mono.Cecil detection on real Debug and Release IL,
/// including <c>async</c> state machines, <c>when</c> exception filters, and <c>await</c> inside <c>catch</c>.
/// </summary>
internal static class SilentCatchFixtures
{
    public static string? SilentTypedCatchReturnsNull(Func<string> work)
    {
        try
        {
            return work();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public static bool SilentEmptyCatchReturnsFalse(Action work)
    {
        try
        {
            work();
            return true;
        }
        catch (IOException)
        {
        }

        return false;
    }

    public static string? SilentFilteredCatchReturnsNull(Func<string> work)
    {
        try
        {
            return work();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static async Task<string?> SilentAsyncCatchReturnsNull(Func<Task<string>> work)
    {
        try
        {
            return await work().ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public static async Task<bool> SilentAsyncFilteredCatchReturnsFalse(Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException)
        {
            return false;
        }
    }

    public static async Task<string?> SilentAsyncAwaitInCatchReturnsNull(Func<Task<string>> work, Func<Task> cleanup)
    {
        try
        {
            return await work().ConfigureAwait(false);
        }
        catch (IOException)
        {
            await cleanup().ConfigureAwait(false);
            return null;
        }
    }

    public static string AllowedRethrow(Func<string> work)
    {
        try
        {
            return work();
        }
        catch (InvalidOperationException)
        {
            throw;
        }
    }

    public static string AllowedWrapAndThrow(Func<string> work)
    {
        try
        {
            return work();
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException("wrapped", ex);
        }
    }

    public static string? AllowedLogAndReturnNull(Func<string> work, List<string> log)
    {
        try
        {
            return work();
        }
        catch (IOException ex)
        {
            log.Add(ex.Message);
            return null;
        }
    }

    public static string? AllowedFilteredLogAndReturnNull(Func<string> work, List<string> log)
    {
        try
        {
            return work();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Add(ex.Message);
            return null;
        }
    }

    public static async Task<string> AllowedAsyncObservedError(Func<Task<string>> work)
    {
        try
        {
            return await work().ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            return $"error: {ex.Message}";
        }
    }

    public static async Task<string> AllowedAsyncFilteredObservedError(Func<Task<string>> work)
    {
        try
        {
            return await work().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"error: {ex.Message}";
        }
    }

    public static async Task<int> AllowedAsyncAwaitObservedInCatch(Func<Task<int>> work, Func<string, Task> log)
    {
        try
        {
            return await work().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException)
        {
            await log(ex.Message).ConfigureAwait(false);
            return 1;
        }
    }
}
