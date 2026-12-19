using Meety.Nexus.Server.Meetings;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.UnitTests;

public sealed class InvitationLimitsTests
{
    private readonly Clock _clock = new();
    private readonly InvitationLimits _limits;
    private readonly Guid _alice = Guid.NewGuid();

    public InvitationLimitsTests() =>
        _limits = new InvitationLimits(Options.Create(new MeetingOptions { InvitationsPerDay = 3 }), _clock);

    [Fact]
    public void MoreThanADay_NeverFits_AndCostsNothing()
    {
        Assert.Null(_limits.Reserve(_alice, 4));
        using InvitationLimits.Reservation? three = _limits.Reserve(_alice, 3);
        Assert.NotNull(three);
    }

    [Fact]
    public void UsersWhoSendNothingMore_AreForgotten()
    {
        _limits.Reserve(_alice, 2)!.Keep();
        Assert.Equal(1, _limits.Users);
        _clock.Now += TimeSpan.FromDays(1);
        _limits.Reserve(Guid.NewGuid(), 1)!.Keep(); // Somebody else: Alice's day is over.
        Assert.Equal(1, _limits.Users);
    }

    [Fact]
    public void WhatIsKept_Counts_ForADay()
    {
        using (InvitationLimits.Reservation? two = _limits.Reserve(_alice, 2))
        {
            two!.Keep();
        }

        Assert.Null(_limits.Reserve(_alice, 2));
        Assert.NotNull(_limits.Reserve(Guid.NewGuid(), 3)); // another user
        _clock.Now += TimeSpan.FromHours(23);
        Assert.Null(_limits.Reserve(_alice, 2));
        _clock.Now += TimeSpan.FromHours(1);
        using InvitationLimits.Reservation? again = _limits.Reserve(_alice, 3);
        Assert.NotNull(again);
    }

    [Fact]
    public void WhatIsNotKept_IsGivenBack()
    {
        using (InvitationLimits.Reservation? failed = _limits.Reserve(_alice, 3))
        {
            Assert.NotNull(failed);
            Assert.Null(_limits.Reserve(_alice, 1)); // held meanwhile
        }

        using InvitationLimits.Reservation? retry = _limits.Reserve(_alice, 3);
        Assert.NotNull(retry);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2027, 1, 14, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
