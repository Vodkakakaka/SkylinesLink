using System;
using System.Threading;
using System.Threading.Tasks;
using Game.SceneFlow;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeSaveLoadQueue
    {
        internal static async Task<T> RunAsync<T>(Func<Task<T>> execute, Func<bool, T> notEntered)
        {
            var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            const int waiting = 0, entered = 1, closed = 2;
            int admission = waiting;
            try { await Colossal.TaskManager.instance.EnqueueTask(SaveHelpers.kSaveLoadTaskName, Enter, cap: 1); }
            catch (Exception)
            {
                if (Interlocked.CompareExchange(ref admission, closed, waiting) == waiting) return notEntered(true);
            }
            if (Interlocked.CompareExchange(ref admission, closed, waiting) == waiting) return notEntered(false);
            return await result.Task.ConfigureAwait(false);

            async Task Enter()
            {
                if (Interlocked.CompareExchange(ref admission, entered, waiting) != waiting) return;
                try { result.SetResult(await execute()); }
                catch (Exception error) { result.SetException(error); }
            }
        }
    }
}
