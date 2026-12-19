using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.UnitTests;

/// <summary>Every state with every action of both people. What is not listed as allowed must be
/// refused.</summary>
public sealed class CallRulesTests
{
    private static readonly Guid Device = Guid.NewGuid();
    private static readonly Guid OtherDevice = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly CallOptions Times = new();

    /// <summary>From, action, who, to.</summary>
    private static readonly (CallState From, CallAction Action, CallRole Role, CallState To)[] Changes =
    [
        (CallState.Connecting, CallAction.ReportRinging, CallRole.Recipient, CallState.Ringing),
        (CallState.Connecting, CallAction.ReportNotified, CallRole.Recipient, CallState.Notified),
        (CallState.Notified, CallAction.ReportRinging, CallRole.Recipient, CallState.Ringing),
        (CallState.Notified, CallAction.Accept, CallRole.Recipient, CallState.Provisioning),
        (CallState.Notified, CallAction.Decline, CallRole.Recipient, CallState.Declined),
        (CallState.Notified, CallAction.Cancel, CallRole.Caller, CallState.Cancelled),
        (CallState.Connecting, CallAction.Accept, CallRole.Recipient, CallState.Provisioning),
        (CallState.Connecting, CallAction.Decline, CallRole.Recipient, CallState.Declined),
        (CallState.Connecting, CallAction.Cancel, CallRole.Caller, CallState.Cancelled),
        (CallState.Ringing, CallAction.Accept, CallRole.Recipient, CallState.Provisioning),
        (CallState.Ringing, CallAction.Decline, CallRole.Recipient, CallState.Declined),
        (CallState.Ringing, CallAction.Cancel, CallRole.Caller, CallState.Cancelled),
        (CallState.Provisioning, CallAction.Cancel, CallRole.Caller, CallState.Cancelled),
        (CallState.Provisioning, CallAction.HangUp, CallRole.Caller, CallState.Cancelled),
        (CallState.Provisioning, CallAction.HangUp, CallRole.Recipient, CallState.Cancelled),
        (CallState.Ready, CallAction.HangUp, CallRole.Caller, CallState.Ended),
        (CallState.Ready, CallAction.HangUp, CallRole.Recipient, CallState.Ended),
    ];

    /// <summary>Repetitions that succeed without changing anything.</summary>
    private static readonly (CallState State, CallAction Action, CallRole Role)[] Repetitions =
    [
        (CallState.Ringing, CallAction.ReportRinging, CallRole.Recipient),
        (CallState.Notified, CallAction.ReportNotified, CallRole.Recipient),
        (CallState.Ringing, CallAction.ReportNotified, CallRole.Recipient),
        (CallState.Provisioning, CallAction.Accept, CallRole.Recipient),
        (CallState.Ready, CallAction.Accept, CallRole.Recipient),
        (CallState.Declined, CallAction.Decline, CallRole.Recipient),
        (CallState.Cancelled, CallAction.Cancel, CallRole.Caller),
        (CallState.Cancelled, CallAction.HangUp, CallRole.Caller),
        (CallState.Cancelled, CallAction.HangUp, CallRole.Recipient),
        (CallState.Ended, CallAction.HangUp, CallRole.Caller),
        (CallState.Ended, CallAction.HangUp, CallRole.Recipient),
    ];

    public static MatrixTheoryData<CallState, CallAction, CallRole> Everything =>
        new(Enum.GetValues<CallState>(), Enum.GetValues<CallAction>(), Enum.GetValues<CallRole>());

    [Theory]
    [MemberData(nameof(Everything))]
    public void Action_DoesWhatTheTableSays(CallState state, CallAction action, CallRole role)
    {
        CallProgress before = In(state);
        (CallProgress after, Verdict verdict) = CallRules.Apply(before, action, role, Device, Now, Times);

        (CallState From, CallAction Action, CallRole Role, CallState To)[] expected =
            [.. Changes.Where(change => change.From == state && change.Action == action && change.Role == role)];
        if (expected.Length == 1)
        {
            Assert.Equal((Verdict.Done, expected[0].To, before.Version + 1), (verdict, after.State, after.Version));
            AssertConsistent(after);
        }
        else
        {
            Assert.Equal(Repetitions.Contains((state, action, role)) ? Verdict.AlreadyDone : Verdict.Refused, verdict);
            Assert.Same(before, after);
        }
    }

    [Fact]
    public void State_LastsAsLongAsTheSettingsSay()
    {
        CallProgress call = CallRules.New(Now, Times);
        Assert.Equal((CallState.Connecting, 1, Now.AddSeconds(20)), (call.State, call.Version, call.Deadline));

        DateTimeOffset report = Now.AddSeconds(19);
        call = CallRules.Apply(call, CallAction.ReportRinging, CallRole.Recipient, Device, report, Times).Call;
        Assert.Equal(report.AddSeconds(45), call.Deadline);

        // A second device that reports does not give more time.
        Assert.Equal(report.AddSeconds(45), CallRules.Apply(call, CallAction.ReportRinging, CallRole.Recipient, OtherDevice, report.AddSeconds(9), Times).Call.Deadline);

        // The system shows it first, then the app rings: the time does not grow either.
        CallProgress notified = CallRules.Apply(CallRules.New(Now, Times), CallAction.ReportNotified, CallRole.Recipient, Device, report, Times).Call;
        Assert.Equal((CallState.Notified, report.AddSeconds(45)), (notified.State, notified.Deadline));
        notified = CallRules.Apply(notified, CallAction.ReportRinging, CallRole.Recipient, Device, report.AddSeconds(9), Times).Call;
        Assert.Equal((CallState.Ringing, report.AddSeconds(45)), (notified.State, notified.Deadline));

        DateTimeOffset accepted = report.AddSeconds(44);
        call = CallRules.Apply(call, CallAction.Accept, CallRole.Recipient, Device, accepted, Times).Call;
        Assert.Equal((accepted.AddSeconds(30), accepted, Device), (call.Deadline, call.AcceptedAt, call.AcceptingDevice));
    }

