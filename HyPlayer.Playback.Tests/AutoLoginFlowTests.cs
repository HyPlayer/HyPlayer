using AwesomeAssertions;
using HyPlayer.Features.Account.Services;
using HyPlayer.Shell.Login;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class AutoLoginFlowTests
{
    [Test]
    public async Task Pending_login_does_not_schedule_a_retry_until_failure()
    {
        var pending = new TaskCompletionSource<SavedLoginResult>();
        var delays = 0;
        var flow = new AutoLoginFlow(_ => pending.Task, (_, token) =>
        {
            delays++;
            return Task.Delay(Timeout.Infinite, token);
        });
        var login = flow.StartAsync();
        flow.State.Should().Be(AutoLoginState.Pending);
        delays.Should().Be(0);
        pending.SetResult(new SavedLoginResult(SavedLoginStatus.Succeeded));
        await login;
        delays.Should().Be(0);
    }

    [Test]
    public async Task Manual_retry_replaces_pending_automatic_retry_after_network_failure()
    {
        var attempts = 0;
        var flow = new AutoLoginFlow(_ => Task.FromResult(new SavedLoginResult(++attempts == 1
            ? SavedLoginStatus.Unreachable : SavedLoginStatus.Succeeded)), Task.Delay);
        var states = new List<AutoLoginState>();
        flow.StateChanged += states.Add;
        await flow.StartAsync();
        await flow.RetryAsync();
        await flow.RetryAsync();
        attempts.Should().Be(2);
        states.Should().Equal(AutoLoginState.Pending, AutoLoginState.Unreachable,
            AutoLoginState.Pending, AutoLoginState.None);
    }

    [Test]
    public async Task Stopped_restore_cannot_override_a_new_login()
    {
        var pending = new TaskCompletionSource<SavedLoginResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var flow = new AutoLoginFlow(_ => pending.Task, Task.Delay);
        var completed = false;
        flow.AttemptCompleted += (_, _) => completed = true;
        var restore = flow.StartAsync();
        flow.Stop();
        pending.SetResult(new SavedLoginResult(SavedLoginStatus.Succeeded));
        await restore;
        flow.State.Should().Be(AutoLoginState.None);
        completed.Should().BeFalse();
    }
}
