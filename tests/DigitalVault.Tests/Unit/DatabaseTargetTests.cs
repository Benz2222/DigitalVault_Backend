using DigitalVault.DAL.Context;

namespace DigitalVault.Tests.Unit;

public sealed class DatabaseTargetTests
{
    [Theory]
    [InlineData("Host=localhost;Database=x;Username=u;Password=p", true)]
    [InlineData("Host=LOCALHOST;Port=5432;Database=x", true)]
    [InlineData("Host=127.0.0.1;Database=x", true)]
    [InlineData("Host=::1;Database=x", true)]
    [InlineData("Host=db;Database=x", true)]
    [InlineData("Host=host.docker.internal;Database=x", true)]
    [InlineData("Host=localhost,127.0.0.1;Database=x", true)]
    [InlineData("Host=localhost,aws-1-ap-northeast-1.pooler.supabase.com;Database=x", false)]
    [InlineData("Host=aws-1-ap-northeast-1.pooler.supabase.com;Port=6543;Database=x;Password=secret", false)]
    [InlineData("Host=10.0.0.5;Database=x", false)]
    [InlineData("Database=x", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("not a connection string at all;;=", false)]
    [InlineData("garbage", false)]
    public void IsLocal_ClassifiesHost(string? connectionString, bool expected)
        => Assert.Equal(expected, DatabaseTarget.IsLocal(connectionString));

    [Fact]
    public void GetHosts_ReturnsOnlyHostNames()
    {
        var hosts = DatabaseTarget.GetHosts("Host=a.example.com,b.example.com;Port=5432;Password=secret");
        Assert.Equal(["a.example.com", "b.example.com"], hosts);
    }
}