    [Theory]
    [InlineData(CallState.Connecting, CallState.Unavailable)]
    [InlineData(CallState.Notified, CallState.Missed)]
    [InlineData(CallState.Ringing, CallState.Missed)]
    [InlineData(CallState.Provisioning, CallState.Failed)]
    [InlineData(CallState.Ready, CallState.Ended)]
    public void Deadline_EndsTheCall_ExactlyThenAndNotBefore(CallState state, CallState outcome)
    {
        CallProgress call = In(state);
        DateTimeOffset deadline = call.Deadline!.Value;
        Assert.Same(call, CallRules.AtTime(call, deadline.AddTicks(-1)));

        foreach (DateTimeOffset noticed in (DateTimeOffset[])[deadline, deadline.AddHours(3)])
        {
            CallProgress ended = CallRules.AtTime(call, noticed);
            Assert.Equal((outcome, deadline, call.Version + 1), (ended.State, ended.EndedAt, ended.Version));
            AssertConsistent(ended);
        }
    }

    [Fact]
    public void MeetingAnswered_CountsOnlyWhileTheCallWaitsForIt()
    {
        foreach (CallState state in Enum.GetValues<CallState>())
        {
            foreach (CallFailure? failure in (CallFailure?[])[null, CallFailure.NoFreeMeeting, CallFailure.Unavailable])
            {
                CallProgress before = In(state);
                (CallProgress after, Verdict verdict) = CallRules.MeetingAnswered(before, failure, Now, Times);
                if (state is not CallState.Provisioning)
                {
                    Assert.Equal((before, Verdict.Refused), (after, verdict));
                    continue;
                }

                Assert.Equal((Verdict.Done, failure is null ? CallState.Ready : CallState.Failed, failure, 4), (verdict, after.State, after.Failure, after.Version));
                Assert.Equal(failure is null ? Now.AddMinutes(Times.ReadyMinutes) : null, after.Deadline);
                AssertConsistent(after);
            }
        }
    }

    [Fact]
    public void EndedCall_SaysWhy()
    {
        CallProgress ready = In(CallState.Ready);
        Assert.Equal(CallEndReason.TimeLimit, CallRules.AtTime(ready, ready.Deadline!.Value).EndReason);
        foreach (CallRole role in Enum.GetValues<CallRole>())
        {
            CallProgress hungUp = CallRules.Apply(ready, CallAction.HangUp, role, Device, Now, Times).Call;
            Assert.Equal(CallEndReason.HungUp, hungUp.EndReason);

            // The first reason stays.
            Assert.Equal((hungUp, Verdict.Refused), CallRules.EndReady(hungUp, CallEndReason.MeetingOver, Now));
        }
    }

    [Fact]
    public void EndReady_ChangesOnlyACallWithAMeeting()
    {
        foreach (CallState state in Enum.GetValues<CallState>())
        {
            CallProgress before = In(state);
            (CallProgress after, Verdict verdict) = CallRules.EndReady(before, CallEndReason.Other, Now);
            if (state is not CallState.Ready)
            {
                Assert.Equal((before, Verdict.Refused), (after, verdict));
                continue;
            }

            Assert.Equal((Verdict.Done, CallState.Ended, CallEndReason.Other, Now, 4), (verdict, after.State, after.EndReason, after.EndedAt, after.Version));
            AssertConsistent(after);
        }
    }

    [Theory]
    [InlineData(CallState.Provisioning)]
    [InlineData(CallState.Ready)]
    public void Accept_OnASecondDevice_IsRefused(CallState state) =>
        Assert.Equal(Verdict.Refused, CallRules.Apply(In(state), CallAction.Accept, CallRole.Recipient, OtherDevice, Now, Times).Verdict);

    [Fact]
    public void FinalCall_StaysAsItIs()
    {
        foreach (CallState state in Enum.GetValues<CallState>().Where(CallRules.IsFinal))
        {
            CallProgress call = In(state);
            Assert.Same(call, CallRules.AtTime(call, Now.AddYears(1)));
        }

        Assert.Equal(7, Enum.GetValues<CallState>().Count(CallRules.IsFinal));
        AssertConsistent(CallRules.NewBusy(Now));
    }

    private static CallProgress In(CallState state)
    {
        bool final = CallRules.IsFinal(state);
        bool answered = state is CallState.Provisioning or CallState.Ready;
        return new CallProgress(state, 3, final ? null : Now.AddSeconds(10))
        {
            AcceptingDevice = answered ? Device : null,
            AcceptedAt = answered ? Now : null,
            EndedAt = final ? Now : null,
            Failure = state is CallState.Failed ? CallFailure.Unavailable : null,
            EndReason = state is CallState.Ended ? CallEndReason.HungUp : null,
        };
    }

    private static void AssertConsistent(CallProgress call)
    {
        Assert.Equal(call.IsFinal, call.Deadline is null);
        Assert.Equal(call.IsFinal, call.EndedAt is not null);
        Assert.Equal(call.State is CallState.Failed, call.Failure is not null);
        Assert.Equal(call.State is CallState.Ended, call.EndReason is not null);
        Assert.Equal(call.State is CallState.Provisioning or CallState.Ready, call.AcceptingDevice is not null);
    }
}
