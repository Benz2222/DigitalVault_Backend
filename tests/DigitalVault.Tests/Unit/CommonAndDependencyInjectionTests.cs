using DigitalVault.BLL.Common;
using DigitalVault.DAL;
using Microsoft.Extensions.DependencyInjection;

namespace DigitalVault.Tests.Unit;

public sealed class CommonAndDependencyInjectionTests
{
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public void Given_Range_When_NextInt_Then_ValuesWithinMinInclusiveMaxExclusive()
    {
        var sut = new CryptoRandomProvider();
        var seen = new HashSet<int>();

        for (var i = 0; i < 2000; i++)
        {
            var v = sut.NextInt(5, 8);
            Assert.InRange(v, 5, 7);
            seen.Add(v);
        }

        Assert.Equal(3, seen.Count);
    }

    [Fact]
    public void Given_SingleValueRange_When_NextInt_Then_ReturnsMin()
        => Assert.Equal(4, new CryptoRandomProvider().NextInt(4, 5));

    [Theory]
    [InlineData(5, 5)]
    [InlineData(6, 5)]
    public void Given_InvalidRange_When_NextInt_Then_Throws(int min, int max)
        => Assert.ThrowsAny<ArgumentException>(() => new CryptoRandomProvider().NextInt(min, max));

    [Fact]
    public void Given_SystemClock_When_UtcNow_Then_UtcKindAndFollowsTimeProvider()
    {
        var fixedTime = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(7));
        var sut = new SystemClock(new FixedTimeProvider(fixedTime));

        Assert.Equal(DateTimeKind.Utc, sut.UtcNow.Kind);
        Assert.Equal(new DateTime(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc), sut.UtcNow);
        Assert.Equal(DateTimeKind.Utc, new SystemClock(TimeProvider.System).UtcNow.Kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Given_EmptyConnectionString_When_AddDataAccess_Then_ArgumentException(string? conn)
        => Assert.Throws<ArgumentException>(() => new ServiceCollection().AddDataAccess(conn!));
}
