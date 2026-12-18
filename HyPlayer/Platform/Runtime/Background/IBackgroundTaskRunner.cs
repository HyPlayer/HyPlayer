using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Windows.Foundation;

namespace HyPlayer.Platform.Runtime.Background;

/// <summary>
///     Runs fire-and-forget tasks through a single observable error boundary.
///     The operation name defaults to the calling member. Supply a name to distinguish tasks within a member.
/// </summary>
public interface IBackgroundTaskRunner
{
    /// <summary>
    ///     Runs a task without awaiting it at the call site and logs unexpected failures.
    /// </summary>
    void Forget(Task task, [CallerMemberName] string operationName = "");

    /// <summary>
    ///     Runs a WinRT async action without awaiting it at the call site and logs unexpected failures.
    /// </summary>
    void Forget(IAsyncAction action, [CallerMemberName] string operationName = "");

    /// <summary>
    ///     Runs a task factory without awaiting it at the call site and logs unexpected failures.
    /// </summary>
    void Forget(Func<Task> taskFactory, [CallerMemberName] string operationName = "");
}
